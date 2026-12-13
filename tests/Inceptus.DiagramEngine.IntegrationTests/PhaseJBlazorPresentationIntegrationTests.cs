using System.Collections.Immutable;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;
using Inceptus.DiagramEngine.Canvas2D.Scene;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class PhaseJBlazorPresentationIntegrationTests
{
    [Fact]
    public async Task NeutralSessionRunsCompletePipelineAndResizesWithoutAuthoritativeEffects()
    {
        var execution = new RecordingExecution();
        var renderer = new Canvas2DRenderer(
            execution,
            new Canvas2DRendererConfiguration(
                fontResources:
                [
                    new Canvas2DFontResource(
                        "org.dejavu.DejaVuSans",
                        "2.37",
                        "DejaVu Sans",
                        "fonts/DejaVuSans-2.37.ttf"),
                ],
                defaultFontFamily: "DejaVu Sans"));
        var composition = NeutralDemoPipeline.CreateComposition();
        Assert.True((await renderer.InitializeAsync("canvas", new(800, 600, 1))).Succeeded);
        var attached = await EditingSession.AttachAsync(composition.Document, renderer, composition.Configuration);
        Assert.Equal(EditingSessionAttachStatus.Ready, attached.Status);
        await using var session = Assert.IsType<EditingSession>(attached.Session);
        var initialSession = session.CaptureState();
        var initialScene = Assert.IsType<Inceptus.DiagramEngine.Canvas2D.Scene.Canvas2DScene>(initialSession.CurrentScene);
        var initialRevision = initialSession.DocumentRevision;
        var initialEditor = initialSession.EditorState;
        var initialHistory = initialSession.HistoryStatus;
        var initialGraph = initialSession.ProjectedGraph;
        var initialLayout = initialSession.LayoutResult;
        var initialRouting = initialSession.RoutingResult;
        var counters = composition.Counters;

        Assert.Equal(EditingSessionStatus.Ready, initialSession.Status);
        Assert.True(initialSession.IsCurrentScenePresented);
        Assert.Equal(5, counters.ProjectionRuleInvocationCount);
        Assert.Equal(1, counters.LayoutInvocationCount);
        Assert.Equal(1, counters.RoutingInvocationCount);
        Assert.Equal(1, counters.SceneContributionInvocationCount);
        Assert.Equal(6, initialScene.Items.Count(item =>
            item.Origin.SemanticElementId is not null &&
            item.Origin.ProjectedObjectId is not null &&
            item.Layer == Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Content));
        Assert.Equal(3, initialScene.Items.Count(item =>
            item.Layer == Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Content &&
            item.Origin.Categories.HasFlag(
                Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneOriginCategory.RegisteredExtension) &&
            item.PersistentAppearance.Count > 0));
        Assert.Equal(4, initialScene.Items.Count(item =>
            item.Layer == Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Connector));

        var resized = new Canvas2DSurfaceSize(960d, 540d, 2d);
        Assert.True((await session.ResizeAsync(resized)).Succeeded);
        var resizedSession = session.CaptureState();
        Assert.Equal(["initialize:canvas", "render", "resize", "render"], execution.Calls);
        Assert.True(resizedSession.IsCurrentScenePresented);
        Assert.Equal(initialRevision, resizedSession.DocumentRevision);
        Assert.True(initialEditor.Selection.AsSpan().SequenceEqual(
            resizedSession.EditorState.Selection.AsSpan()));
        Assert.Equal(initialEditor.HoveredObjectId, resizedSession.EditorState.HoveredObjectId);
        Assert.Equal(initialEditor.ActiveToolId, resizedSession.EditorState.ActiveToolId);
        Assert.Equal(initialEditor.FocusTargetId, resizedSession.EditorState.FocusTargetId);
        Assert.Equal(initialEditor.ActiveGesture, resizedSession.EditorState.ActiveGesture);
        Assert.Equal(initialEditor.TemporaryFeedback.AsEnumerable(), resizedSession.EditorState.TemporaryFeedback.AsEnumerable());
        Assert.Equal(initialEditor.ToolState, resizedSession.EditorState.ToolState);
        Assert.Equal(
            Canvas2DSceneBuilder.CalculateVisibleDocumentRegion(
                resizedSession.EditorState.Viewport,
                resized),
            resizedSession.EditorState.Viewport.VisibleDocumentRegion);
        Assert.Equal(initialHistory, resizedSession.HistoryStatus);
        Assert.Same(initialGraph, resizedSession.ProjectedGraph);
        Assert.Same(initialLayout, resizedSession.LayoutResult);
        Assert.Same(initialRouting, resizedSession.RoutingResult);
        Assert.NotSame(initialScene, resizedSession.CurrentScene);
        Assert.Equal(5, counters.ProjectionRuleInvocationCount);
        Assert.Equal(1, counters.LayoutInvocationCount);
        Assert.Equal(1, counters.RoutingInvocationCount);
        Assert.Equal(2, counters.SceneContributionInvocationCount);
    }

    private sealed class RecordingExecution : ICanvas2DRenderExecution
    {
        internal List<string> Calls { get; } = [];

        public ValueTask<Canvas2DInteropOperationResult> InitializeAsync(
            string canvasElementId,
            Canvas2DSurfaceSize surfaceSize,
            ImmutableSortedDictionary<string, string> imageResources,
            ImmutableArray<Canvas2DFontResource> fontResources,
            string? defaultFontFamily)
        {
            Calls.Add($"initialize:{canvasElementId}");
            return ValueTask.FromResult(Success());
        }

        public ValueTask<Canvas2DInteropOperationResult> ResizeAsync(Canvas2DSurfaceSize surfaceSize)
        {
            Calls.Add("resize");
            return ValueTask.FromResult(Success());
        }

        public ValueTask<Canvas2DInteropOperationResult> RenderAsync(Canvas2DRenderFrame frame)
        {
            Calls.Add("render");
            return ValueTask.FromResult(Success());
        }

        public ValueTask<Canvas2DInteropOperationResult> RenderViewportAsync(Canvas2DViewportFrame frame)
        {
            Calls.Add("render");
            return ValueTask.FromResult(Success());
        }

        public ValueTask<Canvas2DTextMeasurementInteropResult> MeasureTextAsync(
            Canvas2DTextMeasurementRequestData request)
        {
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
}
