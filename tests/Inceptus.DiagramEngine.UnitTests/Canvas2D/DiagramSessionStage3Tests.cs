using System.Collections.Immutable;
using System.Reflection;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Fact]
    public async Task Stage3ActionCannotExecuteAnEffectDifferentFromItsDescriptor()
    {
        await using var session = await Stage3Session(actionPolicy: new Stage3Actions { DeclaredEffect = NativeActionEffect.Inspection });
        var context = await Stage3Context(session);
        var action = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.Inspection);
        var before = session.CaptureState();
        var invoked = await session.Actions.InvokeAsync(action.Token!, ActionArguments.Empty);
        Assert.Equal(OperationStatus.Failed, invoked.Status);
        Assert.Contains(invoked.Diagnostics, d => d.Code == "DIAGRAM_ACTION_EFFECT_INVALID");
        Assert.Equal(OperationStatus.Stale, (await session.Actions.InvokeAsync(action.Token!, ActionArguments.Empty)).Status);
        Assert.Same(before, session.CaptureState());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stage3PropertySchemasRejectExcessAndInvalidFieldsWithoutAllocatingDrafts(bool invalid)
    {
        await using var session = await Stage3Session(limits: new SessionLimits { ArgumentFields = 16 }, propertyPolicy: new Stage3SchemaPolicy(invalid));
        var result = await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session));
        Assert.Equal(invalid ? OperationStatus.Failed : OperationStatus.Rejected, result.Status);
        Assert.False(result.Value.HasValue);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    private sealed class Stage3SchemaPolicy(bool invalid) : INativePropertyPolicy
    {
        public NativePropertyDefinition? Inspect(NativeActionContext context, PropertyTarget target) =>
            new("test:schema", 1, [.. Enumerable.Range(0, invalid ? 1 : 17).Select(i =>
                new PropertyField("field:" + i, "Field", PropertyValueKind.Text, PropertyValue.FromText("value"), false, false, null,
                    invalid ? [PropertyValue.FromBoolean(true)] : []))], [], []);
        public NativeActionPlanResult Plan(NativeActionContext context, PropertyTarget target, PropertyPatch patch) => new NativeActionPlanResult.Ready(new NativeActionPlan.NoChange());
    }

    [Fact]
    public async Task Stage3ReadonlyPublicFacetsRejectNativeEditsAndAllowTransientInspection()
    {
        await using var session = await Stage3Session(NativeAccessMode.ReadOnly);
        await Stage3LoadNodes(session);
        var guard = Guard(session);
        TargetRef target = new TargetRef.Visual(new("visual:1"), new("node:1"), SemanticOwnerKind.Element);
        Assert.Equal(OperationStatus.Rejected, (await session.Editing.ApplyAsync(new EditIntent.Delete([target]), new EditGuard.Document(guard))).Status);
        Assert.Equal(OperationStatus.Rejected, (await session.Editing.ApplyAsync(new EditIntent.SetLabelText(target, "Denied"), new EditGuard.Document(guard))).Status);
        Assert.Equal(OperationStatus.Rejected, (await session.Toolbox.ActivateAsync(new(new("bpmn:toolbox:task"), ActionArguments.Empty), session.CaptureState().Guards.View.Value.Value)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Selection.SetAsync(new(SelectionMode.Replace, [target]), session.CaptureState().Guards.View.Value.Value)).Status);
        var context = (await session.Contexts.ResolveAsync(new ContextRequest.Exact([target], guard))).Value.Value;
        var catalog = (await session.Actions.GetAsync(context.Token, new())).Value.Value;
        Assert.All(catalog.Actions.Where(a => a.Effect is NativeActionEffect.NativeEdit or NativeActionEffect.History or NativeActionEffect.Interaction), a => Assert.Null(a.Token));
        var sheet = (await session.Properties.InspectAsync(new PropertyTarget.Native(target), guard)).Value.Value;
        Assert.Null(sheet.Edit);
        Assert.All(sheet.Fields, field => Assert.True(field.ReadOnly));
        Assert.Equal(OperationStatus.Succeeded, (await session.Viewport.ApplyAsync(new ViewportIntent.Pan(new(5, 6)), session.CaptureState().Guards.View.Value.Value)).Status);
        Assert.Equal(guard.Revision, Guard(session).Revision);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    private static async Task<IDiagramSession> Stage3Session(NativeAccessMode access = NativeAccessMode.Editable,
        SessionLimits? limits = null, INativeActionPolicy? actionPolicy = null, INativePropertyPolicy? propertyPolicy = null)
    {
        var bpmn = BpmnPlugin.CreateContributions(new BpmnPluginOptions());
        var contributions = actionPolicy is null && propertyPolicy is null ? bpmn : new DiagramContributions(bpmn.CommandHandlers, bpmn.CommandValidators, bpmn.HistoryPolicies,
            bpmn.AnchorPolicies, nativeProperties: propertyPolicy is null ? bpmn.NativeProperties : [new NativePropertyRegistration("test:properties", propertyPolicy)],
            nativeActions: actionPolicy is null ? [] : [new NativeActionRegistration("test:actions", 0, actionPolicy)]);
        var session = (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(access, contributions, limits ?? new()))).Value.Value;
        await Load(session);
        return session;
    }
    private static async Task<ContextToken> Stage3Context(IDiagramSession session) =>
        (await session.Contexts.ResolveAsync(new ContextRequest.Exact([], Guard(session)))).Value.Value.Token;
    private static PropertyPatch PublicationPatch(string title) => new(new Dictionary<string, PropertyValue>
    {
        ["publication:code"] = PropertyValue.FromText("stage-three"),
        ["publication:title"] = PropertyValue.FromText(title)
    }.ToImmutableDictionary());

    private static async Task Stage3LoadNodes(IDiagramSession session, int count = 3)
    {
        var basis = DocumentFactory.CreateEmpty(new DocumentId("stage3:nodes")).Document!.CaptureSnapshot();
        var elements = Enumerable.Range(0, count).Select(i => new SemanticElementSnapshot(new SemanticElementId("node:" + i),
            Inceptus.DiagramEngine.Bpmn.Semantics.BpmnSemanticTypes.Task, [KeyValuePair.Create("BPMN.Name", PropertyValue.FromText("Node " + i))])).ToArray();
        var visuals = elements.Select((e, i) => new VisualStateSnapshot(new VisualStateId("visual:" + i), e.Id,
            new PointD(i % 40 * 150, i / 40 * 100), new SizeD(100, 60), VisualPlacementMode.Manual));
        var document = Runtime.Documents.NativeDocumentSerializationTests.PrepareCodecSnapshot(new DocumentSnapshot(
            new SemanticModelSnapshot(basis.DocumentId, basis.Revision, elements), new VisualModelSnapshot(basis.DocumentId, basis.Revision, visuals), basis.Metadata));
        var prepared = await new NativeDocumentService().PrepareAsync(document, new NativePreparationOptions());
        Assert.Equal(OperationStatus.Succeeded, prepared.Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.ReplaceAsync(prepared.Value.Value, new ReplacementRequest(Expect(session), new InitialPresentationRequest()))).Status);
    }
    [Fact]
    public async Task Stage3SelectionOrderIsDistinctFromCanonicalOwnersAndDoesNotMutateDocument()
    {
        await using var session = await Stage3Session();
        await Stage3LoadNodes(session);
        var before = session.Documents.Capture().Value.Value.Document;
        int[] order = [2, 0, 1];
        var targets = order.Select(i => (TargetRef)new TargetRef.Visual(new("visual:" + i), new("node:" + i), SemanticOwnerKind.Element)).ToImmutableArray();
        var selected = await session.Selection.SetAsync(new(SelectionMode.Replace, targets, Primary: targets[1]), session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, selected.Status);
        Assert.Equal<TargetRef>(targets, selected.Value.Value.Representations);
        Assert.Equal(targets[1], selected.Value.Value.Primary);
        string[] owners = ["node:0", "node:1", "node:2"];
        Assert.Equal(owners, selected.Value.Value.Owners.Cast<TargetRef.SemanticElement>().Select(t => t.Id.Value));
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        var keyboard = (await session.Contexts.ResolveAsync(new ContextRequest.Keyboard(selected.Value.Value.Guard))).Value.Value;
        Assert.Null(keyboard.ActualPart);
        Assert.Null(keyboard.Anchor);
        Assert.Equal<TargetRef>(targets, keyboard.Targets);
        await session.Selection.ClearAsync(session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(OperationStatus.Stale, (await session.Contexts.ValidateAsync(keyboard.Token, ContextUse.InspectSemantic)).Status);
        Assert.Equal<TargetRef>(targets, selected.Value.Value.Representations);
    }
    [Fact]
    public async Task Stage3SemanticContextAndDraftSurvivePanAndZoomButNotNativeEdit()
    {
        await using var session = await Stage3Session();
        var context = await Stage3Context(session);
        var edit = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value.Edit!;
        var guard = session.CaptureState().Guards.View.Value.Value;
        var document = session.Documents.Capture().Value.Value.Document;
        Assert.Equal(OperationStatus.Succeeded, (await session.Viewport.ApplyAsync(new ViewportIntent.Pan(new VectorD(23, -10)), guard)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(99), guard)).Status);
        Assert.Equal(4, session.CaptureState().Viewport.Value.Value.Viewport.Zoom);
        Assert.Equal(OperationStatus.Rejected, (await session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(double.NaN), guard)).Status);
        Assert.Same(document, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        Assert.Equal(OperationStatus.Succeeded, (await session.Contexts.ValidateAsync(context, ContextUse.InspectSemantic)).Status);
        Assert.True((await session.Properties.ValidateDraftAsync(edit, PublicationPatch("After pan"))).Value.Value.IsValid);
        Assert.Equal(OperationStatus.Succeeded, (await session.Properties.ApplyAsync(edit, PublicationPatch("After pan"))).Status);
        Assert.Equal(OperationStatus.Stale, (await session.Viewport.ApplyAsync(new ViewportIntent.ActualSize(), guard)).Status);
    }

    [Fact]
    public async Task Stage3PropertyDraftIsAdvisoryAndApplyConsumesTokenThroughOneHistoryEntry()
    {
        await using var session = await Stage3Session();
        var before = session.Documents.Capture().Value.Value.Document;
        var state = session.CaptureState();
        var sheet = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value;
        Assert.NotNull(sheet.Edit);
        Assert.Same(state, session.CaptureState());
        Assert.True((await session.Properties.ValidateDraftAsync(sheet.Edit, PublicationPatch("Changed"))).Value.Value.IsValid);
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.Same(state, session.CaptureState());
        var result = await session.Properties.ApplyAsync(sheet.Edit, PublicationPatch("Changed"));
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        Assert.Equal(before.Revision.Increment(), result.Commit.Value.AfterRevision);
        Assert.Equal(1, session.CaptureState().History.EntryCount);
        Assert.Equal(OperationStatus.Stale, (await session.Properties.ApplyAsync(sheet.Edit, PublicationPatch("Again"))).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
        Assert.Equal(before.Publication, session.Documents.Capture().Value.Value.Document.Publication);
    }
    [Fact]
    public async Task Stage3InvalidPropertyCombinationIsAtomicAndCorrectable()
    {
        await using var session = await Stage3Session();
        var before = session.Documents.Capture().Value.Value.Document;
        var edit = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value.Edit!;
        var invalid = PublicationPatch("Bad") with { Fields = PublicationPatch("Bad").Fields.Add("bpmn:appearance.scheme", PropertyValue.FromText("white")) };
        Assert.False((await session.Properties.ValidateDraftAsync(edit, invalid)).Value.Value.IsValid);
        Assert.Equal(OperationStatus.Rejected, (await session.Properties.ApplyAsync(edit, invalid)).Status);
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(OperationStatus.Succeeded, (await session.Properties.ApplyAsync(edit, PublicationPatch("Corrected"))).Status);
    }
    [Fact]
    public async Task Stage3ReadOnlyPropertiesAreInspectableWithoutEditTokens()
    {
        await using var session = await Stage3Session(NativeAccessMode.ReadOnly);
        var sheet = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value;
        Assert.Null(sheet.Edit);
        Assert.All(sheet.Fields, field => Assert.True(field.ReadOnly));
        Assert.False(session.CaptureState().History.CanUndo);
    }
    [Fact]
    public async Task Stage3ContextReleaseDoesNotRetireIndependentPropertyDraft()
    {
        await using var session = await Stage3Session();
        var context = await Stage3Context(session);
        var edit = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value.Edit!;
        Assert.Equal(OperationStatus.Succeeded, (await session.Contexts.ReleaseAsync(context)).Status);
        Assert.Equal(OperationStatus.NoChange, (await session.Contexts.ReleaseAsync(context)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Properties.ApplyAsync(edit, PublicationPatch("Still current"))).Status);
    }
    [Fact]
    public async Task Stage3ContextAndDraftLimitsRecoverAfterReleaseOrExactExpiry()
    {
        await using var session = await Stage3Session(limits: new SessionLimits { ContextTokens = 1, PropertyTokens = 1, ContextLifetime = TimeSpan.FromSeconds(30), PropertyLifetime = TimeSpan.FromMinutes(5) });
        var clock = new Stage3Clock();
        DiagramSessionFactory.Resolve(session).HostingTimeProvider = clock;
        var context = await Stage3Context(session);
        Assert.Equal(OperationStatus.Rejected, (await session.Contexts.ResolveAsync(new ContextRequest.Exact([], Guard(session)))).Status);
        clock.Advance(TimeSpan.FromSeconds(30));
        var expired = await session.Contexts.ValidateAsync(context, ContextUse.InspectSemantic);
        Assert.Equal(OperationStatus.Stale, expired.Status);
        Assert.Contains(expired.Diagnostics, d => d.Code == "DIAGRAM_TOKEN_EXPIRED");
        Assert.NotNull(await Stage3Context(session));
        var edit = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value.Edit!;
        Assert.Equal(OperationStatus.Rejected, (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Status);
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(OperationStatus.Stale, (await session.Properties.ApplyAsync(edit, PublicationPatch("Expired"))).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Status);
    }
    [Fact]
    public async Task Stage3ActionDiscoveryIsPureSupersedesSameQueryAndInvocationIsOneShot()
    {
        var policy = new Stage3Actions();
        await using var session = await Stage3Session(actionPolicy: policy);
        var context = await Stage3Context(session);
        var before = session.CaptureState();
        var first = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        var second = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        Assert.Same(before, session.CaptureState());
        Assert.Equal(0, policy.PlanCalls);
        Assert.Equal(OperationStatus.Stale, (await session.Actions.InvokeAsync(first, ActionArguments.Empty)).Status);
        var result = await session.Actions.InvokeAsync(second, ActionArguments.Empty);
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        Assert.IsType<ActionOutcome.Committed>(result.Value.Value);
        Assert.Equal(1, policy.PlanCalls);
        Assert.Equal(1, session.CaptureState().History.EntryCount);
        Assert.Equal(OperationStatus.Stale, (await session.Actions.InvokeAsync(second, ActionArguments.Empty)).Status);
    }
    [Fact]
    public async Task Stage3OversizedCatalogReturnsNoPartialTokensAndDoesNotSupersedePriorCatalog()
    {
        var policy = new Stage3Actions();
        await using var session = await Stage3Session(limits: new SessionLimits { ActionDescriptors = 16 }, actionPolicy: policy);
        var context = await Stage3Context(session);
        var original = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        policy.Count = 17;
        var overflow = await session.Actions.GetAsync(context, new());
        Assert.Equal(OperationStatus.Rejected, overflow.Status);
        Assert.False(overflow.Value.HasValue);
        policy.Count = 1;
        Assert.Equal(OperationStatus.Succeeded, (await session.Actions.InvokeAsync(original, ActionArguments.Empty)).Status);
    }
    [Fact]
    public async Task Stage3ForeignAndReplacedContextsCannotBeReboundByCapturedRequest()
    {
        await using var first = await Stage3Session();
        await using var second = await Stage3Session();
        var context = await Stage3Context(first);
        Assert.Equal(OperationStatus.Stale, (await second.Contexts.ResolveAsync(new ContextRequest.Captured(context.Captured, ContextUse.InspectSemantic))).Status);
        await Edit(first);
        Assert.Equal(OperationStatus.Stale, (await first.Contexts.ResolveAsync(new ContextRequest.Captured(context.Captured, ContextUse.InspectSemantic))).Status);
        Assert.Equal(OperationStatus.Stale, (await first.Contexts.ValidateAsync(context, ContextUse.InspectSemantic)).Status);
    }
    [Fact]
    public async Task Stage3DisposalRetiresEveryContextActionAndPropertyToken()
    {
        var session = await Stage3Session(actionPolicy: new Stage3Actions());
        var context = await Stage3Context(session);
        var action = (await session.Actions.GetAsync(context, new())).Value.Value.Actions.Single(a => a.Effect == NativeActionEffect.NativeEdit).Token!;
        var edit = (await session.Properties.InspectAsync(new PropertyTarget.Document(), Guard(session))).Value.Value.Edit!;
        await session.DisposeAsync();
        Assert.Equal(OperationStatus.Disposed, (await session.Actions.InvokeAsync(action, ActionArguments.Empty)).Status);
        Assert.Equal(OperationStatus.Disposed, (await session.Properties.ApplyAsync(edit, PublicationPatch("Closed"))).Status);
        var owner = DiagramSessionFactory.Resolve(session);
        foreach (var name in new[] { "_hostingContexts", "_hostingActions", "_hostingProperties" })
        {
            var collection = typeof(EditingSession).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner)!;
            Assert.Equal(0, collection.GetType().GetProperty("Count")!.GetValue(collection));
        }
        Assert.Null(typeof(EditingSession).GetField("_hostingInteraction", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
        Assert.Null(typeof(EditingSession).GetField("_hostingTokenTimer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(owner));
    }
    private sealed class Stage3Clock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        internal void Advance(TimeSpan duration) => _timestamp += duration.Ticks;
    }
    private sealed class Stage3Actions : INativeActionPolicy
    {
        internal NativeActionEffect DeclaredEffect { get; init; } = NativeActionEffect.NativeEdit;
        internal int Count { get; set; } = 1;
        internal int PlanCalls { get; private set; }
        public ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query) =>
            [.. Enumerable.Range(0, Count).Select(i => new NativeActionDefinition(new("test:action/" + i), "test", i, "test", "Test", null,
                true, true, null, DeclaredEffect, ArgumentSchema.Empty, NativeActionDependencies.Document))];
        public NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action, ActionArguments arguments, IDocumentCreationIdentityProvider identities)
        {
            PlanCalls++;
            return new NativeActionPlanResult.Ready(new NativeActionPlan.Command(new UpdateDocumentPublicationCommand(context.Document.DocumentId,
                context.Document.Revision, "action", "Executed", null)));
        }
    }
}
