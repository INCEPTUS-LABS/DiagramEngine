using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using PublicGeometryGuard = Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

/// <summary>Internal measured-input port. Stage 4 binds it to the single engine-owned surface lease.</summary>
internal interface IDiagramSurfaceMeasurements
{
    DiagramSurfaceMeasurement? Capture();
}
internal sealed record DiagramSurfaceMeasurement(SurfaceLeaseId Surface, long Generation, PointD ClientOrigin, SizeD CssSize);

public sealed partial class EditingSession
{
    private long _hostingContentGeneration;
    private Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneItem[]? _hostingContentGeometry;

    private void UpdateHostingContentGeneration()
    {
        var items = _currentScene!.Items.Where(i =>
            (i.Origin.Categories & Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneOriginCategory.EditorState) == 0).ToArray();
        var previous = _hostingContentGeometry;
        if (previous is null || previous.Length != items.Length || items.Where((item, index) =>
            item.Id != previous[index].Id || item.Layer != previous[index].Layer || item.ZIndex != previous[index].ZIndex ||
            !Equals(item.Geometry, previous[index].Geometry) || item.Transform != previous[index].Transform || item.Clip != previous[index].Clip ||
            item.IsVisible != previous[index].IsVisible || !Equals(item.HitTestPolicy, previous[index].HitTestPolicy) ||
            !Equals(item.Origin, previous[index].Origin) || !Equals(item.Metadata, previous[index].Metadata) ||
            !Equals(item.SpatialRegion, previous[index].SpatialRegion) || !Equals(item.ConnectorPresentationMapping, previous[index].ConnectorPresentationMapping) ||
            !Equals(item.ProcessPlacement, previous[index].ProcessPlacement) || !Equals(item.DerivedRegionMapping, previous[index].DerivedRegionMapping)).Any())
            _hostingContentGeneration = checked(_hostingContentGeneration + 1);
        _hostingContentGeometry = items;
    }

    private ValueTask<Operation<T>> UnderMeasuredHostingGateAsync<T>(Func<ValueTask<Operation<T>>> work,
        CancellationToken cancellationToken, Func<bool>? guard = null) =>
        UnderHostingGateAsync(async () =>
        {
            IDiagramSurfacePort? port;
            lock (_sync) port = _hostingSurface;
            if (port is not null) await UpdateHostingSurfaceCoreAsync(port, cancellationToken, commandGateHeld: true).ConfigureAwait(false);
            return await work().ConfigureAwait(false);
        }, cancellationToken, guard);
    private ValueTask<Operation<T>> UnderMeasuredHostingTransientGateAsync<T>(Func<ValueTask<Operation<T>>> work,
        CancellationToken cancellationToken, Func<bool>? guard = null) =>
        UnderMeasuredHostingGateAsync(async () => await PresentHostingTransientUnderGateAsync(await work().ConfigureAwait(false), cancellationToken).ConfigureAwait(false), cancellationToken, guard);
    // This port supplies browser measurements only. It cannot issue guards, install a
    // Scene, choose a native target or mutate the Document. No Stage 3 binding is installed.
    internal IDiagramSurfaceMeasurements? HostingSurfaceMeasurements { get; set; }
    private sealed record HostingGeometryFrame(DocumentSnapshot Document, Canvas2DScene Scene,
        PublicGeometryGuard Guard, DiagramSurfaceMeasurement Measurement);

    private HostingGeometryFrame? CaptureHostingGeometryFrame()
    {
        if (_document is null || _currentScene is not { } scene || !_hostingState!.Guards.Geometry.Value.HasValue ||
            HostingSurfaceMeasurements?.Capture() is not { } measured || measured.CssSize.IsEmpty) return null;
        var guard = _hostingState.Guards.Geometry.Value.Value;
        if (!Matches(guard) || !ReferenceEquals(measured.Surface, guard.Surface) || measured.Generation != guard.MeasurementGeneration ||
            scene.DocumentId != _document.DocumentId || scene.SourceRevision != _document.Revision || scene.PresentationContext != guard.View.Context) return null;
        return new(_document.CaptureSnapshot(), scene, guard, measured);
    }
    private static MappedPoint MapHostingPoint(HostingGeometryFrame frame, ClientPointRequest point) =>
        DiagramGeometryResolver.Map(frame.Document, frame.Scene, frame.Guard, frame.Measurement.ClientOrigin, frame.Measurement.CssSize, point.ClientPosition);
    private static Availability<AnchorSnapshot> ResolveHostingAnchor(HostingGeometryFrame frame, AnchorRequest request) =>
        DiagramGeometryResolver.Anchor(frame.Document, frame.Scene, frame.Guard, frame.Measurement.ClientOrigin, frame.Measurement.CssSize, request);
}
