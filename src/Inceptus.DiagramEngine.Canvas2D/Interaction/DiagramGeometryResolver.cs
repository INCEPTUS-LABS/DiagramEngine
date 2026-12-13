using Inceptus.DiagramEngine.Canvas2D.HitTesting;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Properties;
using GeometryGuard = Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

/// <summary>
/// Managed conversion of one coherent Scene and measured CSS surface into public native
/// targets. Surface lease acquisition and browser measurement remain the Stage 4 boundary.
/// </summary>
internal static class DiagramGeometryResolver
{
    internal static NativeActionGeometry Describe(Inceptus.DiagramEngine.Canvas2D.EditingSession.EditingSessionState state,
        DocumentSnapshot document, GeometryGuard geometry)
    {
        var scene = state.CurrentScene ?? throw new ArgumentException("Current Scene required.", nameof(state));
        Validate(document, scene, geometry);
        if (state.ProjectedGraph is null || state.LayoutResult is null || state.RoutingResult is null)
            throw new ArgumentException("Current derived artifacts required.", nameof(state));
        var targets = System.Collections.Immutable.ImmutableArray.CreateBuilder<NativeTargetGeometry>();
        foreach (var item in scene.Items.Where(i => (i.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) == 0 &&
            (Canvas2DNodeBodyMetadata.IsNodeBody(i) || i.Layer == Canvas2DSceneLayer.Connector ||
             i.Layer != Canvas2DSceneLayer.Label && Canvas2DSemanticSceneInteractionMetadata.IsInteractionCapable(i))))
        {
            if (Target(document, scene, item) is not { } target) continue;
            var origin = item.MapLocalToPresentation(new(0, 0));
            var x = item.MapLocalToPresentation(new(1, 0));
            var y = item.MapLocalToPresentation(new(0, 1));
            var map = new Matrix2D(x.X - origin.X, x.Y - origin.Y, y.X - origin.X, y.Y - origin.Y, origin.X, origin.Y);
            var native = item.MapPresentationToLocal(item.Bounds);
            var region = item.SpatialRegion is { } spatial ? new RegionRepresentationRef(scene.PresentationContext, spatial.Id) : null;
            targets.Add(new(target, item.Bounds, native, map, item.ProcessPlacement?.ScopeId ?? state.ActiveScopeId,
                region, item.Layer == Canvas2DSceneLayer.Connector ? [.. Canvas2DConnectorPathMetadata.Resolve(item).Select(item.Transform.TransformPoint)] : [],
                item.IsVisible, item.Clip is { } clip && !clip.Contains(item.Bounds), item.SpatialRegion?.Bounds, item.DerivedRegionMapping is not null));
        }
        return new(geometry, state.ProjectedGraph, state.LayoutResult, state.RoutingResult, targets.ToImmutable());
    }

    internal static MappedPoint Map(DocumentSnapshot document, Canvas2DScene scene, GeometryGuard geometry,
        PointD clientOrigin, SizeD cssSize, PointD clientPoint)
    {
        Validate(document, scene, geometry);
        if (cssSize.IsEmpty) throw new ArgumentOutOfRangeException(nameof(cssSize), "Coordinate mapping requires a nonzero measured surface.");
        var surface = new PointD(clientPoint.X - clientOrigin.X, clientPoint.Y - clientOrigin.Y);
        var position = Canvas2DRenderer.ConvertCssToDocument(scene, surface);
        var clipped = !new RectD(0, 0, cssSize.Width, cssSize.Height).Contains(surface);
        ScopePoint? scope = null;
        if (scene.PresentationContext is ProcessScopePresentationContext process)
        {
            if (Canvas2DPlacementEvaluator.TryResolvePlacementTarget(scene, process.ScopeId, position, out var local, out var targetScope, out var region))
                scope = new(local, targetScope, region is null ? null : new(scene.PresentationContext, region.Id), geometry);
        }
        else if (scene.PresentationPlan is { } plan)
        {
            var matches = plan.ScopePlacements.Where(p => p.BoundaryVisualStateId is { } id && document.VisualModel.TryGetVisualState(id, out var visual) &&
                visual is not null && new RectD(visual.Position.X, visual.Position.Y, visual.Size.Width, visual.Size.Height).Contains(position)).Take(2).ToArray();
            if (matches.Length == 1) scope = new(matches[0].MapViewToLocal(position), matches[0].ScopeId, null, geometry);
        }
        return new(new(surface, geometry.Surface, geometry.MeasurementGeneration), new(position, geometry.View), scope, geometry, clipped);
    }

