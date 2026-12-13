using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

internal static class Canvas2DNativeGeometryEditPlanner
{
    private static NativeActionPlanResult.Rejected Reject(string message) => new(
        [new("DIAGRAM_GEOMETRY_EDIT_INVALID", Inceptus.DiagramEngine.Contracts.Diagnostics.DiagnosticSeverity.Error, DiagnosticPhase.Planning, message)]);
    private static NativeActionPlanResult.Ready Ready(ICommand? command) => new(command is null ? new NativeActionPlan.NoChange() : new NativeActionPlan.Command(command));
    private static Canvas2DSceneItem? Body(EditingSessionState state, VisualStateId visual, string capability)
    {
        var matches = state.CurrentScene?.Items.Where(i => i.IsVisible && i.Origin.VisualStateId == visual &&
            Canvas2DNodeBodyMetadata.IsNodeBody(i) && i.DerivedRegionMapping is null &&
            (i.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) == 0 &&
            i.Metadata.TryGetValue(capability, out var value) && value.Kind == PropertyValueKind.Boolean && value.BooleanValue).Take(2).ToArray();
        return matches?.Length == 1 ? matches[0] : null;
    }

    internal static NativeActionPlanResult Move(DocumentSnapshot document, EditingSessionState state, ImmutableArray<VisualStateMove> moves,
        Canvas2DSpatialEditPlannerCatalog spatialEdits)
    {
        if (moves.IsDefaultOrEmpty || moves.Select(m => m.VisualStateId).Distinct().Count() != moves.Length ||
            state.CurrentScene is not { } scene || scene.SourceRevision != document.Revision || scene.DocumentId != document.DocumentId)
            return Reject("Movement requires exact distinct targets and a current Scene.");
        var bodies = new List<Canvas2DSceneItem>();
        var deltas = new List<VectorD>();
        foreach (var move in moves)
        {
            if (move.RequestedPlacementMode != VisualPlacementMode.Pinned ||
                Body(state, move.VisualStateId, Canvas2DMoveGestureMetadata.MoveCapable) is not { } body ||
                !document.VisualModel.TryGetVisualState(move.VisualStateId, out var visual) || visual is null)
                return Reject("The target is not an unambiguous movable native body.");
            var displayed = body.MapLocalToPresentation(move.TargetPosition);
            if (visual.BoundaryAttachment is not null)
            {
                if (moves.Length != 1 || !Canvas2DInteractionController.TryResolveBoundaryAttachmentContext(state, body, out _, out var owner) || owner is null)
                    return Reject("An attached boundary move requires one exact attachment and owner.");
                var ownerBounds = owner.MapPresentationToLocal(owner.Bounds);
                if (!BoundaryAttachmentPlacement.TryProjectToBoundary(ownerBounds,
                    new(move.TargetPosition.X + visual.Size.Width / 2, move.TargetPosition.Y + visual.Size.Height / 2), visual.Size, out var attachment) || attachment is null)
                    return Reject("The boundary attachment cannot be projected onto its current owner.");
                return Ready(new UpdateBoundaryAttachmentCommand(document.DocumentId, document.Revision, visual.Id, attachment, ownerBounds));
            }
            var bounds = new RectD(move.TargetPosition.X, move.TargetPosition.Y, body.Bounds.Width, body.Bounds.Height);
            if (!DocumentGeometryBoundary.Contains(Canvas2DInteractionController.ResolveMoveBoundaryBounds(bounds, visual)))
                return Reject("The complete moved node and its manual label must remain inside the Document boundary.");
            bodies.Add(body);
            deltas.Add(displayed - body.Bounds.TopLeft);
        }
        if (scene.SpatialPresentationPlan is not null)
        {
            if (deltas.Any(d => d != deltas[0])) return Reject("A spatial group move requires one common presentation translation.");
            var dependents = Canvas2DInteractionController.ResolveAttachedDependentTargets(state, bodies).Where(i => !bodies.Contains(i));
            var moving = bodies.Select(b => new Canvas2DSpatialMoveBody(b.Id, b.Origin.VisualStateId!, b.Bounds, false))
                .Concat(dependents.Select(b => new Canvas2DSpatialMoveBody(b.Id, b.Origin.VisualStateId!, b.Bounds, true))).ToImmutableArray();
            var evaluation = Canvas2DSpatialMoveEvaluator.Evaluate(scene, document, moving, deltas[0]);
            if (evaluation.Translation != deltas[0]) return Reject("The requested translation exceeds the spatial movement boundary.");
            if (!Canvas2DSpatialMovePlanner.TryPlan(document, state.ActiveScopeId, evaluation, spatialEdits, out var planned, out var diagnostics))
                return new NativeActionPlanResult.Rejected([.. diagnostics.Select(d => new OperationDiagnostic(d.Code, d.Severity, DiagnosticPhase.Planning, d.Message))]);
            return Ready(planned);
        }
        return Ready(new MoveVisualStatesCommand(document.DocumentId, document.Revision, moves));
    }

