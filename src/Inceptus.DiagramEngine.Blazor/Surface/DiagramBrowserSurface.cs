using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.Blazor.Surface;

internal sealed class DiagramBrowserSurface : IDiagramSurfacePort
{
    private readonly IJSRuntime _js;
    private readonly EditingSession _owner;
    private readonly CancellationTokenSource _lifetime = new();
    private IJSObjectReference? _module;
    private IJSObjectReference? _browser;
    private DotNetObjectReference<DiagramBrowserSurface>? _reference;
    private bool _disposed;
    public string CanvasId { get; }
    public Canvas2DRenderer Renderer { get; }
    internal DiagramBrowserSurface(IJSRuntime js, Canvas2DRendererConfiguration renderer, EditingSession owner, string id)
    { _js = js; _owner = owner; CanvasId = id; Renderer = new(js, renderer); }
    internal async ValueTask StartAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        _module = await _js.InvokeAsync<IJSObjectReference>("import", linked.Token, "./_content/Inceptus.DiagramEngine.Blazor/inceptus.diagramCanvas.js");
        _reference = DotNetObjectReference.Create(this);
        _browser = await _module.InvokeAsync<IJSObjectReference>("createDiagramSurface", linked.Token, CanvasId, _reference);
    }
    public async ValueTask<DiagramBrowserMeasurement> MeasureAsync(CancellationToken cancellationToken)
    {
        var value = await _browser!.InvokeAsync<BrowserMeasurement>("measure", cancellationToken);
        return new(new PointD(value.Left, value.Top), new SizeD(value.Width, value.Height), value.DevicePixelRatio);
    }
    public ValueTask PresentAsync(DiagramSurfacePresentation presentation, long leaseGeneration, long version, CancellationToken cancellationToken) =>
        _browser!.InvokeVoidAsync("present", cancellationToken, (int)presentation, leaseGeneration, version);
    public ValueTask FocusAsync(CancellationToken cancellationToken) => _browser!.InvokeVoidAsync("focus", cancellationToken);
    public ValueTask ReleaseCaptureAsync(long generation, CancellationToken cancellationToken) => _browser!.InvokeVoidAsync("releaseCapture", cancellationToken, generation);
    public ValueTask SetCursorAsync(string cursor, CancellationToken cancellationToken) => _browser!.InvokeVoidAsync("setCursor", cancellationToken, cursor);
    [JSInvokable]
    public async Task OnSurfaceChanged()
    { if (!_disposed) await _owner.UpdateHostingSurfaceAsync(this, _lifetime.Token); }
    [JSInvokable]
    public async Task OnCanvasPointerInput(int kind, long pointerId, int button, int buttons, bool isPrimary,
        double clientX, double clientY, double canvasLeft, double canvasTop, bool altKey, bool controlKey,
        bool metaKey, bool shiftKey, long captureGeneration, bool isTouch, long epoch)
    {
        if (!_disposed) await _owner.DeliverHostingPointerAsync(this, epoch, new((DiagramPointerKind)kind, pointerId, button, buttons,
            isPrimary, clientX, clientY, canvasLeft, canvasTop, altKey, controlKey, metaKey, shiftKey, captureGeneration, isTouch), _lifetime.Token);
    }
    [JSInvokable]
    public async Task OnCanvasWheelInput(double x, double y, int mode, bool control, bool meta, long epoch)
    { if (!_disposed) await _owner.DeliverHostingWheelAsync(this, epoch, x, y, mode, control || meta, _lifetime.Token); }
    [JSInvokable]
    public async Task OnKeyInput(string key, bool control, bool meta, bool shift, bool alt, long epoch)
    { if (!_disposed) await _owner.DeliverHostingKeyAsync(this, epoch, key, control || meta, shift, alt, _lifetime.Token); }
    internal async ValueTask DetachAsync()
    { await _owner.DetachHostingSurfaceAsync(this); await DisposeAsync(); }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _lifetime.CancelAsync();
        try { if (_browser is not null) await _browser.InvokeVoidAsync("dispose"); }
        catch (JSDisconnectedException) { }
        finally
        {
            try { if (_browser is not null) await _browser.DisposeAsync(); }
            catch (JSDisconnectedException) { }
            finally
            {
                _reference?.Dispose();
                try { if (_module is not null) await _module.DisposeAsync(); }
                catch (JSDisconnectedException) { }
                finally { await Renderer.DisposeAsync(); _lifetime.Dispose(); }
            }
        }
    }
    private sealed class BrowserMeasurement
    {
        public double Left { get; set; }
        public double Top { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public double DevicePixelRatio { get; set; }
    }
}
