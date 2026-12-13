using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Organizational.Profiles;

namespace Inceptus.DiagramEngine.Organizational.ContextMenus;

/// <summary>Organizational policy shared by native action discovery and transient profile requests.</summary>
public sealed class OrganizationalNativeActionPolicy : INativeActionPolicy, INativeProfileViewPolicy
{
    public bool CanSetExpanded(NativeActionContext context, ModelProfileElementViewStateKey target, bool expanded) =>
        target.ProfileId == OrganizationalModelProfile.Id && context.View is ProcessScopePresentationContext process &&
        OrganizationalPoolActions.CanSetExpanded(context.Document, process.ScopeId, target.SemanticElementId, context.ProfileVisibility);

    private static SemanticElementId? Target(NativeActionContext context) => context.Targets.Length == 1 ? context.Targets[0] switch
    { TargetRef.SemanticElement e => e.Id, TargetRef.SpatialRegion r => r.Id, _ => null } : null;

    public ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query)
    {
        if (context.View is not ProcessScopePresentationContext process || Target(context) is not { } target) return [];
        var actions = ImmutableArray.CreateBuilder<NativeActionDefinition>();
        if (CanSetExpanded(context, new(OrganizationalModelProfile.Id, target), true))
        {
            var collapsed = context.ProfileElements.IsCollapsed(OrganizationalModelProfile.Id, target);
            actions.Add(Definition(collapsed ? OrganizationalPoolActions.ExpandId.Value : OrganizationalPoolActions.CollapseId.Value,
                collapsed ? "Expand" : "Collapse", NativeActionEffect.View, 100));
        }
        AddMove(OrganizationalPoolActions.MoveUpId.Value, "Move up", OrganizationalPoolMoveDirection.Up, false, 200);
        AddMove(OrganizationalPoolActions.MoveDownId.Value, "Move down", OrganizationalPoolMoveDirection.Down, false, 300);
        AddMove(OrganizationalPoolActions.MoveLaneUpId.Value, "Move Lane Up", OrganizationalPoolMoveDirection.Up, true, 400);
        AddMove(OrganizationalPoolActions.MoveLaneDownId.Value, "Move Lane Down", OrganizationalPoolMoveDirection.Down, true, 500);
        return actions.ToImmutable();
        void AddMove(string id, string label, OrganizationalPoolMoveDirection direction, bool lane, int order)
        {
            if (OrganizationalPoolActions.CanMove(context.Document, process.ScopeId, target, direction, lane))
                actions.Add(Definition(id, label, NativeActionEffect.NativeEdit, order));
        }
    }
    private static string? SymbolKey(string id) =>
        id == OrganizationalPoolActions.ExpandId.Value ? "diagram:expand" :
        id == OrganizationalPoolActions.CollapseId.Value ? "diagram:collapse" :
        id == OrganizationalPoolActions.MoveUpId.Value || id == OrganizationalPoolActions.MoveLaneUpId.Value ? "diagram:move-up" :
        id == OrganizationalPoolActions.MoveDownId.Value || id == OrganizationalPoolActions.MoveLaneDownId.Value ? "diagram:move-down" : null;

    private static NativeActionDefinition Definition(string id, string label, NativeActionEffect effect, int order) =>
        new(new(id), "organizational", order, id, label, SymbolKey(id), true, true, null, effect, ArgumentSchema.Empty,
            NativeActionDependencies.Document | NativeActionDependencies.View);

    public NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action, ActionArguments arguments, IDocumentCreationIdentityProvider identities)
    {
        if (!arguments.Fields.IsEmpty || !Describe(context, new()).Any(d => d.Key == action) || Target(context) is not { } target)
            return new NativeActionPlanResult.Unavailable([]);
        if (action.ActionId == OrganizationalPoolActions.ExpandId.Value || action.ActionId == OrganizationalPoolActions.CollapseId.Value)
            return new NativeActionPlanResult.Ready(new NativeActionPlan.ProfileView(new(
                ImmutableDictionary<ModelProfileId, bool>.Empty,
                ImmutableDictionary<ModelProfileElementViewStateKey, bool>.Empty.Add(new(OrganizationalModelProfile.Id, target), action.ActionId == OrganizationalPoolActions.ExpandId.Value))));
        var direction = action.ActionId == OrganizationalPoolActions.MoveUpId.Value || action.ActionId == OrganizationalPoolActions.MoveLaneUpId.Value
            ? OrganizationalPoolMoveDirection.Up : OrganizationalPoolMoveDirection.Down;
        ICommand command = action.ActionId == OrganizationalPoolActions.MoveLaneUpId.Value || action.ActionId == OrganizationalPoolActions.MoveLaneDownId.Value
            ? new MoveOrganizationalLaneCommand(context.Document.DocumentId, context.Document.Revision, target, direction)
            : new MoveOrganizationalPoolCommand(context.Document.DocumentId, context.Document.Revision, target, direction);
        return new NativeActionPlanResult.Ready(new NativeActionPlan.Command(command));
    }
}