    internal static (TargetRef Target, PresentationPartRef? Part) ResolveHit(DocumentSnapshot document, Canvas2DScene scene,
        GeometryGuard geometry, PointD documentPoint)
    {
        Validate(document, scene, geometry);
        var hit = new Canvas2DSceneHitTestService().HitTest(scene, documentPoint);
        if (hit is null) return (new TargetRef.Background(geometry.View), null);
        var item = scene.Items.Single(i => i.Id == hit.SceneObjectId);
        var target = Target(document, scene, item);
        if (target is null) return (new TargetRef.Background(geometry.View), null);
        var kind = item.Layer == Canvas2DSceneLayer.Label ? PresentationPartKind.Label :
            target is TargetRef.SpatialRegion ? PresentationPartKind.RegionHeader : PresentationPartKind.Body;
        int? index = null;
        Inceptus.DiagramEngine.Contracts.Primitives.ConnectorAnchorId? anchor = null;
        if (item.Metadata.TryGetValue(Canvas2DConnectorAnchorMetadata.AnchorId, out var anchorId) && anchorId.Kind == PropertyValueKind.Text)
        { kind = PresentationPartKind.ConnectorAnchor; anchor = new(anchorId.TextValue); }
        if (item.Metadata.TryGetValue(Canvas2DRouteGestureMetadata.BendIndex, out var bend) && bend.Kind == PropertyValueKind.Integer && bend.IntegerValue is >= 0 and <= int.MaxValue)
        { kind = PresentationPartKind.RoutePoint; index = (int)bend.IntegerValue; }
        else if (item.Layer == Canvas2DSceneLayer.Connector && Canvas2DConnectorPathMetadata.Resolve(item) is { Length: >= 2 } path)
        {
            kind = PresentationPartKind.RouteSegment;
            index = Canvas2DConnectorPathGeometry.FindNearest(path.Select(item.Transform.TransformPoint).ToArray(), documentPoint).SegmentIndex;
        }
        return (target, new(target, kind, geometry, index, anchor, documentPoint, item.Id));
    }

    internal static TargetRef? Target(DocumentSnapshot document, Canvas2DScene scene, Canvas2DSceneItem item)
    {
        var origin = item.Origin;
        if (origin.VisualStateId is { } visual && document.VisualModel.TryGetVisualState(visual, out var state) && state is not null && state.SemanticElementId == origin.SemanticElementId)
            return new TargetRef.Visual(visual, state.SemanticElementId, document.SemanticModel.TryGetRelationship(state.SemanticElementId, out _) ? SemanticOwnerKind.Relationship : SemanticOwnerKind.Element);
        if (origin.SemanticElementId is not { } semantic) return null;
        if (document.SemanticModel.TryGetRelationship(semantic, out _)) return new TargetRef.Relationship(semantic);
        if (!document.SemanticModel.TryGetElement(semantic, out _)) return null;
        return item.SpatialRegion is { } region && region.ContainerSemanticElementId == semantic
            ? new TargetRef.SpatialRegion(semantic, new(scene.PresentationContext, region.Id)) : new TargetRef.SemanticElement(semantic);
    }

