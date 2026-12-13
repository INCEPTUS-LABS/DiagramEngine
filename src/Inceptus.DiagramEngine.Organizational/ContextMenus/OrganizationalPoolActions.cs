using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.ContextMenus;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Organizational.Spatial;

namespace Inceptus.DiagramEngine.Organizational.ContextMenus;

public static class OrganizationalPoolActions
{
    public static SemanticSceneViewActionId ExpandId { get; } =
        new("inceptus:organizational/scene-view-action/expand-pool");

    public static SemanticSceneViewActionId CollapseId { get; } =
        new("inceptus:organizational/scene-view-action/collapse-pool");

    public static SemanticSceneCommandActionId MoveUpId { get; } =
        new("inceptus:organizational/scene-command-action/move-pool-up");

    public static SemanticSceneCommandActionId MoveDownId { get; } =
        new("inceptus:organizational/scene-command-action/move-pool-down");

    public static SemanticSceneCommandActionId MoveLaneUpId { get; } =
        new("inceptus:organizational/scene-command-action/move-lane-up");

    public static SemanticSceneCommandActionId MoveLaneDownId { get; } =
        new("inceptus:organizational/scene-command-action/move-lane-down");

    public static SemanticSceneViewActionDefinition Expand { get; } = new(
        ExpandId,
        "Expand",
        request => new SemanticSceneViewActionPlan(
            OrganizationalModelProfile.Id,
            request.TargetSemanticElementId,
            isCollapsed: false),
        order: 100,
        applicability: request => ViewActionIsApplicable(
            request,
            isCurrentlyCollapsed: true));

    public static SemanticSceneViewActionDefinition Collapse { get; } = new(
        CollapseId,
        "Collapse",
        request => new SemanticSceneViewActionPlan(
            OrganizationalModelProfile.Id,
            request.TargetSemanticElementId,
            isCollapsed: true),
        order: 100,
        applicability: request => ViewActionIsApplicable(
            request,
            isCurrentlyCollapsed: false));

    public static SemanticSceneCommandActionDefinition MoveUp { get; } =
        CreateMoveAction(
            MoveUpId,
            "Move up",
            OrganizationalPoolMoveDirection.Up,
            order: 200);

    public static SemanticSceneCommandActionDefinition MoveDown { get; } =
        CreateMoveAction(
            MoveDownId,
            "Move down",
            OrganizationalPoolMoveDirection.Down,
            order: 300);

    public static ImmutableArray<SemanticSceneViewActionDefinition> ViewDefinitions
    { get; } = [Expand, Collapse];

    public static ImmutableArray<SemanticSceneCommandActionDefinition> CommandDefinitions
    { get; } = [MoveUp, MoveDown,
        CreateMoveAction(MoveLaneUpId, "Move Lane Up", OrganizationalPoolMoveDirection.Up, 400, laneOnly: true),
        CreateMoveAction(MoveLaneDownId, "Move Lane Down", OrganizationalPoolMoveDirection.Down, 500, laneOnly: true)];

    private static SemanticSceneCommandActionDefinition CreateMoveAction(
        SemanticSceneCommandActionId id,
        string displayName,
        OrganizationalPoolMoveDirection direction,
        int order,
        bool laneOnly = false) =>
        new(
            id,
            displayName,
            request => new SemanticSceneCommandActionPlan(
                laneOnly ? new MoveOrganizationalLaneCommand(
                    request.Document.DocumentId, request.Document.Revision, request.TargetSemanticElementId, direction)
                : new MoveOrganizationalPoolCommand(
                    request.Document.DocumentId,
                    request.Document.Revision,
                    request.TargetSemanticElementId,
                    direction),
                request.TargetSemanticElementId),
            order,
            request => CommandActionIsApplicable(request, direction, laneOnly));

    private static bool ViewActionIsApplicable(
        SemanticSceneViewActionRequest request,
        bool isCurrentlyCollapsed)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CanSetExpanded(request.Document, request.ActiveScopeId, request.TargetSemanticElementId,
                request.ModelProfileViewState) &&
            request.ModelProfileElementViewState.IsCollapsed(
                OrganizationalModelProfile.Id,
                request.TargetSemanticElementId) == isCurrentlyCollapsed;
    }

    internal static bool CanSetExpanded(DocumentSnapshot document, DocumentScopeId scope, SemanticElementId pool,
        Inceptus.DiagramEngine.Contracts.Profiles.ModelProfileViewStateSnapshot visibility) =>
        IsExactActivePool(document, scope, pool) && visibility.IsEffectivelyVisible(OrganizationalModelProfile.Id, document.SemanticModel.ModelProfiles);

    internal static bool CanMove(DocumentSnapshot document, DocumentScopeId scope, SemanticElementId pool,
        OrganizationalPoolMoveDirection direction, bool laneOnly) =>
        document.SemanticModel.ModelProfiles.IsAvailable(OrganizationalModelProfile.Id) &&
        IsExactActivePool(document, scope, pool) && OrganizationalPoolOrdering.CanMove(document, scope, pool, direction, laneOnly);

    private static bool CommandActionIsApplicable(
        SemanticSceneCommandActionRequest request,
        OrganizationalPoolMoveDirection direction,
        bool laneOnly)
    {
        ArgumentNullException.ThrowIfNull(request);
        return CanMove(request.Document, request.ActiveScopeId, request.TargetSemanticElementId, direction, laneOnly);
    }

    private static bool IsExactActivePool(
        DocumentSnapshot document,
        DocumentScopeId activeScopeId,
        SemanticElementId poolId) =>
        document.SemanticModel.TryGetElement(poolId, out var pool) &&
        pool is not null &&
        OrganizationalSemantics.IsPool(pool) &&
        document.SemanticModel.GetScope(pool.Id).Id == activeScopeId;
}
