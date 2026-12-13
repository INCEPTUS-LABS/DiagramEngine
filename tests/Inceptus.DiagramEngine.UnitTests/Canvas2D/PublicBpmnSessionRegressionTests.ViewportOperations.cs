using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(1, 1, 0, 0)]
    [InlineData(1.25, 1, 0, 0)]
    [InlineData(2, 1, 0, 0)]
    [InlineData(1.25, 1.25, -40, -25)]
    [InlineData(1.25, .8, -35, -20)]
    [InlineData(1.25, 1.37, -12.5, -7.25)]
    public async Task PublicZoomPreservesCssCentreAndNativePipelineAtEveryDpr(double dpr, double zoom, double panX, double panY)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        fixture.Surface.Measurement = fixture.Surface.Measurement with { Size = new(735, 485), DevicePixelRatio = dpr };
        Assert.Equal(OperationStatus.Succeeded, (await DiagramSessionFactory.Resolve(fixture.Session).UpdateHostingSurfaceAsync(fixture.Surface)).Status);
        await fixture.SetViewportAsync(zoom, new(panX, panY));
        await fixture.SelectAsync(new Inceptus.DiagramEngine.Contracts.Primitives.VisualStateId("v-source"));
        var before = fixture.State;
        var native = fixture.Snapshot;
        var centre = new PointD(735 / 2d, 485 / 2d);
        var anchor = Canvas2DRenderer.ConvertCssToDocument(fixture.Scene, centre);
        var frame = fixture.Session.CaptureState().SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value.Number;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.ZoomBy(1.18), fixture.View)).Status);
        await fixture.IdleAsync();
        var after = fixture.State;
        Assert.Equal(zoom * 1.18, after.EditorState.Viewport.Zoom, 10);
        var mapped = fixture.Scene.ViewportTransform.TransformPoint(anchor);
        Assert.Equal(centre.X, mapped.X, 10);
        Assert.Equal(centre.Y, mapped.Y, 10);
        Assert.Same(native, fixture.Snapshot);
        Assert.Equal(before.HistoryStatus, after.HistoryStatus);
        Assert.Equal(before.EditorState.Selection.AsEnumerable(), after.EditorState.Selection);
        Assert.Equal(before.EditorState.HoveredObjectId, after.EditorState.HoveredObjectId);
        Assert.Same(before.ProjectedGraph, after.ProjectedGraph);
        Assert.Same(before.LayoutResult, after.LayoutResult);
        Assert.Same(before.RoutingResult, after.RoutingResult);
        Assert.Equal(frame + 1, fixture.Session.CaptureState().SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value.Number);
    }

    [Fact]
    public async Task PublicActualSizeUsesLatestSurfaceAndLimitsAreExactNoOps()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        fixture.Surface.Measurement = fixture.Surface.Measurement with { Size = new(860, 520), DevicePixelRatio = 2 };
        Assert.Equal(OperationStatus.Succeeded, (await DiagramSessionFactory.Resolve(fixture.Session).UpdateHostingSurfaceAsync(fixture.Surface)).Status);
        await fixture.SetViewportAsync(1.2, new(-100, -100));
        var anchor = Canvas2DRenderer.ConvertCssToDocument(fixture.Scene, new(430, 260));
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.ActualSize(), fixture.View)).Status);
        await fixture.IdleAsync();
        Assert.Equal(1, fixture.State.EditorState.Viewport.Zoom);
        var actual = fixture.Scene.ViewportTransform.TransformPoint(anchor);
        Assert.Equal(430, actual.X, 10);
        Assert.Equal(260, actual.Y, 10);
        await NoOpAsync(new ViewportIntent.ActualSize());
        await fixture.SetViewportAsync(.25, new(-100, -100));
        await NoOpAsync(new ViewportIntent.ZoomBy(.5));
        await fixture.SetViewportAsync(4, new(-100, -100));
        await NoOpAsync(new ViewportIntent.ZoomBy(2));

        async Task NoOpAsync(ViewportIntent intent)
        {
            var before = fixture.State;
            var native = fixture.Snapshot;
            var calls = fixture.Surface.Execution.Calls.Count;
            var version = fixture.Session.CaptureState().StateVersion;
            Assert.Equal(OperationStatus.NoChange, (await fixture.Session.Viewport.ApplyAsync(intent, fixture.View)).Status);
            Assert.Same(before.CurrentScene, fixture.Scene);
            Assert.Same(before.EditorState, fixture.State.EditorState);
            Assert.Same(native, fixture.Snapshot);
            Assert.Equal(before.HistoryStatus, fixture.State.HistoryStatus);
            Assert.Equal(calls, fixture.Surface.Execution.Calls.Count);
            Assert.Equal(version, fixture.Session.CaptureState().StateVersion);
        }
    }

    [Theory]
    [InlineData(2.4, 0, 0)]
    [InlineData(0, 7.8, 0)]
    [InlineData(2.4, 7.8, 0)]
    [InlineData(1.5, -2.25, 1)]
    [InlineData(.25, .5, 2)]
    public async Task PublicWheelNormalizesCssDeltasWithoutDocumentOrPipelineWork(double x, double y, int mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        fixture.Surface.Measurement = fixture.Surface.Measurement with { Size = new(720, 480), DevicePixelRatio = 1.25 };
        Assert.Equal(OperationStatus.Succeeded, (await DiagramSessionFactory.Resolve(fixture.Session).UpdateHostingSurfaceAsync(fixture.Surface)).Status);
        var before = fixture.State;
        var native = fixture.Snapshot;
        var factorX = mode == 2 ? 720 : mode == 1 ? 16 : 1;
        var factorY = mode == 2 ? 480 : mode == 1 ? 16 : 1;
        await DiagramSessionFactory.Resolve(fixture.Session).DeliverHostingWheelAsync(fixture.Surface,
            fixture.Session.CaptureState().SurfaceInfo.Value.Value.Lease.Generation, x, y, mode, false, CancellationToken.None);
        await fixture.IdleAsync();
        var after = fixture.State;
        Assert.Equal(before.EditorState.Viewport.Zoom, after.EditorState.Viewport.Zoom);
        Assert.Equal(new VectorD(Math.Min(0, before.EditorState.Viewport.Pan.X - x * factorX),
            Math.Min(0, before.EditorState.Viewport.Pan.Y - y * factorY)), after.EditorState.Viewport.Pan);
        Assert.Same(native, fixture.Snapshot);
        Assert.Equal(before.HistoryStatus, after.HistoryStatus);
        Assert.Equal(before.EditorState.Selection.AsEnumerable(), after.EditorState.Selection);
        Assert.Same(before.ProjectedGraph, after.ProjectedGraph);
        Assert.Same(before.LayoutResult, after.LayoutResult);
        Assert.Same(before.RoutingResult, after.RoutingResult);
        var state = fixture.Session.CaptureState().StateVersion;
        await DiagramSessionFactory.Resolve(fixture.Session).DeliverHostingWheelAsync(fixture.Surface,
            fixture.Session.CaptureState().SurfaceInfo.Value.Value.Lease.Generation, 12, 34, 0, true, CancellationToken.None);
        Assert.Same(after.EditorState, fixture.State.EditorState);
        Assert.Same(after.CurrentScene, fixture.Scene);
        Assert.Equal(state, fixture.Session.CaptureState().StateVersion);
    }
}
