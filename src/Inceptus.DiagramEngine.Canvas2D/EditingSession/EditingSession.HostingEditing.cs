using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Deletion;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Contracts.EndpointReconnection;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using HostGeometryGuard = Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramEditing
{
    private bool Matches(EditGuard guard) => guard switch
    {
        EditGuard.Document d => Matches(d.Guard),
        EditGuard.View v => Matches(v.Guard),
        EditGuard.Selection s => Matches(s.Guard),
        EditGuard.Geometry g => Matches(g.Guard),
        EditGuard.SelectionGeometry both => Matches(both.SelectionGuard) && Matches(both.GeometryGuard),
        _ => false
    };
    private static DocumentGuard EditDocument(EditGuard guard) => guard switch
    {
        EditGuard.Document d => d.Guard,
        EditGuard.View v => v.Guard.Document,
        EditGuard.Selection s => s.Guard.View.Document,
        EditGuard.Geometry g => g.Guard.View.Document,
        EditGuard.SelectionGeometry both => both.SelectionGuard.View.Document,
        _ => throw new ArgumentOutOfRangeException(nameof(guard))
    };
    private static HostGeometryGuard? EditGeometry(EditGuard guard) => guard switch
    { EditGuard.Geometry g => g.Guard, EditGuard.SelectionGeometry both => both.GeometryGuard, _ => null };
    ValueTask<Operation<EditOutcome>> IDiagramEditing.ApplyAsync(EditIntent intent, EditGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => ApplyHostingEditUnderGateAsync(intent, expected, cancellationToken), cancellationToken, () => Matches(expected));

    private async ValueTask<Operation<EditOutcome>> ApplyHostingEditUnderGateAsync(EditIntent intent, EditGuard expected, CancellationToken cancellationToken)
    {
        ICommand command;
        lock (_sync)
        {
            PruneHostingResources();
            if (!Matches(expected)) return HostingResult<EditOutcome>(OperationStatus.Stale);
            if (_hostingOptions!.AccessMode == NativeAccessMode.ReadOnly) return HostingResult<EditOutcome>(OperationStatus.Rejected, reason: "ACCESS_DENIED");
            if (intent is EditIntent.ApplyProperties properties && PropertyFailure(properties.Edit) is { } propertyFailure)
                return HostingResult<EditOutcome>(OperationStatus.Stale, reason: propertyFailure);
            if (_hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null)
                return HostingResult<EditOutcome>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
            if (intent is EditIntent.Move or EditIntent.Resize or EditIntent.SetLabelPlacement or EditIntent.SetRoute or EditIntent.Reconnect && EditGeometry(expected) is null)
                return HostingResult<EditOutcome>(OperationStatus.Rejected, reason: "GEOMETRY_REQUIRED");
            var document = _document!.CaptureSnapshot();
            NativeActionPlanResult planned;
            try
            {
                planned = intent switch
                {
                    EditIntent.Delete delete => PlanHostingDeletion(delete),
                    EditIntent.SetLabelText label => PlanHostingLabelText(label),
                    EditIntent.Move move => Canvas2DNativeGeometryEditPlanner.Move(document, CaptureStateUnderLock(), move.Moves, _hostingOptions.Contributions.SpatialEdits),
                    EditIntent.Resize resize => Canvas2DNativeGeometryEditPlanner.Resize(document, CaptureStateUnderLock(), resize.Visual, resize.Bounds),
                    EditIntent.SetLabelPlacement label => Canvas2DNativeGeometryEditPlanner.Label(document, CaptureStateUnderLock(), label),
                    EditIntent.SetRoute route => PlanHostingRoute(route),
                    EditIntent.Reconnect reconnect => PlanHostingReconnection(reconnect),
                    EditIntent.ApplyProperties patch => PlanHostingProperties(patch.Edit, patch.Patch),
                    _ => new NativeActionPlanResult.Unavailable([PropertyError("EDIT_UNAVAILABLE", "The requested edit is unavailable in this context.")])
                };
            }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { return HostingResult<EditOutcome>(OperationStatus.Rejected, reason: "EDIT_PLAN_FAILED"); }
            if (planned is NativeActionPlanResult.Rejected rejected) return HostingDiagnostics<EditOutcome>(OperationStatus.Rejected, rejected.Diagnostics);
            if (planned is NativeActionPlanResult.Unavailable unavailable) return HostingDiagnostics<EditOutcome>(OperationStatus.Unavailable, unavailable.Diagnostics);
            if (planned is NativeActionPlanResult.Ready { Plan: NativeActionPlan.NoChange }) return HostingResult<EditOutcome>(OperationStatus.NoChange, new EditOutcome(null));
            if (planned is not NativeActionPlanResult.Ready { Plan: NativeActionPlan.Command ready }) return HostingResult<EditOutcome>(OperationStatus.Failed, reason: "EDIT_PLAN_INVALID");
            command = ready.Value;
            if (!Matches(expected)) return HostingResult<EditOutcome>(OperationStatus.Stale);
        }
        return MapHostingOperation<CommitReceipt, EditOutcome>(await ExecuteHostingCommandUnderGateAsync(command, EditDocument(expected), cancellationToken).ConfigureAwait(false), c => new(c));
    }
    private NativeActionPlanResult PlanHostingRoute(EditIntent.SetRoute edit)
    {
        var document = _document!.CaptureSnapshot();
        if (!Enum.IsDefined(edit.Routing.Type) || !edit.Routing.ManualPoints.IsDefaultOrEmpty && edit.Routing.Type != ConnectorRoutingType.Manual)
            return new NativeActionPlanResult.Rejected([PropertyError("ROUTING_INVALID", "Explicit route points require Manual routing.")]);
        if (!edit.Routing.ManualPoints.IsDefaultOrEmpty && _currentScene?.Items.Count(i => i.IsVisible && i.Origin.VisualStateId == edit.Connector &&
            i.Layer == Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Connector &&
            i.Metadata.TryGetValue(Canvas2DRouteGestureMetadata.RouteEditable, out var value) && value.Kind == PropertyValueKind.Boolean && value.BooleanValue) != 1)
            return new NativeActionPlanResult.Unavailable([PropertyError("ROUTE_UNAVAILABLE", "The exact current connector path is not editable.")]);
        ICommand command = edit.Routing.ManualPoints.IsDefaultOrEmpty
            ? new SetConnectorRoutingTypeCommand(document.DocumentId, document.Revision, edit.Connector, edit.Routing.Type)
            : new UpdateConnectionRouteCommand(document.DocumentId, document.Revision, edit.Connector, edit.Routing.ManualPoints);
        return new NativeActionPlanResult.Ready(new NativeActionPlan.Command(command));
    }
    private NativeActionPlanResult PlanHostingReconnection(EditIntent.Reconnect edit)
    {
        var document = _document!.CaptureSnapshot();
        if (!Enum.IsDefined(edit.Connector.Endpoint) || !TargetExists(edit.Endpoint.Target) ||
            !document.VisualModel.TryGetVisualState(edit.Connector.Connector, out var connector) || connector is null ||
            !document.SemanticModel.TryGetRelationship(connector.SemanticElementId, out var relationship) || relationship is null)
            return new NativeActionPlanResult.Rejected([PropertyError("ENDPOINT_INVALID", "The exact connector or endpoint target is unavailable.")]);
        var source = edit.Connector.Endpoint == ConnectorEndpointKind.Source;
        var currentAnchor = source ? connector.SourceAnchorId : connector.TargetAnchorId;
        if (currentAnchor is null) return new NativeActionPlanResult.Unavailable([PropertyError("ENDPOINT_UNAVAILABLE", "The current native endpoint is not anchored.")]);
        var currentOwner = source ? relationship.SourceId : relationship.TargetId;
        var start = new ConnectorEndpointReconnectionStartRequest(_presentationContext, _artifacts?.PresentationPlan,
            document, document.Revision, relationship.Id, connector.Id, edit.Connector.Endpoint, currentOwner, currentAnchor);
        var registrations = _hostingOptions!.Contributions.Reconnection.GetMatchingRegistrations(start);
        if (registrations.Length != 1) return new NativeActionPlanResult.Unavailable([PropertyError("ENDPOINT_AMBIGUOUS", "No unambiguous reconnection policy applies.")]);
        var candidates = document.VisualModel.VisualStates.Where(v => edit.Endpoint.Target is TargetRef.Visual exact ? v.Id == exact.Id :
            NativeOwner(edit.Endpoint.Target) == new TargetRef.SemanticElement(v.SemanticElementId)).ToArray();
        if (candidates.Length != 1) return new NativeActionPlanResult.Rejected([PropertyError("TARGET_AMBIGUOUS", "Reconnection requires an exact native representation.")]);
        var candidate = candidates[0];
        if (_currentScene?.Items.Any(item => item.IsVisible && item.Origin.VisualStateId == candidate.Id) != true)
            return new NativeActionPlanResult.Unavailable([PropertyError("TARGET_UNAVAILABLE", "The endpoint representation is not visible.")]);
        var plans = new List<ConnectorEndpointReconnectionPlan>();
        foreach (var anchor in candidate.ConnectorAnchors.Where(a => edit.Endpoint.Anchor is { } exact ? a.Id == exact :
                     a.Role == (source ? ConnectorAnchorRole.Source : ConnectorAnchorRole.Target)))
        {
            var request = new ConnectorEndpointReconnectionRequest(_presentationContext, _artifacts?.PresentationPlan,
                document, document.Revision, relationship.Id, connector.Id, edit.Connector.Endpoint, currentOwner, currentAnchor,
                candidate.SemanticElementId, candidate.Id, anchor.Id);
            if (registrations[0].CandidateEligibility is { } eligibility && !eligibility.IsEligible(request)) continue;
            var planned = registrations[0].CommandFactory.CreatePlan(request);
            if (planned.Succeeded && planned.Plan is { } plan) plans.Add(plan);
        }
        return plans.Count == 1 ? new NativeActionPlanResult.Ready(new NativeActionPlan.Command(plans[0].Command)) :
            new NativeActionPlanResult.Rejected([PropertyError("ENDPOINT_AMBIGUOUS", "An exact eligible endpoint anchor is required.")]);
    }
    private NativeActionPlanResult PlanHostingDeletion(EditIntent.Delete delete)
    {
        if (delete.Targets.IsDefaultOrEmpty || delete.Targets.Length > _hostingOptions!.Limits.Targets || delete.Targets.Any(t => t is null || !TargetExists(t)))
            return new NativeActionPlanResult.Rejected([PropertyError("INVALID_TARGET", "Deletion requires existing exact native targets.")]);
        var commands = new List<ICommand>();
        var document = _document!.CaptureSnapshot();
        foreach (var target in delete.Targets.Distinct())
        {
            var owner = NativeOwner(target);
            var id = owner switch { TargetRef.SemanticElement e => e.Id, TargetRef.Relationship r => r.Id, _ => null };
            if (id is null) return new NativeActionPlanResult.Rejected([PropertyError("INVALID_TARGET", "The target has no native deletion identity.")]);
            var request = new DiagramDeletionRequest(document, document.Revision,
                owner is TargetRef.Relationship ? DiagramDeletionTargetKind.Connection : DiagramDeletionTargetKind.Element, id, (target as TargetRef.Visual)?.Id);
            var registrations = _hostingOptions.Contributions.Deletion.GetMatchingRegistrations(request);
            if (registrations.Length != 1) return new NativeActionPlanResult.Unavailable([PropertyError("DELETION_UNAVAILABLE", "No unambiguous native deletion policy applies.")]);
            var plan = registrations[0].CommandFactory.CreatePlan(request);
            if (!plan.Succeeded || plan.Plan is null) return new NativeActionPlanResult.Rejected(OperationDiagnostics.Copy(plan.Diagnostics, DiagnosticPhase.Planning, _hostingOptions.Limits.OperationDiagnostics));
            commands.Add(plan.Plan.Command);
        }
        // Deletion plans can overlap (incident flows, children and regions). Do not manufacture
        // sequential independent deletions or silently change their approved atomic semantics.
        return commands.Count == 1 ? new NativeActionPlanResult.Ready(new NativeActionPlan.Command(commands[0])) :
            new NativeActionPlanResult.Unavailable([PropertyError("DELETION_COMBINATION_UNSUPPORTED", "The registered deletion policy does not expose a multi-target atomic plan.")]);
    }
    private NativeActionPlanResult PlanHostingLabelText(EditIntent.SetLabelText label)
    {
        if (!TargetExists(label.Owner)) return new NativeActionPlanResult.Rejected([PropertyError("INVALID_TARGET", "The label owner is unavailable.")]);
        var target = new PropertyTarget.Native(label.Owner);
        var context = HostingPolicyContext([label.Owner]);
        var policies = _hostingOptions!.Contributions.NativeProperties.Select(r => (Registration: r, Definition: r.Policy.Inspect(context, target)))
            .Where(p => p.Definition?.LabelFieldId is not null).ToArray();
        if (policies.Length != 1) return new NativeActionPlanResult.Unavailable([PropertyError("LABEL_UNAVAILABLE", "No unambiguous native label policy applies.")]);
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty.Add(policies[0].Definition!.LabelFieldId!, PropertyValue.FromText(label.Text)));
        var errors = ValidateHostingPatch(policies[0].Definition!, patch);
        return !errors.IsEmpty ? new NativeActionPlanResult.Rejected(errors) : policies[0].Registration.Policy.Plan(context, target, patch);
    }
    ValueTask<Operation<InteractionToken>> IDiagramEditing.BeginAsync(InteractionIntent intent, HostGeometryGuard expected, CancellationToken cancellationToken) =>
        UnderHostingTransientGateAsync(() =>
        {
            lock (_sync) return ValueTask.FromResult(BeginHostingInteraction(intent, expected, cancellationToken));
        }, cancellationToken, () => Matches(expected));
    private Operation<InteractionToken> BeginHostingInteraction(InteractionIntent intent, HostGeometryGuard expected, CancellationToken cancellationToken)
    {
        PruneHostingResources();
        if (!Matches(expected)) return HostingResult<InteractionToken>(OperationStatus.Stale);
        if (_hostingOptions!.AccessMode == NativeAccessMode.ReadOnly) return HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "ACCESS_DENIED");
        if (_hostingInteractionCleanupPending || _hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null) return HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
        if (!Enum.IsDefined(intent.Kind) || intent.Targets.IsDefaultOrEmpty || intent.Targets.Length > _hostingOptions.Limits.Targets ||
            intent.Targets.Any(t => t is null || !TargetExists(t)) || intent.Targets.Distinct().Count() != intent.Targets.Length ||
            intent.RegisteredOperationId?.Length > 256 || intent.Part is { } part && (!Matches(part.Geometry) || !intent.Targets.Contains(part.Target)))
            return HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "INVALID_TARGET");
        cancellationToken.ThrowIfCancellationRequested();
        var current = EditorState.CaptureSnapshot();
        var armed = new EditorStateSnapshot(current.Selection, current.HoveredObjectId, "diagram:tool/interaction", current.FocusTargetId,
            current.Viewport, temporaryFeedback: [], toolState: [KeyValuePair.Create("diagram:interaction-kind", PropertyValue.FromText(intent.Kind.ToString()))],
            semanticSceneSelection: current.SemanticSceneSelection);
        if (intent.RegisteredOperationId is { } operation)
        {
            if (intent.Kind != InteractionKind.Connect || string.IsNullOrWhiteSpace(operation) ||
                !_hostingOptions.Contributions.Connections.TryGetRegistration(new(operation), out var registration))
                return HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT");
            var sources = CaptureConnectionSources(CaptureStateUnderLock(), _document!.CaptureSnapshot(), registration)
                .Where(id => intent.Targets.OfType<TargetRef.Visual>().Any(t => t.Id == id)).ToImmutableArray();
            if (sources.IsEmpty) return HostingResult<InteractionToken>(OperationStatus.Unavailable, reason: "CONNECTION_UNAVAILABLE");
            armed = Inceptus.DiagramEngine.Contracts.ConnectionCreation.ConnectionToolState.WithSelection(current, registration.CreationId, sources);
        }
        if (!EditorState.TryUpdate(current, armed)) return HostingResult<InteractionToken>(OperationStatus.Stale);
        _hostingInteraction = new(expected.View, intent.Kind.ToString(), HostingTimeProvider.GetTimestamp(), intent);
        PublishHosting(DiagramNotificationKind.InteractionChanged);
        ScheduleHostingExpiry();
        return HostingResult<InteractionToken>(OperationStatus.Succeeded, _hostingInteraction, OperationEffect.TransientChanged);
    }
    ValueTask<Operation<Unit>> IDiagramEditing.CancelAsync(InteractionToken interaction, CancellationToken cancellationToken) =>
        UnderHostingTransientGateAsync(() =>
        {
            lock (_sync)
            {
                if (interaction.View.Document.SessionId != _sessionIdentity) return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Stale));
                if (interaction.Retired || !ReferenceEquals(interaction, _hostingInteraction)) return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.NoChange, new Unit()));
                RetireHostingInteraction("Cancelled");
                ScheduleHostingExpiry();
                return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.TransientChanged));
            }
        }, cancellationToken);
}
