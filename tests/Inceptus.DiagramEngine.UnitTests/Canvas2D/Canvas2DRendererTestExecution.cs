using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

internal sealed class Canvas2DRendererTestExecution : ICanvas2DRenderExecution
{
    internal Func<CancellationToken, ValueTask<Inceptus.DiagramEngine.Contracts.Hosting.FrozenPresentationResources>>? CaptureResources { get; set; }
    public ValueTask<Inceptus.DiagramEngine.Contracts.Hosting.FrozenPresentationResources> CaptureResourcesAsync(
        ImmutableSortedDictionary<string, string> images, ImmutableArray<Canvas2DFontResource> fonts, CancellationToken cancellationToken) =>
        CaptureResources is not null ? CaptureResources(cancellationToken) :
        ValueTask.FromResult(new Inceptus.DiagramEngine.Contracts.Hosting.FrozenPresentationResources(
            ImmutableDictionary<string, string>.Empty,
            fonts.ToImmutableDictionary(f => f.FontFamily, _ => "data:font/woff2;base64,d09GMgAAAAAAAAAA", StringComparer.Ordinal), "sans-serif"));
    internal List<string> Calls { get; } = [];

    internal List<long> CancelledDecorationContentVersions { get; } = [];

    internal bool ReleaseRenderOnDecorationRetirement { get; set; }

    internal Canvas2DViewportFrame? LastViewportFrame { get; private set; }

    internal Canvas2DRenderFrame? LastFrame { get; private set; }

    internal Canvas2DSurfaceSize? LastSurfaceSize { get; private set; }

    internal ImmutableSortedDictionary<string, string>? LastImageResources { get; private set; }

    internal ImmutableArray<Canvas2DFontResource> LastFontResources { get; private set; } = [];

    internal string? LastDefaultFontFamily { get; private set; }

    internal Canvas2DTextMeasurementRequestData? LastMeasurementRequest { get; private set; }

    internal Canvas2DInteropOperationResult InitializeResult { get; set; } = Success();

    internal Canvas2DInteropOperationResult ResizeResult { get; set; } = Success();

    internal Canvas2DInteropOperationResult RenderResult { get; set; } = Success();

    internal Canvas2DTextMeasurementInteropResult MeasurementResult { get; set; } =
        SuccessfulMeasurement();

    internal Exception? InitializeException { get; set; }

    internal Exception? ResizeException { get; set; }

    internal Exception? RenderException { get; set; }

    internal Exception? MeasurementException { get; set; }
    internal Func<Canvas2DTextMeasurementRequestData, Canvas2DTextMeasurementInteropResult>? MeasurementProvider { get; set; }

    internal TaskCompletionSource? RenderEnteredSignal { get; set; }

    internal TaskCompletionSource? RenderReleaseSignal { get; set; }

    internal Exception? DisposeException { get; set; }

    internal bool IsDisposed { get; private set; }

    internal int DisposeCount { get; private set; }

    public ValueTask<Canvas2DInteropOperationResult> InitializeAsync(
        string canvasElementId,
        Canvas2DSurfaceSize surfaceSize,
        ImmutableSortedDictionary<string, string> imageResources,
        ImmutableArray<Canvas2DFontResource> fontResources,
        string? defaultFontFamily)
    {
        Calls.Add($"initialize:{canvasElementId}");
        LastSurfaceSize = surfaceSize;
        LastImageResources = imageResources;
        LastFontResources = fontResources;
        LastDefaultFontFamily = defaultFontFamily;
        if (InitializeException is not null)
        {
            throw InitializeException;
        }

        return ValueTask.FromResult(InitializeResult);
    }

    public ValueTask<Canvas2DInteropOperationResult> ResizeAsync(Canvas2DSurfaceSize surfaceSize)
    {
        Calls.Add("resize");
        LastSurfaceSize = surfaceSize;
        if (ResizeException is not null)
        {
            throw ResizeException;
        }

        return ValueTask.FromResult(ResizeResult);
    }

    public async ValueTask<Canvas2DInteropOperationResult> RenderAsync(Canvas2DRenderFrame frame)
    {
        Calls.Add("render");
        LastFrame = frame;
        RenderEnteredSignal?.TrySetResult();
        if (RenderReleaseSignal is not null)
        {
            await RenderReleaseSignal.Task;
        }

        if (RenderException is not null)
        {
            throw RenderException;
        }

        return RenderResult;
    }

    public async ValueTask<Canvas2DInteropOperationResult> RenderViewportAsync(Canvas2DViewportFrame frame)
    {
        Calls.Add("renderViewport");
        LastViewportFrame = frame;
        RenderEnteredSignal?.TrySetResult();
        if (RenderReleaseSignal is not null)
        {
            await RenderReleaseSignal.Task;
        }

        if (RenderException is not null)
        {
            throw RenderException;
        }

        return RenderResult;
    }

    public ValueTask CancelDecorationPreparationAsync(long contentVersion)
    {
        CancelledDecorationContentVersions.Add(contentVersion);
        if (ReleaseRenderOnDecorationRetirement)
        {
            RenderResult = Failure(Canvas2DRendererDiagnosticCodes.RenderingFailed);
            RenderReleaseSignal?.TrySetResult();
        }
        return ValueTask.CompletedTask;
    }

    public ValueTask<Canvas2DTextMeasurementInteropResult> MeasureTextAsync(
        Canvas2DTextMeasurementRequestData request)
    {
        Calls.Add("measure");
        LastMeasurementRequest = request;
        if (MeasurementException is not null)
        {
            throw MeasurementException;
        }

        return ValueTask.FromResult(MeasurementProvider?.Invoke(request) ?? MeasurementResult);
    }

    public ValueTask DisposeAsync()
    {
        Calls.Add("dispose");
        DisposeCount++;
        IsDisposed = true;
        if (DisposeException is not null)
        {
            throw DisposeException;
        }

        return ValueTask.CompletedTask;
    }

    internal static Canvas2DInteropOperationResult Success() => new() { Succeeded = true };

    internal static Canvas2DInteropOperationResult Failure(string code, string? source = null) =>
        new() { Succeeded = false, Code = code, SourceIdentity = source };

    internal static Canvas2DTextMeasurementInteropResult SuccessfulMeasurement() => new()
    {
        Succeeded = true,
        Width = 80d,
        Ascent = 10d,
        Descent = 3d,
        LineHeight = 18d,
        BoundingX = -1d,
        BoundingY = -10d,
        BoundingWidth = 82d,
        BoundingHeight = 14d,
        ResolvedFontIdentity = "test:font:inter@4.0",
    };
}
