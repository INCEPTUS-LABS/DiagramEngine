using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Demo.Demo;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TouchPanRetiresPlacementPressAndRefreshedToolCannotConsumeIt(bool refreshTool)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(CreatePropertiesUxSnapshot("BPMN.Task"));
        await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        var native = fixture.Snapshot;
        var point = new PointD(750, 500);
        await Touch(DiagramPointerKind.Down, point, 1);
        if (refreshTool) await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        else
        {
            await Touch(DiagramPointerKind.TouchPanStart, point, 2);
            await Touch(DiagramPointerKind.TouchPanMove, point + new VectorD(-10, -20), 2);
            await Touch(DiagramPointerKind.TouchPanEnd, point + new VectorD(-10, -20), 2);
        }
        await Touch(DiagramPointerKind.Up, point, 1);
        Assert.Same(native, fixture.Snapshot);
        Assert.True(fixture.Session.CaptureState().Interaction.IsAvailable);
        await Touch(DiagramPointerKind.Down, point, 3);
        Assert.Same(native, fixture.Snapshot);
        await Touch(DiagramPointerKind.Up, point, 3);
        await fixture.IdleAsync();
        Assert.Equal(native.Revision.Increment(), fixture.Snapshot.Revision);
        Task Touch(DiagramPointerKind kind, PointD css, long capture) => fixture.SurfacePointerAsync(kind, css,
            button: kind is DiagramPointerKind.Down or DiagramPointerKind.Up ? 0 : -1,
            buttons: kind is DiagramPointerKind.Up or DiagramPointerKind.Cancel ? 0 : 1, pointer: 7, capture: capture, touch: true);
    }

    [Fact]
    public async Task ActiveDiagramGestureExcludesWheelAndRejectsMiddlePanPriorityChange()
    {
        await using var fixture = await ViewportFixtureAsync();
        var task = fixture.Scene.Items.Last(i => i.Layer == Canvas2DSceneLayer.Content && i.Origin.VisualStateId == BpmnDemoPipeline.TaskVisualId);
        var point = Center(task.Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, point, pointerId: 3);
        await fixture.PointerAsync(DiagramPointerKind.Move, point + new VectorD(30, 20), pointerId: 3);
        var active = fixture.State;
        Assert.NotNull(active.EditorState.ActiveGesture);
        var releaseCount = fixture.Surface.ReleaseCaptureCount;
        await fixture.WheelAsync(25, 40);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Down, new(100, 100), 1, 4, pointer: 8, capture: 8);
        Assert.Equal(active.EditorState.Viewport.Pan, fixture.State.EditorState.Viewport.Pan);
        Assert.NotNull(fixture.State.EditorState.ActiveGesture);
        Assert.Equal(releaseCount + 1, fixture.Surface.ReleaseCaptureCount);
        Assert.Equal(8, fixture.Surface.ReleasedCaptures[^1]);
        await fixture.Session.Editing.CancelAsync(fixture.Session.CaptureState().Interaction.Value.Value);
        await fixture.IdleAsync();
        Assert.Equal(1, fixture.Surface.ReleasedCaptures[^1]);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
    }

    [Fact]
    public async Task SuccessfulMoveKeepsControllerCursorAfterSessionCompletionCleanup()
    {
        await using var fixture = await ViewportFixtureAsync();
        var task = fixture.Scene.Items.Last(i => i.Layer == Canvas2DSceneLayer.Content && i.Origin.VisualStateId == BpmnDemoPipeline.TaskVisualId);
        var start = Center(task.Bounds);
        var end = start + new VectorD(18, 12);
        var native = fixture.Snapshot;
        await fixture.PointerAsync(DiagramPointerKind.Down, start);
        await fixture.PointerAsync(DiagramPointerKind.Move, end);
        Assert.Equal("grabbing", fixture.Surface.Cursor);
        await fixture.PointerAsync(DiagramPointerKind.Up, end);
        await fixture.IdleAsync();
        Assert.Equal(native.Revision.Increment(), fixture.Snapshot.Revision);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Equal("grab", fixture.Surface.Cursor);
    }

    [Theory]
    [InlineData(false, .75)]
    [InlineData(true, 1)]
    [InlineData(true, 1.5)]
    public async Task TouchPanCancelsEditingAndPreservesDocumentSelectionHistoryAndZoom(bool startMove, double zoom)
    {
        await using var fixture = await ViewportFixtureAsync();
        await fixture.SetViewportAsync(zoom, new(-100, -80));
        var task = fixture.Scene.Items.Last(i => i.Layer == Canvas2DSceneLayer.Content && i.Origin.VisualStateId == BpmnDemoPipeline.TaskVisualId);
        await fixture.ClickAsync(Center(task.Bounds));
        var point = fixture.Scene.ViewportTransform.TransformPoint(Center(task.Bounds));
        var native = fixture.Snapshot;
        var saved = fixture.Session.CaptureState().NativeSave;
        await Touch(DiagramPointerKind.Down, point, 1);
        if (startMove)
        {
            await Touch(DiagramPointerKind.Move, point + new VectorD(30, 20), 1);
            Assert.NotNull(fixture.State.EditorState.ActiveGesture);
        }
        var before = fixture.State;
        await Touch(DiagramPointerKind.TouchPanStart, point, 2);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Equal("grabbing", fixture.Surface.Cursor);
        var generation = fixture.State.Generation;
        await Touch(DiagramPointerKind.TouchPanMove, point, 2);
        Assert.Equal(generation, fixture.State.Generation);
        await fixture.WheelAsync(100, 100);
        Assert.Equal(before.EditorState.Viewport.Pan, fixture.State.EditorState.Viewport.Pan);
        await Touch(DiagramPointerKind.TouchPanMove, point + new VectorD(-20.25, -30.5), 2);
        await Touch(DiagramPointerKind.TouchPanCancel, point, 1);
        await Touch(DiagramPointerKind.TouchPanEnd, point + new VectorD(-25.5, -36.75), 2);
        await fixture.IdleAsync();
        var after = fixture.State;
        Assert.Equal(before.EditorState.Viewport.Pan + new VectorD(-25.5, -36.75), after.EditorState.Viewport.Pan);
        Assert.Equal(zoom, after.EditorState.Viewport.Zoom);
        Assert.Equal(before.EditorState.Selection.ToArray(), after.EditorState.Selection.ToArray());
        Assert.Same(native, fixture.Snapshot);
        Assert.Equal(before.DocumentRevision, after.DocumentRevision);
        Assert.Equal(before.HistoryStatus, after.HistoryStatus);
        Assert.Equal(before.PresentationContext, after.PresentationContext);
        Assert.Same(before.ProjectedGraph, after.ProjectedGraph);
        Assert.Same(before.LayoutResult, after.LayoutResult);
        Assert.Same(before.RoutingResult, after.RoutingResult);
        Assert.Equal(saved, fixture.Session.CaptureState().NativeSave);
        Assert.Equal("default", fixture.Surface.Cursor);
        var next = fixture.Scene.ViewportTransform.TransformPoint(Center(task.Bounds));
        await Touch(DiagramPointerKind.Down, next, 3);
        await Touch(DiagramPointerKind.Move, next + new VectorD(30, 20), 3);
        await Touch(DiagramPointerKind.Up, next + new VectorD(30, 20), 3);
        await fixture.IdleAsync();
        Assert.Equal(native.Revision.Increment(), fixture.Snapshot.Revision);
        await fixture.UndoAsync();
        Assert.Equal(native.VisualModel.VisualStates.Single(v => v.Id == BpmnDemoPipeline.TaskVisualId).Position,
            fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == BpmnDemoPipeline.TaskVisualId).Position);
        Task Touch(DiagramPointerKind kind, PointD css, long capture) => fixture.SurfacePointerAsync(kind, css,
            button: kind is DiagramPointerKind.Down or DiagramPointerKind.Up ? 0 : -1,
            buttons: kind is DiagramPointerKind.Up or DiagramPointerKind.Cancel ? 0 : 1, pointer: 7, capture: capture, touch: true);
    }
}
