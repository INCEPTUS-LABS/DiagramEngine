using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Toolbox;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramToolbox
{
    private ToolboxSnapshot CaptureHostingToolbox(ViewGuard guard)
    {
        var catalog = _hostingOptions!.Contributions.Toolbox;
        string? Unavailable(ToolboxItemId id, bool connection) =>
            _accessMode == EditingSessionAccessMode.ReadOnly ? "DIAGRAM_ACCESS_DENIED" :
            !connection && !_hostingOptions.Contributions.Placement.TryGetRegistration(id, out _) ? "DIAGRAM_PLACEMENT_UNAVAILABLE" : null;
        var items = catalog.Items.Select(item => new ToolDescriptor(item.ItemId, item.GroupId.Value,
            item.DisplayName, item.Icon.IconKey, item.Order, ArgumentSchema.Empty,
            Unavailable(item.ItemId, false) is null, Unavailable(item.ItemId, false)))
            .Concat(catalog.ConnectionItems.Select(item => new ToolDescriptor(item.ItemId, item.GroupId.Value,
                item.DisplayName, item.Icon.IconKey, item.Order, ArgumentSchema.Empty,
                Unavailable(item.ItemId, true) is null, Unavailable(item.ItemId, true))))
            .OrderBy(item => Array.FindIndex(catalog.Groups.ToArray(), g => g.GroupId.Value == item.Group))
            .ThenBy(item => item.Order).ThenBy(item => item.ToolId.Value, StringComparer.Ordinal).ToImmutableArray();
        return new(guard, items);
    }
    ValueTask<Operation<ToolboxSnapshot>> IDiagramToolbox.GetAsync(ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync) return ValueTask.FromResult(!Matches(expected) ? HostingResult<ToolboxSnapshot>(OperationStatus.Stale) :
                HostingResult<ToolboxSnapshot>(OperationStatus.Succeeded, CaptureHostingToolbox(expected)));
        }, cancellationToken, () => Matches(expected));

    ValueTask<Operation<InteractionToken>> IDiagramToolbox.ActivateAsync(ToolRequest tool, ViewGuard expected, CancellationToken cancellationToken) =>
        BeginHostingToolAsync(tool, expected, external: false, cancellationToken);
    ValueTask<Operation<InteractionToken>> IDiagramToolbox.BeginExternalDropAsync(ToolRequest tool, ViewGuard expected, CancellationToken cancellationToken) =>
        BeginHostingToolAsync(tool, expected, external: true, cancellationToken);
    private ValueTask<Operation<InteractionToken>> BeginHostingToolAsync(ToolRequest tool, ViewGuard expected, bool external, CancellationToken cancellationToken) =>
        UnderHostingTransientGateAsync(() =>
        {
            lock (_sync)
            {
                PruneHostingResources();
                if (!Matches(expected)) return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Stale));
                if (_accessMode == EditingSessionAccessMode.ReadOnly) return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "ACCESS_DENIED"));
                if (tool.ToolId is null || tool.Arguments is null || tool.Arguments.Fields.Count != 0)
                    return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT"));
                var descriptor = CaptureHostingToolbox(expected).Tools.SingleOrDefault(t => t.ToolId == tool.ToolId);
                if (descriptor is null || !descriptor.Available || external && !_hostingOptions!.Contributions.Placement.TryGetRegistration(tool.ToolId, out _))
                    return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Unavailable, reason: "TOOL_UNAVAILABLE"));
                var current = EditorState.CaptureSnapshot();
                if (_hostingInteractionCleanupPending || _hostingInteraction is not null || current.ActiveGesture is not null)
                    return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE"));
                cancellationToken.ThrowIfCancellationRequested();
                var next = new EditorStateSnapshot(current.Selection, current.HoveredObjectId, tool.ToolId.Value,
                    current.FocusTargetId, current.Viewport, temporaryFeedback: [], toolState: tool.Arguments.Fields,
                    semanticSceneSelection: current.SemanticSceneSelection);
                if (_hostingOptions!.Contributions.Toolbox.ConnectionItems.SingleOrDefault(t => t.ItemId == tool.ToolId) is { } connection)
                {
                    var state = CaptureStateUnderLock();
                    if (!state.IsGraphicalInteractionEnabled || state.ProjectedGraph is null ||
                        !_hostingOptions.Contributions.Connections.TryGetRegistration(connection.CreationId, out var registration))
                        return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Unavailable, reason: "CONNECTION_UNAVAILABLE"));
                    next = ConnectionToolState.WithSelection(current, connection.CreationId,
                        CaptureConnectionSources(state, _document!.CaptureSnapshot(), registration));
                }
                if (!EditorState.TryUpdate(current, next)) return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Stale));
                _hostingInteraction = new(expected, external ? "ExternalDrop" : "Tool", HostingTimeProvider.GetTimestamp());
                PublishHosting(DiagramNotificationKind.InteractionChanged);
                ScheduleHostingExpiry();
                return ValueTask.FromResult(HostingResult<InteractionToken>(OperationStatus.Succeeded, _hostingInteraction, OperationEffect.TransientChanged));
            }
        }, cancellationToken, () => Matches(expected));

    private bool CurrentHostingPlacement(InteractionToken placement) => ReferenceEquals(placement, _hostingInteraction) &&
        !placement.Retired && placement.Kind is "ExternalDrop" or "Tool" && Matches(placement.View);
    private bool EvaluateHostingPlacement(HostingGeometryFrame frame, ClientPointRequest point,
        out Canvas2DPlacementEvaluation? evaluation, out ToolboxPlacementRegistration? registration,
        out ImmutableArray<Inceptus.DiagramEngine.Contracts.Diagnostics.Diagnostic> diagnostics)
    {
        evaluation = null; registration = null; diagnostics = [];
        if (MapHostingPoint(frame, point).IsClipped || EditorState.CaptureSnapshot().ActiveToolId is not { } tool ||
            !_hostingOptions!.Contributions.Placement.TryGetRegistration(new(tool), out registration)) return false;
        var mapped = MapHostingPoint(frame, point);
        return new Canvas2DPlacementEvaluator().TryEvaluate(CaptureStateUnderLock(), frame.Document,
            registration.SupportsGrid ? GridSettings : null, new HostingCreationIdentities(), new(tool), registration,
            mapped.Surface.Position, out evaluation, out diagnostics);
    }
    ValueTask<Operation<PlacementPreview>> IDiagramToolbox.PreviewExternalDropAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken) =>
        placement.Kind == "ExternalDrop" ? PreviewHostingCanvasPlacementAsync(placement, point, cancellationToken) :
            ValueTask.FromResult(HostingResult<PlacementPreview>(OperationStatus.Stale));
    private ValueTask<Operation<PlacementPreview>> PreviewHostingCanvasPlacementAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken) =>
        UnderMeasuredHostingTransientGateAsync(() => ValueTask.FromResult(PreviewHostingPlacement(placement, point)), cancellationToken);
    private ValueTask<Operation<Unit>> ClearHostingPlacementPreviewAsync(CancellationToken cancellationToken) =>
        UnderHostingTransientGateAsync(() =>
        {
            lock (_sync)
            {
                var old = EditorState.CaptureSnapshot();
                var feedback = old.TemporaryFeedback.Where(f => f.Id != Canvas2DPlacementEvaluator.PlacementPreviewId).ToImmutableArray();
                if (old.TemporaryFeedback.Length == feedback.Length) return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.NoChange, new Unit()));
                EditorState.TryUpdate(old, new(old.Selection, old.HoveredObjectId, old.ActiveToolId, old.FocusTargetId, old.Viewport,
                    old.ActiveGesture, feedback, old.ToolState, old.SemanticSceneSelection));
                PublishHosting(DiagramNotificationKind.InteractionChanged);
                return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.TransientChanged));
            }
        }, cancellationToken);

    private Operation<PlacementPreview> PreviewHostingPlacement(InteractionToken placement, ClientPointRequest point)
    {
        lock (_sync)
        {
            PruneHostingResources();
            if (!CurrentHostingPlacement(placement) || point.Surface.SessionId != _sessionIdentity || point.Surface.AttachmentId != _attachmentIdentity)
                return HostingResult<PlacementPreview>(OperationStatus.Stale);
            if (CaptureHostingGeometryFrame() is not { } frame)
                return HostingResult<PlacementPreview>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
            if (!ReferenceEquals(frame.Guard.Surface, point.Surface)) return HostingResult<PlacementPreview>(OperationStatus.Stale);
            if (!EvaluateHostingPlacement(frame, point, out var evaluation, out _, out var diagnostics))
                return HostingResult<PlacementPreview>(OperationStatus.Unavailable, diagnostics: diagnostics);
            var current = EditorState.CaptureSnapshot();
            var feedback = current.TemporaryFeedback.Where(f => f.Id != Canvas2DPlacementEvaluator.PlacementPreviewId)
                .Concat(evaluation!.Feedback is { } preview ? [preview] : []).ToImmutableArray();
            var changed = !current.TemporaryFeedback.SequenceEqual(feedback);
            if (changed)
            {
                var next = new EditorStateSnapshot(current.Selection, current.HoveredObjectId, current.ActiveToolId, current.FocusTargetId,
                    current.Viewport, current.ActiveGesture, feedback, current.ToolState, current.SemanticSceneSelection);
                if (!EditorState.TryUpdate(current, next)) return HostingResult<PlacementPreview>(OperationStatus.Stale);
                PublishHosting(DiagramNotificationKind.InteractionChanged);
            }
            placement.LastProgressAt = HostingTimeProvider.GetTimestamp();
            ScheduleHostingExpiry();
            var attachment = evaluation!.Request.Candidate?.Target;
            return HostingResult<PlacementPreview>(OperationStatus.Succeeded, new PlacementPreview(placement, frame.Guard,
                evaluation.Request.TargetScopeId, evaluation.Region is { } region ? new(frame.Guard.View.Context, region.Id) : null,
                attachment is null ? null : new TargetRef.Visual(attachment.VisualStateId, attachment.SemanticElementId, SemanticOwnerKind.Element),
                evaluation.IsAllowed, OperationDiagnostics.Copy(evaluation.Diagnostics, DiagnosticPhase.Planning, _hostingOptions!.Limits.OperationDiagnostics), evaluation.Feedback?.Bounds), changed ? OperationEffect.TransientChanged : OperationEffect.None);
        }
    }
    ValueTask<Operation<CommitReceipt>> IDiagramToolbox.CommitExternalDropAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken) =>
        placement.Kind == "ExternalDrop" ? CommitHostingPlacementAsync(placement, point, cancellationToken) :
            ValueTask.FromResult(HostingResult<CommitReceipt>(OperationStatus.Stale));
    private ValueTask<Operation<CommitReceipt>> CommitHostingPlacementAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(async () =>
        {
            ICommand command;
            DocumentGuard expected;
            TargetRef.Visual created;
            lock (_sync)
            {
                PruneHostingResources();
                if (!CurrentHostingPlacement(placement) || point.Surface.SessionId != _sessionIdentity || point.Surface.AttachmentId != _attachmentIdentity)
                    return HostingResult<CommitReceipt>(OperationStatus.Stale);
                cancellationToken.ThrowIfCancellationRequested();
                var frame = CaptureHostingGeometryFrame();
                if (frame is null)
                {
                    RetireHostingInteraction("CompletionUnavailable");
                    ScheduleHostingExpiry();
                    return HostingResult<CommitReceipt>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
                }
                if (!ReferenceEquals(frame.Guard.Surface, point.Surface)) return HostingResult<CommitReceipt>(OperationStatus.Stale);
                var evaluated = EvaluateHostingPlacement(frame, point, out var evaluation, out var registration, out var diagnostics);
                // Final evaluation is fresh; a preview is never a commit capability. End
                // this admitted attempt before using the one canonical command path.
                RetireHostingInteraction("Completed");
                ScheduleHostingExpiry();
                if (!evaluated) return HostingResult<CommitReceipt>(OperationStatus.Unavailable, diagnostics: diagnostics);
                var planned = Canvas2DPlacementPlanner.Plan(evaluation!, registration!, _hostingOptions!.Contributions.SpatialEdits);
                if (!planned.Succeeded || planned.Plan is null) return HostingResult<CommitReceipt>(OperationStatus.Rejected, diagnostics: planned.Diagnostics);
                command = planned.Plan.Command;
                created = new(planned.Plan.CreatedVisualStateId, planned.Plan.CreatedSemanticElementId, SemanticOwnerKind.Element);
                expected = frame.Guard.View.Document;
                if (!Matches(expected)) return HostingResult<CommitReceipt>(OperationStatus.Stale);
            }
            var committed = await ExecuteHostingCommandUnderGateAsync(command, expected, cancellationToken).ConfigureAwait(false);
            if (!committed.Commit.HasValue) return committed;
            var completed = await CompleteHostingActionUnderGateAsync(new NativeActionCompletion(Selection: new(SelectionMode.Replace, [created])), committed, cancellationToken).ConfigureAwait(false);
            var outcome = (ActionOutcome.Committed)completed.Value.Value;
            var completionDiagnostics = completed.Diagnostics;
            if (outcome.Completion is { Status: not ActionCompletionStatus.Applied } completion)
                completionDiagnostics = completionDiagnostics.Insert(0, new("DIAGRAM_PLACEMENT_COMPLETION_" + completion.Status.ToString().ToUpperInvariant(),
                    Inceptus.DiagramEngine.Contracts.Diagnostics.DiagnosticSeverity.Warning, DiagnosticPhase.Runtime,
                    "Placement committed, but selection completion did not finish.")).AddRange(completion.Diagnostics);
            return new Operation<CommitReceipt>(completed.Id, OperationStatus.Succeeded, outcome.Receipt, completed.Effect, completed.Commit,
                completed.StateVersion, BoundHostingDiagnostics(completionDiagnostics));
        }, cancellationToken);
}
