using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionStage4Tests
{
    private static async Task<IDiagramSession> Create(NativeAccessMode mode = NativeAccessMode.Editable) =>
        (await new DiagramSessionFactory().CreateAsync(new(mode, BpmnPlugin.CreateContributions(new()), new()))).Value.Value;
    private static async Task InstallEmpty(IDiagramSession session)
    {
        var state = session.CaptureState();
        DocumentInstallationExpectation expected = state.Guards.Session.Value.HasValue ? new DocumentInstallationExpectation.Empty(state.Guards.Session.Value.Value)
            : new DocumentInstallationExpectation.Active(state.Guards.Document.Value.Value);
        var created = await session.Documents.CreateAsync(new("bpmn:empty", ActionArguments.Empty, new()), expected);
        Assert.True(created.Status == OperationStatus.Succeeded, string.Join(";", created.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        await Idle(session);
    }
    private static async Task Idle(IDiagramSession session)
    {
        var state = session.CaptureState();
        var idle = await session.WaitForIdleAsync(new(state.Guards.Document.Value.Value.AttachmentId, Timeout: TimeSpan.FromSeconds(10), Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame));
        Assert.True(idle.Status == OperationStatus.Succeeded, idle.Status + ":" + string.Join(";", idle.Diagnostics.Select(d => d.Code)));
    }
    [Fact]
    public async Task Stage4EmptyBindingCreatesPreparedNativeDocumentAndCurrentGeometry()
    {
        await using var session = await Create();
        var engine = DiagramSessionFactory.Resolve(session);
        var port = new Surface();
        Assert.Equal(OperationStatus.Succeeded, (await engine.AttachHostingSurfaceAsync(port)).Status);
        Assert.Equal(DiagramLifecycle.Empty, session.CaptureState().Lifecycle);
        await InstallEmpty(session);
        var state = session.CaptureState();
        Assert.Equal(DiagramRuntimeStatus.Ready, state.Runtime);
        Assert.Equal(DiagramSurfaceStatus.Available, state.Surface);
        Assert.True(state.Guards.Geometry.IsAvailable);
        Assert.True(port.Visible);
        Assert.NotNull(session.Documents.Capture().Value.Value.Document.VisualModel.RoutingScopes);
        Assert.Equal(0, state.History.EntryCount);
        var mapped = await session.Viewport.MapClientPointAsync(new(state.Guards.Geometry.Value.Value.Surface, new(110, 220)));
        Assert.Equal(new PointD(10, 20), mapped.Value.Value.Surface.Position);
        await session.Viewport.FocusCanvasAsync(state.SurfaceInfo.Value.Value.Lease);
        Assert.Equal(1, port.FocusCount);
    }
    [Fact]
    public async Task Stage4LeaseIsExclusiveAndRemountRetainsDocumentButRejectsOldInput()
    {
        await using var session = await Create();
        var engine = DiagramSessionFactory.Resolve(session);
        var first = new Surface();
        await engine.AttachHostingSurfaceAsync(first);
        await InstallEmpty(session);
        var native = session.Documents.Capture().Value.Value.Document;
        var lease = session.CaptureState().SurfaceInfo.Value.Value.Lease;
        var rejected = new Surface();
        Assert.Equal(OperationStatus.Rejected, (await engine.AttachHostingSurfaceAsync(rejected)).Status);
        Assert.Equal(lease, session.CaptureState().SurfaceInfo.Value.Value.Lease);
        await rejected.DisposeAsync();
        await engine.DetachHostingSurfaceAsync(first);
        Assert.True(first.Disposed);
        Assert.True(first.Renderer.IsDisposed);
        Assert.Equal(DiagramSurfaceStatus.Detached, session.CaptureState().Surface);
        Assert.Equal(native, session.Documents.Capture().Value.Value.Document);
        var second = new Surface();
        await engine.AttachHostingSurfaceAsync(second);
        await Idle(session);
        Assert.NotEqual(lease, session.CaptureState().SurfaceInfo.Value.Value.Lease);
        Assert.Equal(OperationStatus.Stale, (await session.Viewport.FocusCanvasAsync(lease)).Status);
        var before = session.CaptureState();
        await engine.DeliverHostingWheelAsync(first, lease.Generation, 10, 20, 0, false, default);
        Assert.Same(before, session.CaptureState());
    }
    [Fact]
    public async Task Stage4ZeroSizeCanBecomeVisibleAndMappingMovementDoesNotRebuild()
    {
        await using var session = await Create();
        var engine = DiagramSessionFactory.Resolve(session);
        var surface = new Surface { Measurement = new(new(0, 0), new(0, 0), 1.25) };
        Assert.Equal(OperationStatus.Succeeded, (await engine.AttachHostingSurfaceAsync(surface)).Status);
        Assert.Equal(DiagramSurfaceStatus.ZeroSize, session.CaptureState().Surface);
        surface.Measurement = new(new(100, 200), new(800, 600), 1.25);
        await engine.UpdateHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var old = session.CaptureState().Guards.Geometry.Value.Value;
        var calls = surface.Execution.Calls.Count;
        surface.Measurement = surface.Measurement with { Origin = new(75, 120) };
        await engine.UpdateHostingSurfaceAsync(surface);
        Assert.Equal(calls, surface.Execution.Calls.Count);
        Assert.NotEqual(old.MeasurementGeneration, session.CaptureState().Guards.Geometry.Value.Value.MeasurementGeneration);
        var point = await session.Viewport.MapClientPointAsync(new(old.Surface, new(85, 140)));
        Assert.Equal(new PointD(10, 20), point.Value.Value.Surface.Position);
        surface.Measurement = surface.Measurement with { Size = new(0, 0) };
        await engine.UpdateHostingSurfaceAsync(surface);
        Assert.False(session.CaptureState().Guards.Geometry.IsAvailable);
        Assert.False(surface.Visible);
    }
    [Fact]
    public async Task DelayedCompatiblePresentationRetainsPixelsAndWithholdsGeometryUntilCompletion()
    {
        await using var session = await Create();
        var engine = DiagramSessionFactory.Resolve(session);
        var surface = new Surface();
        await engine.AttachHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var previous = session.CaptureState();
        var guard = previous.Guards.Geometry.Value.Value;
        surface.Presentations.Clear();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.Execution.RenderEnteredSignal = entered;
        surface.Execution.RenderReleaseSignal = release;
        var updated = session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(1.25), previous.Guards.View.Value.Value).AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal([DiagramSurfacePresentation.Retained], surface.Presentations);
            Assert.True(surface.Visible);
            Assert.False(session.CaptureState().Guards.Geometry.IsAvailable);
        }
        finally { release.TrySetResult(); }
        Assert.Equal(OperationStatus.Succeeded, (await updated).Status);
        await Idle(session);
        var after = session.CaptureState();
        Assert.Equal([DiagramSurfacePresentation.Retained, DiagramSurfacePresentation.Available], surface.Presentations);
        Assert.NotEqual(guard.ViewportGeneration, after.Guards.Geometry.Value.Value.ViewportGeneration);
        Assert.Equal(previous.History.EntryCount, after.History.EntryCount);

        surface.Presentations.Clear();
        surface.Measurement = surface.Measurement with { DevicePixelRatio = 2 };
        await engine.UpdateHostingSurfaceAsync(surface);
        Assert.Equal(DiagramSurfacePresentation.Hidden, surface.Presentations[0]);
        Assert.Equal(DiagramSurfacePresentation.Available, surface.Presentations[^1]);
    }

    [Fact]
    public async Task Stage4RenderFaultSuppressesHitsAndRetryDoesNotReplayNativeWork()
    {
        await using var session = await Create();
        var engine = DiagramSessionFactory.Resolve(session);
        var surface = new Surface();
        await engine.AttachHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var native = session.Documents.Capture().Value.Value.Document;
        surface.Execution.RenderResult = Canvas2DRendererTestExecution.Failure("test:render");
        await session.Viewport.ApplyAsync(new ViewportIntent.ZoomTo(1.25), session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(DiagramRuntimeStatus.Ready, session.CaptureState().Runtime);
        Assert.Equal(DiagramSurfaceStatus.RenderFaulted, session.CaptureState().Surface);
        Assert.False(session.CaptureState().Guards.Geometry.IsAvailable);
        Assert.False(surface.Visible);
        surface.Execution.RenderResult = Canvas2DRendererTestExecution.Success();
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.RetryRenderAsync(session.CaptureState().SurfaceInfo.Value.Value.Lease)).Status);
        Assert.True(session.CaptureState().Guards.Geometry.IsAvailable);
        Assert.Equal(native, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stage4ExternalPlacementCommitsOnceAndUndoRestoresExactDocument(bool readOnly)
    {
        await using var session = await Create(readOnly ? NativeAccessMode.ReadOnly : NativeAccessMode.Editable);
        var surface = new Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var view = session.CaptureState().Guards.View.Value.Value;
        var started = await session.Toolbox.BeginExternalDropAsync(new(new("bpmn:toolbox:task"), ActionArguments.Empty), view);
        if (readOnly) { Assert.Equal(OperationStatus.Rejected, started.Status); return; }
        Assert.Equal(OperationStatus.Succeeded, started.Status);
        var token = started.Value.Value;
        var point = new ClientPointRequest(session.CaptureState().SurfaceInfo.Value.Value.Lease, new(350, 450));
        Assert.Equal(OperationStatus.Succeeded, (await session.Toolbox.PreviewExternalDropAsync(token, point)).Status);
        var commit = await session.Toolbox.CommitExternalDropAsync(token, point);
        Assert.True(commit.Status == OperationStatus.Succeeded, string.Join(";", commit.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        await Idle(session);
        Assert.Single(session.Documents.Capture().Value.Value.Document.SemanticModel.Elements);
        Assert.Equal(OperationStatus.Stale, (await session.Toolbox.CommitExternalDropAsync(token, point)).Status);
        Assert.Equal(1, session.CaptureState().History.EntryCount);
        Assert.Equal(OperationStatus.Succeeded, (await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
        await Idle(session);
        Assert.Empty(session.Documents.Capture().Value.Value.Document.SemanticModel.Elements);
    }
    [Theory]
    [InlineData(0.5, 1)]
    [InlineData(1, 1.25)]
    [InlineData(2, 2)]
    public async Task StartEventPreviewAndFinalDropUseCurrentClientOriginAndViewport(double zoom, double dpr)
    {
        await using var session = await Create();
        var surface = new Surface { Measurement = new(new(81.25, 117.5), new(800, 600), dpr) };
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var view = session.CaptureState().Guards.View.Value.Value;
        var grid = session.CaptureState().Preferences.Grid with { SnapToGrid = false };
        Assert.True((await session.Presentation.SetPreferencesAsync(new(grid), view)).Value.HasValue);
        Assert.True((await session.Viewport.ApplyAsync(new ViewportIntent.Set(new(zoom, new(-13, -17))), view)).Value.HasValue);
        await Idle(session);
        var state = session.CaptureState();
        var tool = await session.Toolbox.BeginExternalDropAsync(new(new("bpmn:toolbox:start-event"), ActionArguments.Empty), state.Guards.View.Value.Value);
        Assert.True(tool.Value.HasValue);
        var lease = state.SurfaceInfo.Value.Value.Lease;
        var preview = await session.Toolbox.PreviewExternalDropAsync(tool.Value.Value, new(lease, new(394.25, 300.5)));
        var bounds = Assert.IsType<RectD>(preview.Value.Value.Bounds);
        Assert.Equal(326 / zoom, bounds.X + bounds.Width / 2, 8);
        Assert.Equal(200 / zoom, bounds.Y + bounds.Height / 2, 8);
        Assert.Equal(0UL, session.Documents.Capture().Value.Value.Document.Revision.Value);

        surface.Measurement = new(new(61.25, 102.5), new(800, 600), dpr);
        var commit = await session.Toolbox.CommitExternalDropAsync(tool.Value.Value, new(lease, new(434.25, 365.5)));
        Assert.True(commit.Value.HasValue);
        var doc = session.Documents.Capture().Value.Value.Document;
        var visual = Assert.Single(doc.VisualModel.VisualStates);
        Assert.Equal(386 / zoom, visual.Position.X + visual.Size.Width / 2, 8);
        Assert.Equal(280 / zoom, visual.Position.Y + visual.Size.Height / 2, 8);
        Assert.Equal(1UL, doc.Revision.Value);
        Assert.False(session.CaptureState().Interaction.IsAvailable);
        Assert.Equal(OperationStatus.Stale, (await session.Toolbox.CommitExternalDropAsync(tool.Value.Value, new(lease, new(434.25, 365.5)))).Status);
    }

    internal sealed class Surface : IDiagramSurfacePort
    {
        public string CanvasId => "test-surface";
        public Canvas2DRenderer Renderer { get; }
        internal Canvas2DRendererTestExecution Execution { get; } = new();
        internal DiagramBrowserMeasurement Measurement { get; set; } = new(new(100, 200), new(800, 600), 1.25);
        internal bool Visible { get; private set; }
        internal List<DiagramSurfacePresentation> Presentations { get; } = [];
        internal bool Disposed { get; private set; }
        internal int FocusCount { get; private set; }
        internal int ReleaseCaptureCount { get; private set; }
        internal List<long> ReleasedCaptures { get; } = [];
        internal string Cursor { get; private set; } = "default";
        internal Surface()
        {
            Execution.MeasurementResult.ResolvedFontIdentity = "test:session-font@1";
            Renderer = new(Execution, new(fontResources: [new("test:session-font", "1", "sans-serif", "/fonts/test-session.woff2", 400,
                Inceptus.DiagramEngine.Contracts.Text.TextFontStyle.Normal)], defaultFontFamily: "sans-serif"));
        }
        public ValueTask<DiagramBrowserMeasurement> MeasureAsync(CancellationToken cancellationToken) => ValueTask.FromResult(Measurement);
        public ValueTask PresentAsync(DiagramSurfacePresentation presentation, long leaseGeneration, long version, CancellationToken cancellationToken)
        {
            Presentations.Add(presentation);
            Visible = presentation != DiagramSurfacePresentation.Hidden;
            return ValueTask.CompletedTask;
        }
        public ValueTask FocusAsync(CancellationToken cancellationToken) { FocusCount++; return ValueTask.CompletedTask; }
        public ValueTask ReleaseCaptureAsync(long generation, CancellationToken cancellationToken) { ReleaseCaptureCount++; ReleasedCaptures.Add(generation); return ValueTask.CompletedTask; }
        public ValueTask SetCursorAsync(string cursor, CancellationToken cancellationToken) { Cursor = cursor; return ValueTask.CompletedTask; }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
    }
}
