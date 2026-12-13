using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

public sealed partial class Canvas2DInteractionController
{
    private bool TryPlanSpatialMove(
        PersistentGestureState gesture,
        EditingSessionState state,
        PointD finalPoint,
        out ICommand? command,
        out ImmutableArray<Diagnostic> diagnostics,
        out Canvas2DSpatialMoveEvaluation? evaluation)
    {
        command = null;
        diagnostics = [];
        evaluation = null;
        if (!_session.TryCaptureDocumentSnapshot(out var document) || document is null ||
            document.Revision != gesture.DocumentRevision ||
            state.CurrentScene?.SpatialPresentationPlan is not { } plan)
        {
            return Reject("The spatial edit no longer has a current Document and presentation plan.", out diagnostics);
        }

        evaluation = Canvas2DSpatialMoveEvaluator.Evaluate(state.CurrentScene!, document,
            SpatialMoveBodies(gesture.MoveTargets), finalPoint - gesture.StartDocumentPoint);
        if (!evaluation.Succeeded) return Reject(evaluation.Rejection!, out diagnostics);
        return Canvas2DSpatialMovePlanner.TryPlan(document, state.ActiveScopeId, evaluation, _spatialEditPlanners, out command, out diagnostics);
    }

    private static ImmutableArray<Canvas2DSpatialMoveBody> SpatialMoveBodies(ImmutableArray<MoveGestureTarget> targets) =>
        targets.Select(static target => new Canvas2DSpatialMoveBody(target.SceneObjectId, target.VisualStateId,
            target.OriginalBounds, target.IsPreviewOnly)).ToImmutableArray();

    private string SpatialMoveCursor(EditingSessionState state, ImmutableArray<MoveGestureTarget> targets, VectorD delta)
    {
        if (state.CurrentScene?.SpatialPresentationPlan is null) return "grabbing";
        return _session.TryCaptureDocumentSnapshot(out var document) && document is not null &&
            document.Revision == state.DocumentRevision && Canvas2DSpatialMoveEvaluator.Evaluate(
                state.CurrentScene, document, SpatialMoveBodies(targets), delta).Succeeded ? "grabbing" : "not-allowed";
    }

    private static bool Reject(string message, out ImmutableArray<Diagnostic> diagnostics)
    {
        diagnostics = [new Diagnostic("INCEPTUS.SPATIAL.MOVE.REJECTED", DiagnosticSeverity.Error, message)];
        return false;
    }
}
