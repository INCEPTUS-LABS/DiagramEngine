using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

/// <summary>Shared native plans for exact Scene parts. Planning never executes a command.</summary>
internal static class Canvas2DContextActionPlanner
{
    internal static ICommand? Route(DocumentSnapshot document, Canvas2DScene scene, Canvas2DConnectorRouteContextAction action)
    {
        if (!document.VisualModel.TryGetVisualState(action.TargetVisualStateId, out var visual) || visual is null) return null;
        var route = visual.Route;
        if (document.VisualModel.RoutingScopes is { } scopes)
        {
            var matches = scopes.SelectMany(s => s.Connectors)
                .Concat(document.VisualModel.DocumentRoutingStates.SelectMany(s => s.Connectors))
                .Where(r => r.VisualStateId == visual.Id).Take(2).ToArray();
            if (matches.Length != 1) return null;
            route = matches[0].RoutingType == ConnectorRoutingType.Manual ? matches[0].Path : [];
        }
        return action.TryResolveTargetRoute(scene, route, out var target)
            ? new UpdateConnectionRouteCommand(document.DocumentId, document.Revision, visual.Id, target) : null;
    }

    internal static ICommand? Anchor(DocumentSnapshot document, Canvas2DScene scene,
        IElementConnectorAnchorPolicyProvider policies, Canvas2DConnectorAnchorContextAction action,
        ConnectorAnchorRole? role, Func<ConnectorAnchorId> allocate)
    {
        if (!document.VisualModel.TryGetVisualState(action.TargetVisualStateId, out var visual) || visual is null ||
            !action.IsCurrent(scene, visual) || !document.SemanticModel.TryGetElement(visual.SemanticElementId, out var element) || element is null)
            return null;
        var policy = policies.Resolve(element.TypeId);
        return action.Kind switch
        {
            Canvas2DConnectorAnchorContextActionKind.AddAnchor when role is { } add && action.CanAdd(add) &&
                ElementConnectorAnchorPolicyEvaluator.CanAdd(policy, visual, action.Side, add) =>
                new AddConnectorAnchorCommand(document.DocumentId, document.Revision, visual.Id, allocate(), action.Side, add, action.InsertionIndex),
            Canvas2DConnectorAnchorContextActionKind.DeleteAnchor when role is null && action.CanDelete && action.AnchorId is { } id &&
                ElementConnectorAnchorPolicyEvaluator.CanRemove(policy, visual, id) && !ConnectorAnchorOccupancy.IsOccupied(document.VisualModel, id) =>
                new RemoveConnectorAnchorCommand(document.DocumentId, document.Revision, visual.Id, id),
            _ => null
        };
    }

    internal static ICommand? ResetNodeLabel(DocumentSnapshot document, Canvas2DScene scene, Canvas2DNodeLabelContextAction action) =>
        document.VisualModel.TryGetVisualState(action.TargetVisualStateId, out var visual) && visual is not null && action.IsCurrent(scene, visual)
            ? new UpdateNodeLabelVisualOverrideCommand(document.DocumentId, document.Revision, visual.Id, null) : null;
}
