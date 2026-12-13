using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Demo.Demo;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task GatewayLabelBoundarySurvivesResizeZoneFrameBeforeCursorPublication()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var label = fixture.Scene.Items.Single(item => item.Layer == Canvas2DSceneLayer.Label &&
            item.Origin.VisualStateId == BpmnDemoPipeline.ExclusiveGatewayVisualId &&
            item.Metadata.ContainsKey(Canvas2DNodeLabelGestureMetadata.InteractionCapable));
        await fixture.ClickAsync(Center(label.Bounds));
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(label.Bounds), buttons: 0);
        var boundaryKey = $"hover:{label.Id.Value}";
        Assert.Contains(fixture.Scene.Items, item => item.IsVisible && item.Origin.StableSourceKey == boundaryKey);
        Assert.Equal("grab", fixture.Surface.Cursor);
        var zone = fixture.Scene.Items.Single(item => item.Origin.VisualStateId == label.Origin.VisualStateId &&
            item.Origin.StableSourceKey == $"node-label-resize-zone:east:{label.Id.Value}");
        fixture.Surface.Execution.RenderEnteredSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Surface.Execution.RenderReleaseSignal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var movement = fixture.PointerAsync(DiagramPointerKind.Move, Center(zone.Bounds), buttons: 0);
        try
        {
            await fixture.Surface.Execution.RenderEnteredSignal.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Contains(fixture.Scene.Items, item => item.IsVisible && item.Origin.StableSourceKey == boundaryKey);
        }
        finally
        {
            fixture.Surface.Execution.RenderReleaseSignal.TrySetResult();
            await movement.WaitAsync(TimeSpan.FromSeconds(10));
        }
        Assert.Equal("ew-resize", fixture.Surface.Cursor);
        Assert.Contains(fixture.Scene.Items, item => item.IsVisible && item.Origin.StableSourceKey == boundaryKey);
    }

    [Theory]
    [InlineData("hover")]
    [InlineData("down")]
    [InlineData("move")]
    [InlineData("render")]
    public async Task EdgeResizeRenderFailureRetiresFeedbackCaptureAndCursorWithoutCommit(string phase)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var before = fixture.State;
        var native = fixture.Snapshot;
        var target = fixture.Scene.SpatialPresentationPlan!.ResizeTargets.First(t => t.Edge == Canvas2DSpatialResizeEdge.Bottom);
        var point = new PointD(target.PaintedBounds.Left + 12, target.PaintedBounds.Bottom);
        var releases = fixture.Surface.ReleaseCaptureCount;
        if (phase is "move" or "render")
        {
            await fixture.PointerAsync(DiagramPointerKind.Down, point);
            Assert.NotNull(fixture.State.EditorState.ActiveGesture);
            Assert.Equal("ns-resize", fixture.Surface.Cursor);
        }
        fixture.Surface.Execution.RenderResult = Canvas2DRendererTestExecution.Failure("TEST_RESIZE_RENDER_FAILED");
        if (phase == "render") Assert.False((await DiagramSessionFactory.Resolve(fixture.Session).RenderCurrentAsync()).Succeeded);
        else if (phase == "down") await fixture.PointerAsync(DiagramPointerKind.Down, point);
        else await fixture.PointerAsync(DiagramPointerKind.Move, phase == "hover" ? point : point + new VectorD(0, 25), buttons: phase == "hover" ? 0 : 1);
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.WaitForIdleAsync(new(fixture.Guard.AttachmentId,
            Timeout: TimeSpan.FromSeconds(10), Stages: IdleStages.Session))).Status);
        Assert.Equal("default", fixture.Surface.Cursor);
        if (phase != "hover") Assert.True(fixture.Surface.ReleaseCaptureCount > releases);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.DoesNotContain(fixture.State.EditorState.TemporaryFeedback, feedback => feedback.SpatialResize is not null);
        Assert.Equal(before.DocumentRevision, fixture.State.DocumentRevision);
        Assert.Equal(before.HistoryStatus, fixture.State.HistoryStatus);
        Assert.Same(native, fixture.Snapshot);
        await fixture.PointerAsync(DiagramPointerKind.Up, point + new VectorD(0, 40));
        Assert.Same(native, fixture.Snapshot);
    }

    [Fact]
    public async Task HundredGatewayLabelResizeMovesRemainTransientUntilPointerCommit()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        await fixture.SelectAsync(BpmnDemoPipeline.ExclusiveGatewayVisualId);
        var zone = fixture.Scene.Items.Single(item => item.Origin.VisualStateId == BpmnDemoPipeline.ExclusiveGatewayVisualId &&
            item.Origin.StableSourceKey?.StartsWith("node-label-resize-zone:east:", StringComparison.Ordinal) == true);
        var start = Center(zone.Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Move, start, buttons: 0);
        await fixture.PointerAsync(DiagramPointerKind.Down, start);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        for (var index = 1; index <= 100; index++)
            await fixture.PointerAsync(DiagramPointerKind.Move, start + new VectorD(index, 0));
        await fixture.IdleAsync();
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
        Assert.NotNull(fixture.State.EditorState.ActiveGesture);
        await fixture.PointerAsync(DiagramPointerKind.Cancel, start);
        Assert.Same(before, fixture.Snapshot);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
    }
}
