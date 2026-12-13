using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Toolbox;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Theory]
    [InlineData("cancel")]
    [InlineData("edit")]
    [InlineData("replace")]
    [InlineData("dispose")]
    public async Task Stage3CompletionAfterCommitCannotLoseReceiptOrActOnChangedAttachment(string transition)
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        var guard = Guard(session);
        var committed = await session.Commands.ExecuteAsync(new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision,
            "completion", "Committed", null), guard);
        Assert.True(committed.Commit.HasValue);
        using var cancellation = new CancellationTokenSource();
        switch (transition)
        {
            case "cancel": cancellation.Cancel(); break;
            case "edit": await Edit(session); break;
            case "replace": await Stage3LoadNodes(session); break;
            case "dispose": await session.DisposeAsync(); break;
        }
        // Controlled scheduling at the actual post-commit dispatcher boundary. This does
        // not claim a browser race; no synthetic command or second History path is used.
        var before = session.CaptureState();
        var result = await Inceptus.DiagramEngine.Canvas2D.EditingSession.DiagramSessionFactory.Resolve(session)
            .CompleteHostingActionUnderGateAsync(new NativeActionCompletion(Selection: new(SelectionMode.Replace,
                [new TargetRef.Visual(new("visual:1"), new("node:1"), SemanticOwnerKind.Element)])), committed, cancellation.Token);
        var outcome = Assert.IsType<ActionOutcome.Committed>(result.Value.Value);
        Assert.Equal(committed.Commit.Value, outcome.Receipt);
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        Assert.True(result.Effect.HasFlag(OperationEffect.NativeCommitted));
        Assert.Equal(transition == "cancel" ? ActionCompletionStatus.Cancelled : ActionCompletionStatus.Unavailable, outcome.Completion!.Status);
        Assert.Same(before, session.CaptureState());
    }

    [Fact]
    public async Task Stage3NativeAddProcessPlanAllocatesOnceAndCarriesExactNavigationIdentity()
    {
        await using var session = await Stage3Session();
        var document = session.Documents.Capture().Value.Value.Document;
        var policy = BpmnPlugin.CreateContributions(new BpmnPluginOptions()).NativeActions.Single(r => r.PolicyId == "bpmn:native-actions").Policy;
        var context = new NativeActionContext(document, [], null, session.CaptureState().Guards.View.Value.Value.Context,
            [], NativeAccessMode.Editable, null, new());
        var identities = new Stage3CreationIdentities();
        var before = session.CaptureState();
        var action = policy.Describe(context, new()).Single(a => a.Key.ActionId == "bpmn:background-action/add-process");
        Assert.True(action.Available);
        Assert.Equal(0, identities.Count);
        var ready = Assert.IsType<NativeActionPlanResult.Ready>(policy.Plan(context, action.Key, ActionArguments.Empty, identities));
        var plan = Assert.IsType<NativeActionPlan.Command>(ready.Plan);
        var command = Assert.IsType<CreateTopLevelDocumentScopeCommand>(plan.Value);
        Assert.Equal(command.ScopeId, Assert.IsType<NavigationIntent.OpenScope>(plan.Completion!.Navigation).Scope);
        Assert.Null(plan.Completion.Selection);
        Assert.Equal(1, identities.Count);
        Assert.Same(before, session.CaptureState());
    }

    [Fact]
    public async Task Stage3AddPoolPlanPreservesExactSemanticSelectionIdentity()
    {
        await using var session = await Stage3Session();
        var inspected = await session.Properties.InspectAsync(new PropertyTarget.Model(
            Inceptus.DiagramEngine.Bpmn.Profiles.BpmnModelProfiles.OrganizationalId), Guard(session));
        var patch = new PropertyPatch(ImmutableDictionary<string, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue>.Empty
            .Add("model:available", Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromBoolean(true)));
        var applied = await session.Properties.ApplyAsync(inspected.Value.Value.Edit!, patch);
        Assert.Equal(OperationStatus.Rejected, applied.Status);
        Assert.Contains(applied.Diagnostics, d => d.Code == "INCEPTUS.ROUTING.PREPARER.MISSING");
        // A pure planning fixture supplies the native profile state. It does not bypass
        // the detached session's production routing-preparation requirement.
        var basis = session.Documents.Capture().Value.Value.Document;
        var semantic = basis.SemanticModel;
        var document = new Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot(
            new Inceptus.DiagramEngine.Contracts.Semantics.SemanticModelSnapshot(basis.DocumentId, basis.Revision,
                semantic.Elements, semantic.Relationships, semantic.NestedScopes, semantic.ScopeMemberships,
                semantic.ModelProfiles.WithAvailability(Inceptus.DiagramEngine.Bpmn.Profiles.BpmnModelProfiles.OrganizationalId, true), semantic.ProfileAssignments),
            basis.VisualModel, basis.Metadata, basis.Publication);
        var context = new NativeActionContext(document, [], null, session.CaptureState().Guards.View.Value.Value.Context,
            [], NativeAccessMode.Editable, null, new());
        var policy = BpmnPlugin.CreateContributions(new BpmnPluginOptions()).NativeActions.Single(r => r.PolicyId == "bpmn:native-actions").Policy;
        var action = policy.Describe(context, new()).Single(a => a.Key.ActionId == "inceptus:organizational/background-action/add-pool");
        Assert.True(action.Available);
        var identities = new Stage3CreationIdentities();
        var plan = Assert.IsType<NativeActionPlan.Command>(Assert.IsType<NativeActionPlanResult.Ready>(policy.Plan(context, action.Key, ActionArguments.Empty, identities)).Plan);
        var command = Assert.IsType<Inceptus.DiagramEngine.Organizational.Commands.CreateOrganizationalPoolCommand>(plan.Value);
        Assert.Equal(command.PoolId, Assert.IsType<TargetRef.SemanticElement>(Assert.Single(plan.Completion!.Selection!.Targets)).Id);
        Assert.Equal(RepresentationPolicy.Exact, plan.Completion.Selection.Representations);
        Assert.Null(plan.Completion.Navigation);
        Assert.Equal(1, identities.Count);
    }

    private sealed class Stage3CreationIdentities : IDocumentCreationIdentityProvider
    {
        internal int Count { get; private set; }
        public DocumentCreationIdentity CreateIdentity()
        {
            Count++;
            return new(new("stage3:created:" + Count), new("stage3:created-visual:" + Count));
        }
    }

    [Fact]
    public async Task Stage3HostInputIssuesAnIndependentDraftAndCorrelatedNotification()
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        await using var notifications = session.WatchAsync(new()).GetAsyncEnumerator();
        Assert.True(await notifications.MoveNextAsync());
        TargetRef target = new TargetRef.Visual(new("visual:0"), new("node:0"), SemanticOwnerKind.Element);
        var context = (await session.Contexts.ResolveAsync(new ContextRequest.Exact([target], Guard(session)))).Value.Value;
        var action = (await session.Actions.GetAsync(context.Token, new(ActionIds: ["bpmn:edit-label"]))).Value.Value.Actions.Single().Token!;
        var result = await session.Actions.InvokeAsync(action, ActionArguments.Empty);
        var input = Assert.IsType<ActionOutcome.HostInputRequested>(result.Value.Value).Request;
        Assert.Equal(result.Id, input.Operation);
        Assert.NotNull(input.Sheet!.Edit);
        Assert.True(await notifications.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.HostInputRequested, notifications.Current.Kind);
        Assert.Same(input, notifications.Current.InputRequest);
        await session.Contexts.ReleaseAsync(context.Token);
        var name = input.Sheet.Fields.Single(f => f.Value?.Kind == Inceptus.DiagramEngine.Contracts.Properties.PropertyValueKind.Text && f.Value.TextValue == "Node 0");
        var patch = new PropertyPatch(ImmutableDictionary<string, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue>.Empty
            .Add(name.Id, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("Updated")));
        Assert.True((await session.Properties.ValidateDraftAsync(input.Sheet.Edit!, patch)).Value.Value.IsValid);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task Stage3NativeHistoryActionsUseTheExistingStackAndExpireWithHistory()
    {
        await using var session = await Stage3Session();
        await Edit(session);
        var context = await Stage3Context(session);
        var undo = (await session.Actions.GetAsync(context, new(ActionIds: ["diagram:undo"]))).Value.Value.Actions.Single().Token!;
        var result = await session.Actions.InvokeAsync(undo, ActionArguments.Empty);
        Assert.IsType<ActionOutcome.HistoryTransition>(result.Value.Value);
        Assert.True(session.CaptureState().History.CanRedo);
        Assert.Equal(OperationStatus.Stale, (await session.Actions.InvokeAsync(undo, ActionArguments.Empty)).Status);
    }

    [Fact]
    public async Task Stage3NativeCompletionSelectsTheExactIdentityOutsideHistory()
    {
        var policy = new Stage3CreationActions();
        await using var session = await Stage3Session(actionPolicy: policy);
        await Stage3LoadNodes(session);
        var result = await InvokeCreation(session);
        Assert.True(result.Status == OperationStatus.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        var committed = Assert.IsType<ActionOutcome.Committed>(result.Value.Value);
        Assert.Equal(ActionCompletionStatus.Applied, committed.Completion!.Status);
        Assert.Equal(result.Commit.Value, committed.Receipt);
        var target = Assert.IsType<TargetRef.Visual>(Assert.Single(session.CaptureState().Selection.Value.Value.Representations));
        Assert.Equal(policy.Created, target);
        Assert.Equal(1, session.CaptureState().History.EntryCount);
        Assert.True(result.Effect.HasFlag(OperationEffect.NativeCommitted));
        Assert.True(result.Effect.HasFlag(OperationEffect.TransientChanged));
        var undo = await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, undo.Status);
        Assert.Null(session.Documents.Capture().Value.Value.Document.Publication);
        await session.History.RedoAsync(session.CaptureState().Guards.History.Value.Value);
        Assert.Contains(session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates, v => v.Id == target.Id && v.SemanticElementId == target.OwnerId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Stage3CompletionFailureRetainsTheNativeReceipt(bool navigation)
    {
        var policy = new Stage3CreationActions { Navigate = navigation, MissingSelection = !navigation };
        await using var session = await Stage3Session(actionPolicy: policy);
        var result = await InvokeCreation(session);
        Assert.True(result.Status == OperationStatus.Succeeded, string.Join("; ", result.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        Assert.True(result.Commit.HasValue);
        var committed = Assert.IsType<ActionOutcome.Committed>(result.Value.Value);
        Assert.Equal(navigation ? ActionCompletionStatus.Unavailable : ActionCompletionStatus.Failed, committed.Completion!.Status);
        Assert.NotEmpty(committed.Completion.Diagnostics);
        Assert.Equal(result.Commit.Value, committed.Receipt);
        Assert.Equal(1, session.CaptureState().History.EntryCount);
        Assert.Empty(session.CaptureState().Selection.Value.Value.Representations);
    }

    [Fact]
    public async Task Stage3RejectedNativeCommandDoesNotRunCompletionAndConsumesAttempt()
    {
        var policy = new Stage3CreationActions { RejectCommand = true };
        await using var session = await Stage3Session(actionPolicy: policy);
        var context = await Stage3Context(session);
        var token = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        var result = await session.Actions.InvokeAsync(token, ActionArguments.Empty);
        Assert.Equal(OperationStatus.Rejected, result.Status);
        Assert.False(result.Commit.HasValue);
        Assert.Empty(session.CaptureState().Selection.Value.Value.Representations);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        Assert.Equal(OperationStatus.Stale, (await session.Actions.InvokeAsync(token, ActionArguments.Empty)).Status);
    }

    [Fact]
    public async Task Stage3CancelledBeforeAdmissionKeepsTheActionButInvalidArgumentsConsumeIt()
    {
        await using var session = await Stage3Session(actionPolicy: new Stage3CreationActions());
        var context = await Stage3Context(session);
        var token = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();
        Assert.Equal(OperationStatus.Cancelled, (await session.Actions.InvokeAsync(token, ActionArguments.Empty, cancelled.Token)).Status);
        var bad = new ActionArguments(ImmutableDictionary<string, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue>.Empty
            .Add("unknown", Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("x")));
        Assert.Equal(OperationStatus.Rejected, (await session.Actions.InvokeAsync(token, bad)).Status);
        Assert.Equal(OperationStatus.Stale, (await session.Actions.InvokeAsync(token, ActionArguments.Empty)).Status);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    private static async Task<Operation<ActionOutcome>> InvokeCreation(IDiagramSession session)
    {
        var context = await Stage3Context(session);
        var action = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        return await session.Actions.InvokeAsync(action, ActionArguments.Empty);
    }

    private sealed class Stage3CreationActions : INativeActionPolicy
    {
        internal bool Navigate { get; init; }
        internal bool MissingSelection { get; init; }
        internal bool RejectCommand { get; init; }
        internal TargetRef.Visual? Created { get; private set; }
        public ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query) =>
            [new(new("test:create"), "creation", 0, "create", "Create", null, true, true, null,
                NativeActionEffect.NativeEdit, ArgumentSchema.Empty, NativeActionDependencies.Document)];
        public NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action, ActionArguments arguments, IDocumentCreationIdentityProvider identities)
        {
            // Publication changes are executable in a detached Stage 2 session. Actual
            // creation also needs the retained routing preparer supplied with Stage 4.
            Created = new(new VisualStateId("visual:1"), new SemanticElementId("node:1"), SemanticOwnerKind.Element);
            ICommand command = RejectCommand ? new CreateTopLevelDocumentScopeCommand(context.Document.DocumentId, context.Document.Revision, context.Document.SemanticModel.RootScopeId) :
                new UpdateDocumentPublicationCommand(context.Document.DocumentId, context.Document.Revision, "completion", "Completed", null);
            TargetRef target = MissingSelection ? new TargetRef.SemanticElement(new SemanticElementId("missing")) : Created;
            return new NativeActionPlanResult.Ready(new NativeActionPlan.Command(command,
                Navigate ? new NativeActionCompletion(new NavigationIntent.OpenScope(new DocumentScopeId("unavailable"))) :
                    new NativeActionCompletion(Selection: new SelectionRequest(SelectionMode.Replace, [target]))));
        }
    }
}
