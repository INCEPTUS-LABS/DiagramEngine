using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Toolbox;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

/// <summary>Plans one native creation from a fresh managed evaluation, without executing it.</summary>
internal static class Canvas2DPlacementPlanner
{
    internal static ToolboxPlacementPlanResult Plan(Canvas2DPlacementEvaluation evaluation,
        ToolboxPlacementRegistration registration, Canvas2DSpatialEditPlannerCatalog spatialEdits)
    {
        if (!evaluation.IsAllowed) return ToolboxPlacementPlanResult.Failure(evaluation.Diagnostics.IsEmpty
            ? [new("TOOLBOX_PLACEMENT_BLOCKED", DiagnosticSeverity.Error, "The placement is not eligible.")]
            : evaluation.Diagnostics);
        try
        {
            var planned = registration.CommandFactory.CreatePlan(evaluation.Request);
            if (planned is null) return Failure("The registered Toolbox placement factory returned no Command plan result.");
            if (!planned.Succeeded || planned.Plan is not { } plan) return planned;
            if (evaluation.Region is not { } region) return planned;
            var spatial = spatialEdits.Plan(new Canvas2DSpatialEditRequest(evaluation.Request.Document,
                evaluation.Request.TargetScopeId, Canvas2DSpatialEditKind.Creation, plan.Command, plan.CreatedSemanticElementId, region));
            if (!spatial.Succeeded) return ToolboxPlacementPlanResult.Failure(spatial.Diagnostics);
            return ToolboxPlacementPlanResult.Success(new(spatial.Command!, plan.CreatedSemanticElementId, plan.CreatedVisualStateId), planned.Diagnostics);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        { return Failure("The registered Toolbox placement policy could not create a Command plan."); }
        ToolboxPlacementPlanResult Failure(string message) => ToolboxPlacementPlanResult.Failure(
            [new("TOOLBOX_PLACEMENT_FACTORY_FAILED", DiagnosticSeverity.Error, message, evaluation.Request.ToolboxItemId.Value)]);
    }
}
