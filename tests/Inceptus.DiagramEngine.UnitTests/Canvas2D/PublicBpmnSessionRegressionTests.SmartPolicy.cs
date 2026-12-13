using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task Stage3SmartPolicyCarriesExactCreatedIdentityAndUsesTheExistingNativeHistory()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var state = DiagramSessionFactory.Resolve(fixture.Session).CaptureState();
        var document = fixture.Snapshot;
        var visual = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id.Value == "v-source");
        TargetRef target = new TargetRef.Visual(visual.Id, visual.SemanticElementId, SemanticOwnerKind.Element);
        var geometry = fixture.Session.CaptureState().Guards.Geometry.Value.Value;
        var context = new NativeActionContext(document, [target], null, state.PresentationContext, [target], NativeAccessMode.Editable,
            DiagramGeometryResolver.Describe(state, document, geometry), fixture.Session.CaptureState().Preferences.Grid);
        var policy = BpmnPlugin.CreateContributions(new BpmnPluginOptions()).NativeActions.Single(r => r.PolicyId == "bpmn:native-actions").Policy;
        var identities = new Stage3PolicyIdentities();
        var descriptor = policy.Describe(context, new()).Single(a => a.Key.ActionId == "bpmn:smart-next" && a.Key.VariantKey == "bpmn:toolbox:task");
        Assert.True(descriptor.Available);
        Assert.Equal(0, identities.Count);
        var planned = Assert.IsType<NativeActionPlan.Command>(Assert.IsType<NativeActionPlanResult.Ready>(policy.Plan(context, descriptor.Key, ActionArguments.Empty, identities)).Plan);
        var command = Assert.IsType<BpmnSmartCreateCommand>(planned.Value);
        var selected = Assert.IsType<TargetRef.Visual>(Assert.Single(planned.Completion!.Selection!.Targets));
        Assert.Equal(command.CreatedVisualStateId, selected.Id);
        Assert.Equal(RepresentationPolicy.Exact, planned.Completion.Selection.Representations);
        Assert.True(identities.Count > 0);
        Assert.Same(document, fixture.Snapshot);
        Assert.True((await fixture.ExecuteAsync(command)).Commit.HasValue);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var created = after.VisualModel.VisualStates.Single(v => v.Id == selected.Id);
        Assert.Equal(selected.OwnerId, created.SemanticElementId);
        Assert.Equal(state.HistoryStatus.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Contains(after.VisualModel.VisualStates, v => v.Id == command.ConnectorVisualStateId);
    }

    private sealed class Stage3PolicyIdentities : IDocumentCreationIdentityProvider
    {
        internal int Count { get; private set; }
        public DocumentCreationIdentity CreateIdentity()
        {
            Count++;
            return new(new("stage3:new:" + Count), new("stage3:new-visual:" + Count));
        }
    }
}
