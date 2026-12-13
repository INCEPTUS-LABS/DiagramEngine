using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Visuals;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Bpmn.Arrangement;

/// <summary>Aligns explicit ordered native targets using current immutable presentation geometry.</summary>
public static class BpmnAlignmentPlanner
{
    public static MoveVisualStatesCommand? Plan(DocumentSnapshot document, ImmutableArray<NativeTargetGeometry> orderedTargets, bool horizontal)
    {
        ArgumentNullException.ThrowIfNull(document);
        if (orderedTargets.IsDefaultOrEmpty || orderedTargets.Length < 2) return null;
        var moves = new List<VisualStateMove>();
        var reference = orderedTargets[0].Bounds;
        foreach (var target in orderedTargets)
        {
            if (target.Target is not TargetRef.Visual exact || target.IsDerived || !target.IsVisible || target.IsClipped ||
                !document.VisualModel.TryGetVisualState(exact.Id, out var visual) || visual is null || visual.SemanticElementId != exact.OwnerId ||
                visual.BoundaryAttachment is not null || !document.SemanticModel.TryGetElement(visual.SemanticElementId, out var element) || element is null ||
                !BpmnGridPolicy.Supports(element.TypeId) || !target.LocalToDocument.TryInvert(out var inverse)) return null;
            var bounds = target.Bounds;
            var position = horizontal ? new PointD(bounds.X, reference.Y + (reference.Height - bounds.Height) / 2) :
                new PointD(reference.X + (reference.Width - bounds.Width) / 2, bounds.Y);
            if (position == bounds.TopLeft) continue;
            var displayed = new RectD(position.X, position.Y, bounds.Width, bounds.Height);
            var local = inverse.TransformPoint(position);
            if (!DocumentGeometryBoundary.Contains(new RectD(local.X, local.Y, bounds.Width, bounds.Height)) ||
                target.RegionBounds is { } region && !region.Contains(displayed)) return null;
            position = horizontal ? new PointD(visual.Position.X, local.Y) : new PointD(local.X, visual.Position.Y);
            if (position != visual.Position) moves.Add(new(exact.Id, position, VisualPlacementMode.Pinned));
        }
        return moves.Count == 0 ? null : new(document.DocumentId, document.Revision, moves);
    }
}