    internal static NativeActionPlanResult Resize(DocumentSnapshot document, EditingSessionState state, VisualStateId visualId, RectD bounds)
    {
        if (state.CurrentScene?.SourceRevision != document.Revision || state.CurrentScene.DocumentId != document.DocumentId ||
            Body(state, visualId, Canvas2DResizeGestureMetadata.ResizeCapable) is not { } body ||
            !document.VisualModel.TryGetVisualState(visualId, out var visual) || visual is null || visual.BoundaryAttachment is not null ||
            bounds.Width < Canvas2DInteractionController.MinimumVisualExtent || bounds.Height < Canvas2DInteractionController.MinimumVisualExtent ||
            !DocumentGeometryBoundary.Contains(Canvas2DInteractionController.ResolveMoveBoundaryBounds(bounds, visual)))
            return Reject("The exact body is not resizable within the native document boundary.");
        var displayed = body.MapLocalToPresentation(bounds.TopLeft);
        if (body.SpatialRegion is { } region && !region.Bounds.Contains(new RectD(displayed.X, displayed.Y, bounds.Width, bounds.Height)))
            return Reject("The resized body must fit inside its exact spatial region.");
        return Ready(new ResizeVisualStateCommand(document.DocumentId, document.Revision, visualId, bounds, VisualPlacementMode.Pinned));
    }

    internal static NativeActionPlanResult Label(DocumentSnapshot document, EditingSessionState state, EditIntent.SetLabelPlacement edit)
    {
        if (state.CurrentScene is not { } scene || scene.SourceRevision != document.Revision || scene.DocumentId != document.DocumentId ||
            !document.VisualModel.TryGetVisualState(edit.Visual, out var visual) || visual is null)
            return Reject("Label editing requires one current native visual.");
        var connector = edit.Placement is LabelPlacement.Connector;
        if (connector != document.SemanticModel.TryGetRelationship(visual.SemanticElementId, out _))
            return Reject("The label placement kind does not match the native owner.");
        // Clearing an authored connector placement remains meaningful when its text is
        // empty. The visible native connector supplies the exact owner; no glyph or
        // invented label geometry is required for this reset.
        if (edit.Placement is LabelPlacement.Connector { Placement: null } &&
            ConnectorLabelPlacement.TryRead(visual.Properties, out var savedPlacement) && savedPlacement is not null &&
            scene.Items.Count(i => i.IsVisible && i.Layer == Canvas2DSceneLayer.Connector &&
                i.Origin.VisualStateId == visual.Id && i.Origin.SemanticElementId == visual.SemanticElementId &&
                i.Origin.ProjectedObjectId is { } projected && i.Id == Canvas2DSceneObjectIdentity.ForProjected(projected, "connector") &&
                (i.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) == 0) == 1)
            return Ready(new MoveLabelCommand(document.DocumentId, document.Revision, visual.Id, null));
        var capability = connector ? Canvas2DLabelGestureMetadata.LabelMoveCapable : Canvas2DNodeLabelGestureMetadata.InteractionCapable;
        var labels = scene.Items.Where(i => i.IsVisible && i.Layer == Canvas2DSceneLayer.Label && i.Origin.VisualStateId == edit.Visual &&
            (i.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) == 0 &&
            i.Metadata.TryGetValue(capability, out var value) && value.Kind == PropertyValueKind.Boolean && value.BooleanValue).Take(2).ToArray();
        if (labels.Length != 1) return Reject("The exact owner has no unambiguous editable label.");
        if (edit.Placement is LabelPlacement.Connector route) return Ready(new MoveLabelCommand(document.DocumentId, document.Revision, visual.Id, route.Placement));
        if (edit.Placement is not LabelPlacement.Node node) return Reject("The label placement is unsupported.");
        var bodies = scene.Items.Where(i => i.Origin.VisualStateId == visual.Id && Canvas2DNodeBodyMetadata.IsNodeBody(i)).Take(2).ToArray();
        if (bodies.Length != 1 || node.Override is { } manual &&
            !DocumentGeometryBoundary.Contains(manual.ResolveBounds(bodies[0].MapPresentationToLocal(bodies[0].Bounds))))
            return Reject("The manual label must remain inside the native document boundary.");
        return Ready(new UpdateNodeLabelVisualOverrideCommand(document.DocumentId, document.Revision, visual.Id, node.Override));
    }
}
