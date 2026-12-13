using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using NativeViewport = Inceptus.DiagramEngine.Contracts.EditorState.ViewportSnapshot;
using PublicViewport = Inceptus.DiagramEngine.Contracts.Hosting.ViewportSnapshot;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramViewport
{
    private const double HostingMinimumZoom = .25;
    private const double HostingMaximumZoom = 4;
    private long _hostingViewportGeneration;
    ValueTask<Operation<PublicViewport>> IDiagramViewport.ApplyAsync(ViewportIntent intent, ViewGuard expected, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(async () =>
        {
            NativeViewport requested;
            NativeViewport original;
            lock (_sync)
            {
                if (!Matches(expected)) return HostingResult<PublicViewport>(OperationStatus.Stale);
                var editor = EditorState.CaptureSnapshot();
                // A two-click connection keeps its source in document coordinates and
                // supports navigating the viewport before choosing the target. An active
                // pointer gesture or another issued interaction still blocks this path.
                var connectionTool = _hostingInteraction is { Kind: "Tool" } &&
                    (ConnectionToolState.GetSelection(editor) is not null || _hostingPan is not null);
                if (editor.ActiveGesture is not null || _hostingInteraction is not null && !connectionTool)
                    return HostingResult<PublicViewport>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
                original = EditorState.CaptureSnapshot().Viewport;
                if (intent is ViewportIntent.FitSelection fit && !Matches(fit.Selection)) return HostingResult<PublicViewport>(OperationStatus.Stale);
                var anchor = intent switch { ViewportIntent.ZoomTo to => to.Anchor, ViewportIntent.ZoomBy by => by.Anchor, _ => null };
                if (anchor is not null && (!Matches(anchor.Geometry) || !ReferenceEquals(anchor.Point.Surface, anchor.Geometry.Surface) ||
                    anchor.Point.MeasurementGeneration != anchor.Geometry.MeasurementGeneration)) return HostingResult<PublicViewport>(OperationStatus.Stale);
                try
                {
                    switch (intent)
                    {
                        case ViewportIntent.Pan pan: requested = new(original.Zoom, original.Pan + pan.CssDelta, original.VisibleDocumentRegion); break;
                        case ViewportIntent.Set set: requested = new(Math.Clamp(set.Viewport.Zoom, HostingMinimumZoom, HostingMaximumZoom), set.Viewport.Pan, original.VisibleDocumentRegion); break;
                        case ViewportIntent.ZoomTo to: requested = ZoomHostingViewport(original, to.Scale, anchor); break;
                        case ViewportIntent.ZoomBy by: requested = ZoomHostingViewport(original, original.Zoom * by.Factor, anchor); break;
                        case ViewportIntent.ActualSize: requested = ZoomHostingViewport(original, 1, null); break;
                        case ViewportIntent.FitContent or ViewportIntent.FitSelection or ViewportIntent.Reveal:
                            if (_currentScene is null || original.VisibleDocumentRegion is null) return HostingResult<PublicViewport>(OperationStatus.Unavailable, reason: "GEOMETRY_UNAVAILABLE");
                            var ids = intent is ViewportIntent.FitSelection selection ? selection.Selection.Targets :
                                intent is ViewportIntent.Reveal reveal ? [reveal.Target] : CaptureHostingRepresentations();
                            var boxes = _currentScene.Items.Where(item => item.IsVisible &&
                                (item.Origin.Categories & Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneOriginCategory.EditorState) == 0 &&
                                item.Layer is Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Content or
                                    Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Connector or Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Label &&
                                (intent is ViewportIntent.FitContent || ids.Any(target => HostingItemMatches(item, target)))).Select(item => item.Bounds).ToArray();
                            if (boxes.Length == 0) return HostingResult<PublicViewport>(OperationStatus.Unavailable, reason: "TARGET_UNAVAILABLE");
                            var left = boxes.Min(b => b.Left); var top = boxes.Min(b => b.Top);
                            var right = boxes.Max(b => b.Right); var bottom = boxes.Max(b => b.Bottom);
                            var surface = Canvas2DSceneBuilder.CalculateCanvasCssSurface(original);
                            var scale = intent is ViewportIntent.Reveal ? original.Zoom : Math.Clamp(Math.Min(surface.CssWidth / Math.Max(1, right - left + 32),
                                surface.CssHeight / Math.Max(1, bottom - top + 32)), HostingMinimumZoom, HostingMaximumZoom);
                            requested = new(scale, new VectorD(surface.CssWidth / 2 - (left + right) / 2 * scale, surface.CssHeight / 2 - (top + bottom) / 2 * scale), original.VisibleDocumentRegion);
                            break;
                        default: return HostingResult<PublicViewport>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT");
                    }
                    requested = PreserveVisibleDocumentRegion(original, requested);
                }
                catch (ArgumentException) { return HostingResult<PublicViewport>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT"); }
                if (requested == original || requested.Equals(original)) return HostingResult<PublicViewport>(OperationStatus.NoChange, _hostingState!.Viewport.Value.Value);
                cancellationToken.ThrowIfCancellationRequested();
                if (_renderer is null)
                {
                    var state = EditorState.CaptureSnapshot();
                    if (!EditorState.TryUpdate(state, CopyEditorStateWithViewport(state, requested))) return HostingResult<PublicViewport>(OperationStatus.Stale);
                }
            }
            if (_renderer is not null)
            {
                var result = await UpdateViewportCoreAsync(_ => requested, cancellationToken, intent is ViewportIntent.Pan, commandGateHeld: true).ConfigureAwait(false);
                if (!result.Succeeded) return HostingResult<PublicViewport>(OperationStatus.Unavailable, diagnostics: result.Diagnostics);
            }
            lock (_sync)
            {
                _hostingViewportGeneration = checked(_hostingViewportGeneration + 1);
                if (_hostingFrame is { } frame) _hostingFrame = frame with { ViewportGeneration = _hostingViewportGeneration };
                PublishHosting(DiagramNotificationKind.ViewportChanged);
                PruneHostingResources(); ScheduleHostingExpiry();
                return HostingResult<PublicViewport>(OperationStatus.Succeeded, _hostingState!.Viewport.Value.Value, OperationEffect.TransientChanged);
            }
        }, cancellationToken, () => Matches(expected));
    private static NativeViewport ZoomHostingViewport(NativeViewport current, double scale, QualifiedViewportAnchor? anchor)
    {
        if (!double.IsFinite(scale) || scale <= 0) throw new ArgumentOutOfRangeException(nameof(scale));
        scale = Math.Clamp(scale, HostingMinimumZoom, HostingMaximumZoom);
        // A request at the current scale (including either clamped limit) is an
        // exact no-op. Recomputing the same anchor can introduce floating-point
        // pan drift and incorrectly publish/render another viewport operation.
        if (scale == current.Zoom) return current;
        var point = anchor?.Point.Position ?? (current.VisibleDocumentRegion is not null
            ? new PointD(current.VisibleDocumentRegion.Value.Width * current.Zoom / 2, current.VisibleDocumentRegion.Value.Height * current.Zoom / 2) : new PointD(0, 0));
        var local = new PointD((point.X - current.Pan.X) / current.Zoom, (point.Y - current.Pan.Y) / current.Zoom);
        return new(scale, new VectorD(point.X - local.X * scale, point.Y - local.Y * scale), current.VisibleDocumentRegion);
    }
    private static bool HostingItemMatches(Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneItem item, TargetRef target) => target switch
    {
        TargetRef.Visual visual => item.Origin.VisualStateId == visual.Id && item.Origin.SemanticElementId == visual.OwnerId,
        TargetRef.SemanticElement element => item.Origin.SemanticElementId == element.Id,
        TargetRef.Relationship relationship => item.Origin.SemanticElementId == relationship.Id,
        TargetRef.SpatialRegion region => item.Origin.SemanticElementId == region.Id && item.SpatialRegion?.Id == region.Representation.RegionId,
        _ => false
    };
    ValueTask<Operation<MappedPoint>> IDiagramViewport.MapClientPointAsync(ClientPointRequest point, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(() =>
        {
            lock (_sync)
            {
                if (point.Surface.SessionId != _sessionIdentity || point.Surface.AttachmentId != _attachmentIdentity)
                    return ValueTask.FromResult(HostingResult<MappedPoint>(OperationStatus.Stale));
                if (CaptureHostingGeometryFrame() is not { } frame) return ValueTask.FromResult(HostingResult<MappedPoint>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE"));
                if (!ReferenceEquals(frame.Guard.Surface, point.Surface)) return ValueTask.FromResult(HostingResult<MappedPoint>(OperationStatus.Stale));
                return ValueTask.FromResult(HostingResult<MappedPoint>(OperationStatus.Succeeded, MapHostingPoint(frame, point)));
            }
        }, cancellationToken);
    ValueTask<Operation<AnchorSnapshot>> IDiagramViewport.GetAnchorAsync(AnchorRequest request, ViewGuard expected, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(() =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return ValueTask.FromResult(HostingResult<AnchorSnapshot>(OperationStatus.Stale));
                if (CaptureHostingGeometryFrame() is not { } frame) return ValueTask.FromResult(HostingResult<AnchorSnapshot>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE"));
                var anchor = ResolveHostingAnchor(frame, request);
                return ValueTask.FromResult(anchor.IsAvailable ? HostingResult<AnchorSnapshot>(OperationStatus.Succeeded, anchor.Value.Value) :
                    HostingResult<AnchorSnapshot>(OperationStatus.Unavailable, reason: anchor.Reason));
            }
        }, cancellationToken);
    ValueTask<Operation<Unit>> IDiagramViewport.FocusCanvasAsync(SurfaceLeaseId expectedSurface, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(async () =>
        {
            IDiagramSurfacePort? port;
            lock (_sync)
            {
                if (!CurrentLease(expectedSurface)) return HostingResult<Unit>(OperationStatus.Stale);
                port = _hostingSurface;
                if (port is null || _hostingMeasurement?.IsVisible != true) return HostingResult<Unit>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
            }
            await port.FocusAsync(cancellationToken).ConfigureAwait(false);
            return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.SurfaceChanged);
        }, cancellationToken);
}
