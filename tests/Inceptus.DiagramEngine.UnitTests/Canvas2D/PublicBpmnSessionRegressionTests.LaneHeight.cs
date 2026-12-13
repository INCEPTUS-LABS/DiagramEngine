using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("x1", 1d, 160d)]
    [InlineData("x1", 0.4d, 160d)]
    [InlineData("x2", 1d, 160d)]
    [InlineData("x2", 0.4d, -40d)]
    [InlineData("x3", 1d, 160d)]
    [InlineData("x3", 0.4d, -40d)]
    public async Task LaneHeightGesturePreservesParticipantOrderAndReplaysExactGeometry(string lane, double zoom, double delta)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await OrderingFixtureAsync(historicalGap: 120));
        var before = fixture.Snapshot;
        var region = OrderingRegions(before).Single(region => region.ContainerSemanticElementId!.Value == lane);
        await fixture.SetViewportAsync(zoom, new VectorD(0, 150 - region.ContentBounds!.Value.Bottom * zoom));
        await fixture.IdleAsync();
        var state = fixture.State;
        var target = state.CurrentScene!.SpatialPresentationPlan!.ResizeTargets.Single(target =>
            target.Edge == Canvas2DSpatialResizeEdge.Bottom && target.AuthorityRegionId == region.Id);
        var start = new PointD(target.PaintedBounds.Left + target.PaintedBounds.Width / 2, target.PaintedBounds.Bottom);
        var end = start + new VectorD(0, delta);
        await fixture.PointerAsync(DiagramPointerKind.Down, start);
        Assert.Equal(Canvas2DSpatialResizeFeedback.FeedbackKind, fixture.State.EditorState.ActiveGesture!.Kind);
        await fixture.PointerAsync(DiagramPointerKind.Move, end);
        var feedback = Assert.Single(fixture.State.EditorState.TemporaryFeedback, item => item.SpatialResize is not null).SpatialResize!;
        Assert.True(feedback.IsAllowed);
        Assert.Equal(region.ExpandedHeight + delta, feedback.RequestedExtent, precision: 8);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(state.HistoryStatus, fixture.State.HistoryStatus);
        await fixture.PointerAsync(DiagramPointerKind.Up, end);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(state.HistoryStatus.EntryCount + 1, fixture.State.HistoryStatus.EntryCount);
        AssertLaneHeightGeometry(before, after, region, delta);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        for (var repeat = 0; repeat < 2; repeat++)
        {
            await fixture.UndoAsync();
            AssertOrderingVisuals(before, fixture.Snapshot);
            await fixture.RedoAsync();
            AssertOrderingVisuals(after, fixture.Snapshot);
        }
        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(after).AsMemory());
        Assert.True(opened.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(opened.Document!.CaptureSnapshot());
        Assert.Equal(after, reopened.Snapshot);
    }

    [Theory]
    [InlineData("a", 160d)]
    [InlineData("a", -40d)]
    [InlineData("b", 160d)]
    [InlineData("b", -40d)]
    [InlineData("y2", 160d)]
    [InlineData("y2", -40d)]
    public async Task LaneHeightCommandPreservesFollowingGroupsAndAuthoredGaps(string pool, double delta)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await OrderingFixtureAsync(historicalGap: 120));
        var before = fixture.Snapshot;
        var region = OrderingRegions(before).Single(region => region.ContainerSemanticElementId!.Value == pool);
        var result = await fixture.ExecuteAsync(new SetOrganizationalRegionExpandedHeightCommand(before.DocumentId, before.Revision,
            fixture.State.ActiveScopeId, region.Id, region.ExpandedHeight + delta));
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        AssertLaneHeightGeometry(before, after, region, delta);
        await fixture.UndoAsync();
        AssertOrderingVisuals(before, fixture.Snapshot);
        await fixture.RedoAsync();
        AssertOrderingVisuals(after, fixture.Snapshot);
    }

    private static void AssertLaneHeightGeometry(DocumentSnapshot before, DocumentSnapshot after,
        SpatialRegionGeometrySnapshot resized, double delta)
    {
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates);
        Assert.Equal(before.VisualModel.ProfileElementPresentations.AsEnumerable(), after.VisualModel.ProfileElementPresentations);
        Assert.Equal(OrderingRegions(before).Select(region => region.Id), OrderingRegions(after).Select(region => region.Id));
        var oldRegions = before.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions.ToDictionary(region => region.Id);
        foreach (var region in after.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions)
        {
            var old = oldRegions[region.Id];
            var offset = old.ContentBounds!.Value.Top > resized.ContentBounds!.Value.Top ? delta : 0;
            Assert.Equal(old.ExpandedHeight + (old.Id == resized.Id ? delta : 0), region.ExpandedHeight, precision: 8);
            Assert.Equal(old.ContentBounds.Value.Top + offset, region.ContentBounds!.Value.Top, precision: 8);
            Assert.Equal(old.LocalToScopeTransform!.Value.OffsetY + offset, region.LocalToScopeTransform!.Value.OffsetY, precision: 8);
            Assert.Equal(old.LocalToScopeTransform.Value.OffsetX, region.LocalToScopeTransform.Value.OffsetX);
            Assert.Equal(old.ContentBounds.Value.Width, region.ContentBounds.Value.Width);
        }
    }

    [Theory]
    [InlineData(1d)]
    [InlineData(double.MaxValue)]
    [InlineData(270d)]
    public async Task LaneHeightRejectedOrUnchangedCommandDoesNotShiftAnyGroup(double height)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await OrderingFixtureAsync());
        var before = fixture.Snapshot;
        var state = fixture.State;
        var region = OrderingRegions(before).Single(region => region.ContainerSemanticElementId!.Value == "x1");
        var result = await fixture.ExecuteAsync(new SetOrganizationalRegionExpandedHeightCommand(before.DocumentId, before.Revision,
            state.ActiveScopeId, region.Id, height));
        Assert.False(result.Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Equal(before, fixture.Snapshot);
        Assert.Equal(state.HistoryStatus, fixture.State.HistoryStatus);
    }
}
