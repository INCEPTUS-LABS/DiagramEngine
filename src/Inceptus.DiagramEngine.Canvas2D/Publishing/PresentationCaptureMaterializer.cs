using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.Canvas2D.Publishing;

internal static class PresentationCaptureMaterializer
{
    // Export backends borrow this detached plan only for one call. It has no interaction cache,
    // session reference or mutable resource catalog, and is never installed in an editor.
    internal static EditingSessionPresentationCapture Materialize(PresentationCapture capture)
    {
        var viewport = capture.Viewport;
        var scene = new Canvas2DScene(capture.Document.DocumentId, capture.Document.Revision,
            capture.Data.Routing.LayoutAlgorithmId, capture.Data.Routing.RoutingAlgorithmId,
            Canvas2DSceneConfiguration.Default, [], viewport,
            new Matrix2D(viewport.Zoom, 0, 0, viewport.Zoom, viewport.Pan.X, viewport.Pan.Y),
            null, null, PropertyMap.Empty, PropertyMap.Empty, capture.Data.Items,
            presentationContext: capture.PresentationContext);
        return new(capture.Document, capture.PresentationContext, new(capture.View.Generation),
            capture.Data.Graph, capture.Data.Layout, capture.Data.Routing, scene);
    }
}
