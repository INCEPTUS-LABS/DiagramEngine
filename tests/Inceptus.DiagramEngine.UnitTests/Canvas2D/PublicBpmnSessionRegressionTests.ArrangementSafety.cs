using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Bpmn.Commands;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task A23AutoArrangeUnassignedNodeRemainsInItsRegion()
    {
        var initial = A22PoolSnapshot();
        var element = new SemanticElementSnapshot(new("unassigned"), BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText("Unassigned task"))]);
        var semantic = new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            initial.SemanticModel.Elements.Append(element), modelProfiles: initial.SemanticModel.ModelProfiles,
            profileAssignments: initial.SemanticModel.ProfileAssignments);
        var visual = new VisualModelSnapshot(initial.DocumentId, initial.Revision,
            initial.VisualModel.VisualStates.Append(new(new("unassigned-visual"), element.Id, new(600, 400), new(140, 80), VisualPlacementMode.Pinned)),
            initial.VisualModel.ProfileElementPresentations);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(semantic, visual, initial.Metadata));
        var before = fixture.Snapshot;
        var old = before.VisualModel.RoutingScopes!.Value.Single().Geometry.Nodes.Single(node => node.VisualStateId.Value == "unassigned-visual");
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange"))!.Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.Equal(old.RegionId, after.VisualModel.RoutingScopes!.Value.Single().Geometry.Nodes.Single(node => node.VisualStateId == old.VisualStateId).RegionId);
        Assert.DoesNotContain(after.SemanticModel.ProfileAssignments, assignment => assignment.SemanticElementId == element.Id);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A23AutoArrangeInvalidPlanningInputsDoNotChangeAuthority(bool anchors)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var broken = new VisualModelSnapshot(before.DocumentId, before.Revision,
            before.VisualModel.VisualStates.Select(visual => anchors ? new VisualStateSnapshot(visual.Id, visual.SemanticElementId,
                visual.Position, visual.Size, visual.PlacementMode, visual.Route, visual.Properties, [],
                visual.SourceAnchorId, visual.TargetAnchorId, visual.BoundaryAttachment) : visual),
            before.VisualModel.ProfileElementPresentations, anchors ? before.VisualModel.RoutingScopes : null);
        Assert.Throws<InvalidOperationException>(() => BpmnAutoArrangePlanner.Plan(
            new(before.SemanticModel, broken, before.Metadata), [before.SemanticModel.RootScopeId]));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }

    [Fact]
    public async Task A23AutoArrangeRejectsInvalidMembershipPlanAtTheSameRevision()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var semantic = before.SemanticModel;
        var invalid = new SemanticModelSnapshot(before.DocumentId, before.Revision, semantic.Elements,
            semantic.Relationships, semantic.NestedScopes, semantic.ScopeMemberships, semantic.ModelProfiles,
            semantic.ProfileAssignments.Select(assignment => new ModelProfileElementAssignmentSnapshot(
                assignment.ProfileId, assignment.SemanticElementId, new("missing-pool"))));
        var plan = BpmnAutoArrangePlanner.Plan(new(invalid, before.VisualModel, before.Metadata), [semantic.RootScopeId]);
        var result = await fixture.ExecuteAsync(new BpmnAutoArrangeCommand(plan));
        Assert.False(result.Commit.HasValue);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == "BPMN_AUTO_ARRANGE_STALE");
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }
}
