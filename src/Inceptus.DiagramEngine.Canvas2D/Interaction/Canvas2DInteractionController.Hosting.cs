using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.EditorState;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

public sealed partial class Canvas2DInteractionController
{
    // Admission reuses the same managed hit and handle policies as the actual pointer press.
    internal bool CanBeginHostingIntent(InteractionIntent intent, PointD css, ImmutableArray<TargetRef> selection)
    {
        var state = _session.CaptureState();
        if (!state.IsEditingInteractionEnabled || state.CurrentScene is not { } scene ||
            !TryConvertPoint(state, css, out var point, out _)) return false;
        var hit = _hitTestService.HitTest(scene, point);
        if (hit is null) return false;
        var item = scene.Items.Single(i => i.Id == hit.SceneObjectId);
        if (intent.Kind == Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.Connect &&
            ConnectionToolState.GetPendingSource(state.EditorState) is not null)
            return Canvas2DNodeBodyMetadata.IsNodeBody(item) || IsConnectorAnchorHandle(item);
        if (!intent.Targets.Any(t => t switch
        {
            TargetRef.Visual v => item.Origin.VisualStateId == v.Id && item.Origin.SemanticElementId == v.OwnerId,
            TargetRef.SemanticElement s => item.Origin.SemanticElementId == s.Id,
            TargetRef.Relationship r => item.Origin.SemanticElementId == r.Id,
            TargetRef.SpatialRegion r => item.Origin.SemanticElementId == r.Id && item.SpatialRegion?.Id == r.Representation.RegionId,
            _ => false
        })) return false;
        return intent.Kind switch
        {
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.Move => Canvas2DNodeBodyMetadata.IsNodeBody(item) && HasBooleanMetadata(item, Canvas2DMoveGestureMetadata.MoveCapable) &&
                (intent.Targets.Length == 1 || selection.SequenceEqual(intent.Targets)),
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.Resize => TryResolveResizeTarget(scene, state.EditorState, item, out _, out _) || AcquireSpatialResize(state, css, point, hit) is not null,
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.MoveLabel => TryResolveLabelTarget(scene, state.EditorState, item, out _, out _) ||
                TryResolveNodeLabelTarget(scene, state.EditorState, item, out _, out _, out _, out var move, out _) && move == Canvas2DNodeLabelGestureOperation.Move,
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.ResizeLabel => TryResolveNodeLabelTarget(scene, state.EditorState, item, out _, out _, out _, out var resize, out _) && resize != Canvas2DNodeLabelGestureOperation.Move,
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.EditRoute => TryResolveRouteTarget(scene, state.EditorState, item, out _, out _),
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.Reconnect => IsConnectorEndpointHandle(item),
            Inceptus.DiagramEngine.Contracts.Hosting.InteractionKind.Connect => IsConnectorAnchorHandle(item) || ConnectionToolState.GetSelection(state.EditorState) is not null,
            _ => false
        };
    }
}