    internal static Availability<AnchorSnapshot> Anchor(DocumentSnapshot document, Canvas2DScene scene, GeometryGuard geometry,
        PointD clientOrigin, SizeD cssSize, AnchorRequest request)
    {
        Validate(document, scene, geometry);
        if (cssSize.IsEmpty) return Availability<AnchorSnapshot>.Unavailable("SurfaceZeroSize");
        if (!Enum.IsDefined(request.Preference)) return Availability<AnchorSnapshot>.Unavailable("InvalidPreference");
        if (request.Preference == AnchorPreference.ActualHit && (request.ActualPart is not { } part || part.Target != request.Target || !SameGeometry(part.Geometry, geometry)))
            return Availability<AnchorSnapshot>.Unavailable("PartStale");
        var preference = request.Preference == AnchorPreference.ActualHit ? request.ActualPart!.Kind switch
        {
            PresentationPartKind.Label => AnchorPreference.Label,
            PresentationPartKind.RegionHeader => AnchorPreference.RegionHeader,
            PresentationPartKind.Body => AnchorPreference.Body,
            _ => AnchorPreference.ActualHit
        } : request.Preference;
        var candidates = scene.Items.Where(item => item.IsVisible && Matches(Target(document, scene, item), request.Target))
            .Where(item => request.Preference != AnchorPreference.ActualHit || request.ActualPart!.SourceItem is null || item.Id == request.ActualPart.SourceItem)
            .Where(item => preference switch
            {
                AnchorPreference.Label => item.Layer == Canvas2DSceneLayer.Label,
                AnchorPreference.RouteMidpoint => Canvas2DSceneBuilder.IsCanonicalConnector(item),
                AnchorPreference.Body => Canvas2DNodeBodyMetadata.IsNodeBody(item) || item.Layer == Canvas2DSceneLayer.Connector,
                AnchorPreference.RegionHeader => Canvas2DSemanticSceneInteractionMetadata.IsInteractionCapable(item),
                _ => request.ActualPart!.Kind == PresentationPartKind.RouteSegment ? item.Layer == Canvas2DSceneLayer.Connector :
                    request.ActualPart.Kind == PresentationPartKind.RoutePoint ? item.Metadata.TryGetValue(Canvas2DRouteGestureMetadata.BendIndex, out var bend) && bend.Kind == PropertyValueKind.Integer && bend.IntegerValue == request.ActualPart.Index :
                    request.ActualPart.AnchorId is { } anchor && item.Metadata.TryGetValue(Canvas2DConnectorAnchorMetadata.AnchorId, out var value) && value.Kind == PropertyValueKind.Text && value.TextValue == anchor.Value
            }).Take(2).ToArray();
        if (candidates.Length != 1) return Availability<AnchorSnapshot>.Unavailable(candidates.Length == 0 ? "PartUnavailable" : "TargetAmbiguous");
        var selected = candidates[0];
        var position = new PointD(selected.Bounds.X + selected.Bounds.Width / 2, selected.Bounds.Y + selected.Bounds.Height / 2);
        if (request.Preference == AnchorPreference.ActualHit && request.ActualPart!.DocumentPosition is { } actual) position = actual;
        if (preference == AnchorPreference.RouteMidpoint)
        {
            var path = Canvas2DConnectorPathMetadata.Resolve(selected).Select(selected.Transform.TransformPoint).ToArray();
            if (path.Length < 2) return Availability<AnchorSnapshot>.Unavailable("PartUnavailable");
            var lengths = path.Zip(path.Skip(1), (a, b) => Math.Sqrt(Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2))).ToArray();
            var remaining = lengths.Sum() / 2;
            for (var i = 0; i < lengths.Length; i++)
            {
                if (remaining > lengths[i]) { remaining -= lengths[i]; continue; }
                var fraction = lengths[i] == 0 ? 0 : remaining / lengths[i];
                position = new(path[i].X + (path[i + 1].X - path[i].X) * fraction, path[i].Y + (path[i + 1].Y - path[i].Y) * fraction);
                break;
            }
        }
        var surface = scene.ViewportTransform.TransformPoint(position);
        var clipped = selected.Clip is { } clip && !clip.Contains(selected.Bounds) || !new RectD(0, 0, cssSize.Width, cssSize.Height).Contains(surface);
        return Availability<AnchorSnapshot>.Available(new(request.Target, selected.Bounds, position,
            new(surface, geometry.Surface, geometry.MeasurementGeneration), new(surface.X + clientOrigin.X, surface.Y + clientOrigin.Y), clipped, geometry));
    }
    private static bool Matches(TargetRef? actual, TargetRef requested) => actual == requested || requested switch
    {
        TargetRef.SemanticElement e => actual is TargetRef.Visual { OwnerKind: SemanticOwnerKind.Element } v && v.OwnerId == e.Id || actual is TargetRef.SpatialRegion r && r.Id == e.Id,
        TargetRef.Relationship r => actual is TargetRef.Visual { OwnerKind: SemanticOwnerKind.Relationship } v && v.OwnerId == r.Id,
        _ => false
    };
    private static bool SameGeometry(GeometryGuard a, GeometryGuard b) => ReferenceEquals(a.Surface, b.Surface) && a.View.Document.AttachmentId == b.View.Document.AttachmentId &&
        a.View.Document.Revision == b.View.Document.Revision && a.View.Generation == b.View.Generation && a.ContentGeneration == b.ContentGeneration &&
        a.ViewportGeneration == b.ViewportGeneration && a.MeasurementGeneration == b.MeasurementGeneration;
    private static void Validate(DocumentSnapshot document, Canvas2DScene scene, GeometryGuard geometry)
    {
        if (document.DocumentId != scene.DocumentId || document.Revision != scene.SourceRevision || geometry.View.Document.DocumentId != document.DocumentId ||
            geometry.View.Document.Revision != document.Revision || geometry.View.Context != scene.PresentationContext)
            throw new ArgumentException("Public geometry requires one coherent native document and presentation.");
    }
}
