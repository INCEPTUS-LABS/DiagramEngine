using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Layout;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Projection;
using Inceptus.DiagramEngine.Contracts.Routing;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public sealed class DecorationGuard
{
    internal DecorationGuard(DocumentGuard document, long generation, long applicationRevision)
    { Document = document; Generation = generation; ApplicationRevision = applicationRevision; }
    public DocumentGuard Document { get; }
    public long Generation { get; }
    public long ApplicationRevision { get; }
}

/// <summary>Frozen passive content, never an application callback or a native mutation.</summary>
public sealed record DecorationBatch(long ApplicationRevision, Canvas2DSceneContributorId ProviderId,
    Canvas2DDecorationContent Content, Canvas2DDecorationResourceSet Resources);
public sealed record DecorationReceipt(DecorationGuard Guard, bool Presented);

/// <summary>Frozen export values. No active Scene, renderer, cache, or lifetime is retained.</summary>
public sealed class FrozenPresentationData
{
    internal FrozenPresentationData(ProjectedGraph graph, LayoutResult layout, RoutingResult routing,
        ImmutableArray<Canvas2DSceneItem> items, ImmutableArray<Canvas2DDecorationPart> decorationParts)
    { Graph = graph; Layout = layout; Routing = routing; Items = items; DecorationParts = decorationParts; }
    public ProjectedGraph Graph { get; }
    public LayoutResult Layout { get; }
    public RoutingResult Routing { get; }
    public ImmutableArray<Canvas2DSceneItem> Items { get; }
    public ImmutableArray<Canvas2DDecorationPart> DecorationParts { get; }
}

/// <summary>Self-contained resources captured with the geometry, never live URLs.</summary>
public sealed record FrozenPresentationResources(
    ImmutableDictionary<string, string> Images, ImmutableDictionary<string, string> Fonts, string DefaultFontFamily)
{
    public static FrozenPresentationResources Empty { get; } = new(
        ImmutableDictionary<string, string>.Empty, ImmutableDictionary<string, string>.Empty, "sans-serif");
}

public sealed class PresentationCapture
{
    internal PresentationCapture(DocumentSnapshot document, ViewGuard view, EditorState.ViewportSnapshot viewport,
        FrozenPresentationData data, FrozenPresentationResources resources)
    { CaptureId = Guid.NewGuid(); Document = document; View = view; Viewport = viewport; Data = data; Resources = resources; }
    public Guid CaptureId { get; }
    public DocumentSnapshot Document { get; }
    public ViewGuard View { get; }
    public PresentationViewContext PresentationContext => View.Context;
    public EditorState.ViewportSnapshot Viewport { get; }
    public FrozenPresentationData Data { get; }
    public FrozenPresentationResources Resources { get; }
}

public enum GraphicalFormat { Svg, Png }
public sealed record GraphicalExportOptions(GraphicalFormat Format, double Margin = 24, double RasterScale = 2,
    long MaximumBytes = 128L * 1024 * 1024);
public sealed record GraphicalArtifact(ImmutableArray<byte> Bytes, string MediaType, SizeD? PixelSize, Guid CaptureId);
