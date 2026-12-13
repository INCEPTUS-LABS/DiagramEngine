using System.Collections.Immutable;
using System.Reflection;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Text;

namespace Inceptus.DiagramEngine.IntegrationTests;

internal sealed class NativeRecordingRenderExecution : ICanvas2DRenderExecution
{
    internal List<Canvas2DTextMeasurementRequestData> MeasurementRequests { get; } = [];
    internal int RenderCount { get; private set; }
    internal int FullUploadCount { get; private set; }
    internal int ViewportRenderCount { get; private set; }
    internal Canvas2DRenderFrame? LastContent { get; private set; }
    internal Canvas2DViewportFrame? LastViewport { get; private set; }
    internal TaskCompletionSource? RenderStarted { get; set; }
    internal TaskCompletionSource? RenderRelease { get; set; }
    internal Canvas2DInteropOperationResult RenderResult { get; set; } = Success();

    public ValueTask<Canvas2DInteropOperationResult> InitializeAsync(
        string canvasElementId,
        Canvas2DSurfaceSize surfaceSize,
        ImmutableSortedDictionary<string, string> imageResources,
        ImmutableArray<Canvas2DFontResource> fontResources,
        string? defaultFontFamily) =>
        ValueTask.FromResult(Success());

    public ValueTask<Canvas2DInteropOperationResult> ResizeAsync(
        Canvas2DSurfaceSize surfaceSize) =>
        ValueTask.FromResult(Success());

    public async ValueTask<Canvas2DInteropOperationResult> RenderAsync(Canvas2DRenderFrame frame)
    {
        RenderCount++;
        FullUploadCount++;
        LastContent = frame;
        RenderStarted?.TrySetResult();
        if (RenderRelease is not null) await RenderRelease.Task;
        return RenderResult;
    }

    public async ValueTask<Canvas2DInteropOperationResult> RenderViewportAsync(Canvas2DViewportFrame frame)
    {
        RenderCount++;
        ViewportRenderCount++;
        LastViewport = frame;
        RenderStarted?.TrySetResult();
        if (RenderRelease is not null) await RenderRelease.Task;
        return RenderResult;
    }

    public ValueTask<Canvas2DTextMeasurementInteropResult> MeasureTextAsync(
        Canvas2DTextMeasurementRequestData request)
    {
        MeasurementRequests.Add(request);
        var width = request.Text.Sum(character => character switch
        {
            ' ' => request.FontSize * 0.33d,
            >= 'A' and <= 'Z' => request.FontSize * 0.62d,
            >= 'a' and <= 'z' => request.FontSize * 0.54d,
            >= '0' and <= '9' => request.FontSize * 0.55d,
            _ => request.FontSize * 0.58d,
        });
        var ascent = request.FontSize * 0.75d;
        var descent = request.FontSize * 0.25d;
        return ValueTask.FromResult(new Canvas2DTextMeasurementInteropResult
        {
            Succeeded = true,
            Width = width,
            Ascent = ascent,
            Descent = descent,
            LineHeight = request.LineHeight,
            BoundingX = 0d,
            BoundingY = -ascent,
            BoundingWidth = width,
            BoundingHeight = ascent + descent,
            ResolvedFontIdentity = $"{request.FontIdentity}@{request.FontVersion}",
        });
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static Canvas2DInteropOperationResult Success() => new() { Succeeded = true };
}
