using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoundaryPointerUpKeepsFinalLegalDeltaAndEndsManagedPan(bool top)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        await fixture.SetViewportAsync(1, top ? new(-100, 0) : new(0, -100));
        var before = fixture.State;
        var full = fixture.Surface.Execution.Calls.Count(c => c == "render");
        var scalar = fixture.Surface.Execution.Calls.Count(c => c == "renderViewport");
        var content = fixture.Surface.Execution.LastFrame!.Items;
        var releases = fixture.Surface.ReleaseCaptureCount;
        await fixture.SurfacePointerAsync(DiagramPointerKind.Down, new(200, 200), 1, 4);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Move, top ? new(190, 220) : new(220, 190), 1, 4);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Up, top ? new(185.75, 225) : new(225, 185.75), 1, 0);
        await fixture.IdleAsync();
        var after = fixture.State;
        Assert.Equal(top ? new VectorD(-114.25, 0) : new VectorD(0, -114.25), after.EditorState.Viewport.Pan);
        Assert.Equal(releases, fixture.Surface.ReleaseCaptureCount);
        Assert.Equal("default", fixture.Surface.Cursor);
        Assert.Equal(before.Generation.Value + 2, after.Generation.Value);
        Assert.Equal(scalar + 2, fixture.Surface.Execution.Calls.Count(c => c == "renderViewport"));
        Assert.Equal(full, fixture.Surface.Execution.Calls.Count(c => c == "render"));
        Assert.Same(content, fixture.Surface.Execution.LastFrame.Items);
        Assert.Equal(before.CurrentScene!.Items, after.CurrentScene!.Items);
        Assert.Equal(before.DocumentRevision, after.DocumentRevision);
        Assert.Equal(before.HistoryStatus, after.HistoryStatus);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Move, new(300, 300), 1, 4);
        Assert.Equal(after.EditorState.Viewport, fixture.State.EditorState.Viewport);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BoundaryWheelRetainsPerpendicularMovementAndFinalOnlyPresentation(bool top)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        await fixture.SetViewportAsync(1, top ? new(-100, 0) : new(0, -100));
        var before = fixture.State;
        var full = fixture.Surface.Execution.Calls.Count(c => c == "render");
        var scalar = fixture.Surface.Execution.Calls.Count(c => c == "renderViewport");
        await fixture.WheelAsync(top ? 12 : -30, top ? -30 : 12);
        await fixture.IdleAsync();
        Assert.Equal(top ? new VectorD(-112, 0) : new VectorD(0, -112), fixture.State.EditorState.Viewport.Pan);
        Assert.Equal(full, fixture.Surface.Execution.Calls.Count(c => c == "render"));
        Assert.Equal(scalar + 1, fixture.Surface.Execution.Calls.Count(c => c == "renderViewport"));
        Assert.Equal(before.CurrentScene!.Items, fixture.Scene.Items);
        Assert.Equal(before.HistoryStatus, fixture.State.HistoryStatus);
    }

    [Fact]
    public async Task BlockedPointerAndWheelDoNotPublishOrRenderAndPointerUpEndsManagedPan()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        await fixture.SetViewportAsync(1.1, default);
        var before = fixture.State;
        var version = fixture.Session.CaptureState().StateVersion;
        var full = fixture.Surface.Execution.Calls.Count(c => c == "render");
        var scalar = fixture.Surface.Execution.Calls.Count(c => c == "renderViewport");
        var releases = fixture.Surface.ReleaseCaptureCount;
        await fixture.SurfacePointerAsync(DiagramPointerKind.Down, new(100, 100), 1, 4);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Move, new(120, 130), 1, 4);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Up, new(125.5, 135.75), 1, 0);
        for (var i = 0; i < 20; i++) await fixture.WheelAsync(-10, -10);
        await fixture.IdleAsync();
        Assert.Equal(releases, fixture.Surface.ReleaseCaptureCount);
        Assert.Equal("default", fixture.Surface.Cursor);
        Assert.Same(before.EditorState, fixture.State.EditorState);
        Assert.Same(before.CurrentScene, fixture.Scene);
        Assert.Equal(before.Generation, fixture.State.Generation);
        Assert.Equal(version, fixture.Session.CaptureState().StateVersion);
        Assert.Equal(full, fixture.Surface.Execution.Calls.Count(c => c == "render"));
        Assert.Equal(scalar, fixture.Surface.Execution.Calls.Count(c => c == "renderViewport"));
    }

    [Theory]
    [InlineData(-100, -100, -45, -60)]
    [InlineData(-10, -100, 0, -60)]
    [InlineData(-100, -10, -45, 0)]
    [InlineData(-10, -10, 0, 0)]
    public async Task BoundaryZoomOutPreservesRequestedZoomAndAddsOnlyNecessaryAxisCorrection(double x, double y, double expectedX, double expectedY)
    {
        await using var fixture = await ViewportFixtureAsync();
        await fixture.SetViewportAsync(1, new(x, y));
        var before = fixture.State;
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(.9), fixture.View)).Status);
        await fixture.IdleAsync();
        var after = fixture.State;
        Assert.Equal(.9, after.EditorState.Viewport.Zoom);
        Assert.Equal(expectedX, after.EditorState.Viewport.Pan.X, 10);
        Assert.Equal(expectedY, after.EditorState.Viewport.Pan.Y, 10);
        Assert.True(after.EditorState.Viewport.VisibleDocumentRegion!.Value.Left >= 0);
        Assert.True(after.EditorState.Viewport.VisibleDocumentRegion.Value.Top >= 0);
        Assert.Equal(before.DocumentRevision, after.DocumentRevision);
        Assert.Equal(before.HistoryStatus, after.HistoryStatus);
    }

    [Fact]
    public async Task OriginZoomCyclesAndResizeHaveNoAccumulatingPanDrift()
    {
        await using var fixture = await ViewportFixtureAsync();
        var before = fixture.State;
        for (var i = 0; i < 20; i++)
        {
            Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(1.1), fixture.View)).Status);
            var enlarged = fixture.State.EditorState.Viewport;
            Assert.Equal(1.1, enlarged.Zoom);
            Assert.Equal(-45, enlarged.Pan.X, 10);
            Assert.Equal(-30, enlarged.Pan.Y, 10);
            Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(1), fixture.View)).Status);
            var restored = fixture.State.EditorState.Viewport;
            Assert.Equal(1, restored.Zoom);
            Assert.Equal(0, restored.Pan.X, 10);
            Assert.Equal(0, restored.Pan.Y, 10);
            Assert.True(restored.VisibleDocumentRegion!.Value.Left >= 0);
            Assert.True(restored.VisibleDocumentRegion.Value.Top >= 0);
        }
        var pan = fixture.State.EditorState.Viewport.Pan;
        foreach (var (size, dpr) in new[] { (new SizeD(700, 450), 1d), (new SizeD(700, 450), 2d), (new SizeD(1000, 800), 1.25) })
        {
            fixture.Surface.Measurement = fixture.Surface.Measurement with { Size = size, DevicePixelRatio = dpr };
            Assert.Equal(OperationStatus.Succeeded, (await DiagramSessionFactory.Resolve(fixture.Session).UpdateHostingSurfaceAsync(fixture.Surface)).Status);
            await fixture.IdleAsync();
            var viewport = fixture.State.EditorState.Viewport;
            Assert.Equal(pan, viewport.Pan);
            Assert.Equal(size.Width, viewport.VisibleDocumentRegion!.Value.Width, 10);
            Assert.Equal(size.Height, viewport.VisibleDocumentRegion.Value.Height, 10);
        }
        Assert.Equal(before.DocumentRevision, fixture.State.DocumentRevision);
        Assert.Equal(before.HistoryStatus, fixture.State.HistoryStatus);
    }
    private static async Task<PublicBpmnSessionFixture> ViewportFixtureAsync()
    {
        var fixture = await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        fixture.Surface.Measurement = fixture.Surface.Measurement with { Size = new(900, 600) };
        Assert.Equal(OperationStatus.Succeeded, (await DiagramSessionFactory.Resolve(fixture.Session).UpdateHostingSurfaceAsync(fixture.Surface)).Status);
        await fixture.IdleAsync();
        return fixture;
    }
}
