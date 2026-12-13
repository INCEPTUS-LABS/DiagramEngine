using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.HitTesting;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

/// <summary>Generic exact-part actions reuse the same managed eligibility and native planners as pointer editing.</summary>
internal sealed class SessionGeometryActionPolicy(EditingSession session) : INativeActionPolicy
{
    private const NativeActionDependencies Dependencies = NativeActionDependencies.Document | NativeActionDependencies.View |
        NativeActionDependencies.Geometry | NativeActionDependencies.Selection;

    private (Canvas2DConnectorRouteContextAction? Route, Canvas2DConnectorAnchorContextAction? Anchor, Canvas2DNodeLabelContextAction? Label)
        Resolve(NativeActionContext context)
    {
        var state = session.CaptureState();
        if (state.CurrentScene is not { } scene || scene.SourceRevision != context.Document.Revision || scene.DocumentId != context.Document.DocumentId ||
            context.ActualPart is not { SourceItem: { } source, DocumentPosition: { } position } part ||
            !context.Targets.Contains(part.Target) || !context.OrderedSelection.Contains(part.Target) ||
            scene.Items.SingleOrDefault(i => i.Id == source) is not { } item || DiagramGeometryResolver.Target(context.Document, scene, item) != part.Target)
            return default;
        var hit = new Canvas2DSceneHitTestResult(item, position);
        return (Canvas2DInteractionController.ResolveConnectorRouteContextAction(session, scene, hit),
            Canvas2DInteractionController.ResolveConnectorAnchorContextAction(session, state, hit),
            Canvas2DInteractionController.ResolveNodeLabelContextAction(scene, hit));
    }

    public ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query)
    {
        var resolved = Resolve(context);
        var result = ImmutableArray.CreateBuilder<NativeActionDefinition>();
        if (resolved.Route is { } route) result.Add(Define(route.Kind == Canvas2DConnectorRouteContextActionKind.AddPoint ? "diagram:add-route-point" : "diagram:delete-route-point",
            route.Kind == Canvas2DConnectorRouteContextActionKind.AddPoint ? "Add route point" : "Delete route point"));
        if (resolved.Anchor is { } anchor)
        {
            if (anchor.Kind == Canvas2DConnectorAnchorContextActionKind.DeleteAnchor)
                result.Add(Define("diagram:delete-anchor", "Delete connector anchor", anchor.CanDelete));
            else
                foreach (var role in Enum.GetValues<ConnectorAnchorRole>())
                    if (anchor.CanAdd(role)) result.Add(Define("diagram:add-anchor", "Add " + role + " anchor", variant: role.ToString()));
        }
        if (resolved.Label is not null) result.Add(Define("diagram:reset-node-label", "Reset label position and size"));
        if (ResetConnectorLabel(context) is not null) result.Add(Define("diagram:reset-connector-label", "Reset label position"));
        return result.ToImmutable();
    }

    private ICommand? ResetConnectorLabel(NativeActionContext context)
    {
        if (context.Targets is not [TargetRef.Visual target] || !context.OrderedSelection.Contains(target) ||
            !context.Document.VisualModel.TryGetVisualState(target.Id, out var visual) || visual is null ||
            visual.SemanticElementId != target.OwnerId || !context.Document.SemanticModel.TryGetRelationship(target.OwnerId, out _) ||
            !ConnectorLabelPlacement.TryRead(visual.Properties, out var placement) || placement is null)
            return null;
        var state = session.CaptureState();
        return Canvas2DNativeGeometryEditPlanner.Label(context.Document, state,
            new EditIntent.SetLabelPlacement(target.Id, new LabelPlacement.Connector(null))) is
            NativeActionPlanResult.Ready { Plan: NativeActionPlan.Command command } ? command.Value : null;
    }

    private static NativeActionDefinition Define(string id, string label, bool available = true, string? variant = null) =>
        new(new(id, variant), "geometry", 0, id, label, null, true, available, available ? null : "PART_UNAVAILABLE",
            NativeActionEffect.NativeEdit, ArgumentSchema.Empty, Dependencies);

    public NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action, ActionArguments arguments, IDocumentCreationIdentityProvider identities)
    {
        if (!arguments.Fields.IsEmpty || !Describe(context, new()).Any(d => d.Key == action && d.Available))
            return new NativeActionPlanResult.Unavailable([]);
        var resolved = Resolve(context);
        var scene = session.CaptureState().CurrentScene!;
        ICommand? command = action.ActionId switch
        {
            "diagram:add-route-point" or "diagram:delete-route-point" when resolved.Route is { } route =>
                Canvas2DContextActionPlanner.Route(context.Document, scene, route),
            "diagram:add-anchor" when resolved.Anchor is { } anchor && Enum.TryParse<ConnectorAnchorRole>(action.VariantKey, out var role) =>
                Canvas2DContextActionPlanner.Anchor(context.Document, scene, session.ConnectorAnchorPolicyProvider, anchor, role, identities.CreateConnectorAnchorId),
            "diagram:delete-anchor" when resolved.Anchor is { } anchor =>
                Canvas2DContextActionPlanner.Anchor(context.Document, scene, session.ConnectorAnchorPolicyProvider, anchor, null, identities.CreateConnectorAnchorId),
            "diagram:reset-node-label" when resolved.Label is { } label => Canvas2DContextActionPlanner.ResetNodeLabel(context.Document, scene, label),
            "diagram:reset-connector-label" => ResetConnectorLabel(context),
            _ => null
        };
        return command is null ? new NativeActionPlanResult.Unavailable([]) : new NativeActionPlanResult.Ready(new NativeActionPlan.Command(command));
    }
}
