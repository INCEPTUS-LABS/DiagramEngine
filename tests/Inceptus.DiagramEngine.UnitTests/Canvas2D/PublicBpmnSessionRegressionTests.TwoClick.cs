using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task A22TwoClickJointRoutingChoosesFacingFreePointsWithoutCreatingBetterPoints()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var sourceAnchor = new ConnectorAnchorId("a22:joint:source-right");
        var targetAnchor = new ConnectorAnchorId("a22:joint:target-left");
        Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            A22ViewTaskVisualId, sourceAnchor, ConnectorAnchorSide.Right, ConnectorAnchorRole.Source, 0))).Commit.HasValue);
        Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            A22ToolLocalVisual, targetAnchor, ConnectorAnchorSide.Left, ConnectorAnchorRole.Target, 0))).Commit.HasValue);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        var tool = A22FlowTool("Sequence Flow");
        await fixture.ActivateAsync(tool.ItemId);
        var source = A22ViewBody(fixture.State.CurrentScene!, A22ViewTaskId).Bounds;
        var target = A22ViewBody(fixture.State.CurrentScene!, A22ToolLocalTask).Bounds;
        await fixture.PointerAsync(DiagramPointerKind.Down, Center(source), pointerId: 420);
        await fixture.PointerAsync(DiagramPointerKind.Up, Center(source), pointerId: 420);
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(target), pointerId: 421, buttons: 0);
        await fixture.PointerAsync(DiagramPointerKind.Down, Center(target), pointerId: 421);
        await fixture.PointerAsync(DiagramPointerKind.Up, Center(target), pointerId: 421);
        var after = fixture.Snapshot;
        var flow = Assert.Single(after.SemanticModel.Relationships);
        var visual = Assert.Single(after.VisualModel.VisualStates, visual => visual.SemanticElementId == flow.Id);
        Assert.Equal(sourceAnchor, visual.SourceAnchorId);
        Assert.Equal(targetAnchor, visual.TargetAnchorId);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), after.VisualModel.VisualStates.Where(item => item.Id != visual.Id));
        var path = Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords()).Path;
        Assert.Equal<PointD>([new(source.Right, Center(source).Y), new(target.Left, Center(target).Y)], path);
        Assert.Equal(history + 1, fixture.State.HistoryStatus.EntryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22TwoClickCenterPreviewSurvivesPanZoomAndInvalidTargetThenCommitsValidTarget(bool message)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var tool = A22FlowTool(message ? "Message Flow" : "Sequence Flow");
        await fixture.ActivateAsync(tool.ItemId);
        var before = fixture.Snapshot;
        var source = Center(A22ViewBody(fixture.State.CurrentScene!, A22ViewTaskId).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, source, pointerId: 401);
        await fixture.PointerAsync(DiagramPointerKind.Up, source, pointerId: 401);
        var pending = Assert.IsType<ElementConnectionPreview>(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        var preview = Assert.Single(fixture.State.CurrentScene!.Items, item => item.Origin.StableSourceKey == ElementConnectionPreview.FeedbackId);
        Assert.Equal(source, preview.Geometry.Points[0]);
        Assert.Equal(Canvas2DHitTestMode.None, preview.HitTestPolicy.Mode);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.ZoomBy(1.25), fixture.View)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.Pan(new(40, -20)), fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Equal(pending.Source, ConnectionToolState.GetPendingSource(fixture.State.EditorState)!.Source);
        var empty = new PointD(1100d, 850d);
        await fixture.PointerAsync(DiagramPointerKind.Move, empty, pointerId: 402, buttons: 0);
        await fixture.PointerAsync(DiagramPointerKind.Down, empty, pointerId: 402);
        await fixture.PointerAsync(DiagramPointerKind.Up, empty, pointerId: 402);
        Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        Assert.Same(before, fixture.Snapshot);
        if (message)
        {
            var invalid = Center(A22ViewBody(fixture.State.CurrentScene!, A22ToolLocalTask).Bounds);
            await fixture.PointerAsync(DiagramPointerKind.Down, invalid, pointerId: 403);
            await fixture.PointerAsync(DiagramPointerKind.Up, invalid, pointerId: 403);
            Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
            Assert.Same(before, fixture.Snapshot);
        }
        var target = Center(A22ViewBody(fixture.State.CurrentScene!, message ? A22ToolPeerTask : A22ToolLocalTask).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Move, target, pointerId: 404, buttons: 0);
        preview = Assert.Single(fixture.State.CurrentScene!.Items, item => item.Origin.StableSourceKey == ElementConnectionPreview.FeedbackId);
        Assert.Equal(source, preview.Geometry.Points[0]);
        Assert.Equal(target.X, preview.Geometry.Points[1].X, 8);
        Assert.Equal(target.Y, preview.Geometry.Points[1].Y, 8);
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
        await fixture.PointerAsync(DiagramPointerKind.Down, target, pointerId: 404);
        await fixture.PointerAsync(DiagramPointerKind.Up, target, pointerId: 404);
        Assert.Equal(message ? BpmnSemanticTypes.MessageFlow : BpmnSemanticTypes.SequenceFlow,
            Assert.Single(fixture.Snapshot.SemanticModel.Relationships).TypeId);
        Assert.Null(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        Assert.Equal(1, fixture.State.HistoryStatus.EntryCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22TwoClickSwitchOrCancelClearsSourcePreviewWithoutDocumentMutation(bool switchTool)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var tool = A22FlowTool("Sequence Flow");
        await fixture.ActivateAsync(tool.ItemId);
        var before = fixture.Snapshot;
        var point = Center(A22ViewBody(fixture.State.CurrentScene!, A22ViewTaskId).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, point, pointerId: 410);
        await fixture.PointerAsync(DiagramPointerKind.Up, point, pointerId: 410);
        Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        if (switchTool)
        {
            var message = A22FlowTool("Message Flow");
            await fixture.ActivateAsync(message.ItemId);
            Assert.Equal(message.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
        }
        else await fixture.CancelToolAsync();
        Assert.Null(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        Assert.DoesNotContain(fixture.State.CurrentScene!.Items, item => item.Origin.StableSourceKey == ElementConnectionPreview.FeedbackId);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
    }
}
