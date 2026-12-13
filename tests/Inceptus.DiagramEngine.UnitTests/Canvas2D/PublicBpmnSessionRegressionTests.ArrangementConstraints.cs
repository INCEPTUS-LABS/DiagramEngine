using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task A23AutoArrangeCanExpandOnlyPoolPaddingWithExactHistory()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange"))!.Commit.HasValue);
        var scope = fixture.Snapshot.VisualModel.RoutingScopes!.Value.Single();
        var region = scope.Geometry.Regions.Single(region => region.ContainerSemanticElementId?.Value == "sales");
        Assert.True((await fixture.ExecuteAsync(new Inceptus.DiagramEngine.Organizational.Commands.SetOrganizationalRegionExpandedHeightCommand(
            fixture.Guard.DocumentId, fixture.Guard.Revision, scope.ScopeId, region.Id, 144))).Commit.HasValue);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var plan = BpmnAutoArrangePlanner.Plan(before, [scope.ScopeId]);
        Assert.Empty(plan.ChangedVisualStateIds);
        Assert.False(plan.IsNoChange);
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange"))!.Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        Assert.True(after.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions.Single(item => item.Id == region.Id).ExpandedHeight > 144);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(40)]
    [InlineData(500)]
    public async Task A23AutoArrangeExpandsSmallLanesAndTranslatesFollowingBlocksWithoutReordering(double distance)
    {
        var initial = A23Snapshot(A23Edges("branches"));
        var pools = A22PoolSnapshot();
        var semantic = new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            initial.SemanticModel.Elements.Concat(pools.SemanticModel.Elements.Where(element =>
                OrganizationalSemantics.IsPool(element) || element.TypeId == BpmnSemanticTypes.Participant)),
            initial.SemanticModel.Relationships, modelProfiles: pools.SemanticModel.ModelProfiles,
            profileAssignments: initial.SemanticModel.Elements.Select(element => new ModelProfileElementAssignmentSnapshot(
                OrganizationalModelProfile.Id, element.Id, new(element.Id.Value is "merge" or "end" ? "warehouse" : "sales"))));
        var visual = new VisualModelSnapshot(initial.DocumentId, initial.Revision,
            initial.VisualModel.VisualStates.Select(state => initial.SemanticModel.TryGetElement(state.SemanticElementId, out _)
                ? new VisualStateSnapshot(state.Id, state.SemanticElementId, new(40, 30), state.Size, state.PlacementMode,
                    state.Route, state.Properties, state.ConnectorAnchors, state.SourceAnchorId, state.TargetAnchorId, state.BoundaryAttachment)
                : state), pools.VisualModel.ProfileElementPresentations);
        var grid = distance == 0 ? null : new GridSettings { PointDistance = distance };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(semantic, visual, initial.Metadata), grid);
        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.NotNull(result);
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var after = fixture.Snapshot;
        if (grid is not null) AssertGridStage2Centers(after, grid);
        var old = before.VisualModel.RoutingScopes!.Value.Single().Geometry;
        var current = after.VisualModel.RoutingScopes!.Value.Single().Geometry;
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(old.Regions.OrderBy(region => region.ContentBounds!.Value.Top).Select(region => region.Id),
            current.Regions.OrderBy(region => region.ContentBounds!.Value.Top).Select(region => region.Id));
        var ordered = current.Regions.Where(region => region.ContainerSemanticElementId is not null)
            .OrderBy(region => region.ContentBounds!.Value.Top).ToArray();
        Assert.Equal(ordered[0].ContentBounds!.Value.Bottom, ordered[1].ContentBounds!.Value.Top);
        Assert.Equal(ordered[1].ContentBounds!.Value.Bottom + 40, ordered[2].ContentBounds!.Value.Top);
        Assert.Equal(ordered[2].ContentBounds!.Value.Bottom + 40, ordered[3].ContentBounds!.Value.Top);
        Assert.True(current.SpatialWidths.Single().OuterWidth > old.SpatialWidths.Single().OuterWidth);
        Assert.True(ordered[0].ExpandedHeight > old.Regions.Single(region => region.Id == ordered[0].Id).ExpandedHeight);
        Assert.All(current.Nodes, node =>
        {
            var region = current.Regions.Single(region => region.Id == node.RegionId);
            Assert.True(node.LocalBounds.Bottom + 32 <= region.ExpandedHeight);
            Assert.True(node.LocalBounds.Right + 70 <= current.SpatialWidths.Single().OuterWidth);
        });
        Assert.All(current.Captions, caption =>
        {
            var node = current.Nodes.Single(node => node.VisualStateId == caption.OwnerVisualStateId);
            var region = current.Regions.Single(region => region.Id == node.RegionId);
            Assert.True(caption.ContentBounds.Bottom + 64 <= region.ExpandedHeight);
            Assert.True(caption.ContentBounds.Right + 102 <= current.SpatialWidths.Single().OuterWidth);
        });
        await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.Same(after, fixture.Snapshot);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
    }

    [Theory]
    [InlineData("BPMN.TimerBoundaryEvent", 0)]
    [InlineData("BPMN.MessageBoundaryEvent", 0)]
    [InlineData("BPMN.TimerBoundaryEvent", 25)]
    [InlineData("BPMN.MessageBoundaryEvent", 25)]
    public async Task A23AutoArrangeBoundaryKeepsAuthoredPlacementAndFollowsOwner(string type, double distance)
    {
        var grid = distance == 0 ? null : new GridSettings { PointDistance = distance };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot(type), grid);
        var before = fixture.Snapshot;
        var eventVisual = before.VisualModel.VisualStates.Single(state => state.BoundaryAttachment is not null);
        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.NotNull(result);
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var after = fixture.Snapshot;
        var current = after.VisualModel.VisualStates.Single(state => state.Id == eventVisual.Id);
        var ownerId = after.SemanticModel.Elements.Single(element => element.Id == eventVisual.SemanticElementId).AttachedToElementId;
        var owner = after.VisualModel.VisualStates.Single(state => state.SemanticElementId == ownerId);
        Assert.Equal(eventVisual.BoundaryAttachment, current.BoundaryAttachment);
        Assert.Equal(current.BoundaryAttachment!.ResolveBounds(new(owner.Position.X, owner.Position.Y, owner.Size.Width, owner.Size.Height), current.Size).TopLeft,
            current.Position);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.Same(after, fixture.Snapshot);
        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(after).AsMemory());
        Assert.True(opened.Succeeded);
        A23PresentationEqual(after, opened.Document!.CaptureSnapshot());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public async Task A23AutoArrangeSubProcessIsOneNodeAndHiddenScopeIsExactlyRetained(double distance)
    {
        var initial = A23Snapshot(A23Edges("linear"));
        var nested = new DocumentScopeId("a23:nested");
        var child = new SemanticElementSnapshot(new("child"), BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText("Hidden task"))]);
        var semantic = new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            initial.SemanticModel.Elements.Select(element => element.Id.Value == "a"
                ? new SemanticElementSnapshot(element.Id, BpmnSemanticTypes.SubProcess, element.Properties) : element).Append(child),
            initial.SemanticModel.Relationships, [new(nested, initial.SemanticModel.RootScopeId, new("a"))], [new(child.Id, nested)]);
        var visual = new VisualModelSnapshot(initial.DocumentId, initial.Revision, initial.VisualModel.VisualStates.Append(
            new(new("v-child"), child.Id, new(500, 200), new(120, 80), VisualPlacementMode.Pinned)));
        var grid = distance == 0 ? null : new GridSettings { PointDistance = distance };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(semantic, visual, initial.Metadata), grid);
        var before = fixture.Snapshot;
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange"))!.Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.Equal(before.VisualModel.RoutingScopes!.Value.Single(scope => scope.ScopeId == nested),
            after.VisualModel.RoutingScopes!.Value.Single(scope => scope.ScopeId == nested));
        Assert.Equal(before.VisualModel.VisualStates.Single(state => state.SemanticElementId == child.Id),
            after.VisualModel.VisualStates.Single(state => state.SemanticElementId == child.Id));
        Assert.Equal(before.VisualModel.VisualStates.Single(state => state.SemanticElementId.Value == "a").Size,
            after.VisualModel.VisualStates.Single(state => state.SemanticElementId.Value == "a").Size);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(40)]
    public async Task A23AutoArrangeOrdersOutgoingAndIncomingPointsByRemoteTracks(double distance)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("no-merge")),
            distance == 0 ? null : new GridSettings { PointDistance = distance });
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange"))!.Commit.HasValue);
        var document = fixture.Snapshot;
        foreach (var ownerId in new[] { "split", "d" })
        {
            var visual = fixture.Snapshot.VisualModel.VisualStates.Single(state => state.SemanticElementId.Value == ownerId);
            var flows = fixture.Snapshot.SemanticModel.Relationships.Where(flow => ownerId == "split" ? flow.SourceId == visual.SemanticElementId : flow.TargetId == visual.SemanticElementId);
            var pairs = flows.Select(flow =>
            {
                var connector = fixture.Snapshot.VisualModel.VisualStates.Single(state => state.SemanticElementId == flow.Id);
                var anchor = visual.ConnectorAnchors.Single(anchor => anchor.Id == (ownerId == "split" ? connector.SourceAnchorId : connector.TargetAnchorId));
                var remote = A23Bounds(document, (ownerId == "split" ? flow.TargetId : flow.SourceId).Value);
                return (anchor, remote);
            }).ToArray();
            foreach (var side in pairs.GroupBy(pair => pair.anchor.Side))
                Assert.Equal(side.OrderBy(pair => pair.anchor.NormalizedPosition).Select(pair => pair.anchor.Id),
                    side.OrderBy(pair => pair.anchor.Side is ConnectorAnchorSide.Top or ConnectorAnchorSide.Bottom ? pair.remote.X : pair.remote.Y)
                        .ThenBy(pair => pair.anchor.Id.Value, StringComparer.Ordinal).Select(pair => pair.anchor.Id));
        }
    }
}
