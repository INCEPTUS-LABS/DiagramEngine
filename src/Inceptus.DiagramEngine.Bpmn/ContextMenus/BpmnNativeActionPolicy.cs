using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Contracts.ContextMenus;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Bpmn.ContextMenus;

/// <summary>Native action descriptions and plans. All menu layout and application actions stay outside the engine.</summary>
internal sealed class BpmnNativeActionPolicy(BpmnPluginRegistration native, Inceptus.DiagramEngine.Organizational.OrganizationalPluginRegistration organizational) : INativeActionPolicy
{
    private readonly ImmutableArray<CanvasBackgroundActionDefinition> _backgroundActions = [.. BpmnCanvasBackgroundActions.Definitions, .. organizational.BackgroundActions];
    private const NativeActionDependencies View = NativeActionDependencies.Document | NativeActionDependencies.View;
    private const NativeActionDependencies Geometry = View | NativeActionDependencies.Geometry;
    private const NativeActionDependencies SelectedGeometry = Geometry | NativeActionDependencies.Selection;
    public ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query)
    {
        var actions = ImmutableArray.CreateBuilder<NativeActionDefinition>();
        var single = context.Targets.Length == 1 ? context.Targets[0] : null;
        var background = context.Targets.IsEmpty || single is TargetRef.Background;
        if (background || single is not null)
            actions.Add(Definition("bpmn:properties", "Properties", NativeActionEffect.Inspection, NativeActionDependencies.Document));
        if (single is not null && !background)
        {
            actions.Add(Definition("bpmn:delete", "Delete", NativeActionEffect.NativeEdit, NativeActionDependencies.Document));
            actions.Add(Definition("bpmn:edit-label", "Edit label", NativeActionEffect.HostInput, NativeActionDependencies.Document,
                context.Access == NativeAccessMode.Editable));
        }
        if (context.View is ProcessScopePresentationContext process)
        {
            if (background)
            {
                foreach (var action in _backgroundActions)
                {
                    var applicable = action.IsApplicable(new(context.Document, process.ScopeId, DiscoveryIdentities.Instance));
                    actions.Add(Definition(action.Id.Value, action.DisplayName, NativeActionEffect.NativeEdit, View,
                        applicable, group: action.GroupLabel, order: action.Order));
                }
                var arrangeable = context.Geometry is { } geometry && BpmnAutoArrangePlanner.ContainsArrangeableNode(context.Document,
                    geometry.Targets.Where(t => t.IsVisible && t.Target is TargetRef.Visual).Select(t => ((TargetRef.Visual)t.Target).Id));
                actions.Add(Definition("bpmn:auto-arrange", "Auto Arrange", NativeActionEffect.NativeEdit, Geometry, arrangeable));
            }
            if (single is TargetRef.Visual visual)
            {
                var selected = context.OrderedSelection.Length == 1 && context.OrderedSelection[0] == visual;
                var visible = context.Geometry?.Targets.Any(t => t.Target == visual && t.IsVisible && !t.IsClipped) == true;
                foreach (var item in BpmnSmartNextCatalog.GetCandidates(context.Document, visual.OwnerId, process.ScopeId))
                    actions.Add(Definition("bpmn:smart-next", item.DisplayName, NativeActionEffect.NativeEdit, SelectedGeometry,
                        selected && visible, item.ItemId.Value, "smart-next", item.Order, item.Icon.IconKey));
                actions.Add(Definition("bpmn:auto-points", "Auto Points", NativeActionEffect.NativeEdit, SelectedGeometry,
                    selected && visible && BpmnAutoPointsPlanner.CanOptimize(context.Document, visual.Id)));
            }
            if (context.OrderedSelection.Length > 1)
            {
                var ordered = OrderedGeometry(context);
                actions.Add(Definition("bpmn:align-horizontal", "Align horizontally", NativeActionEffect.NativeEdit, SelectedGeometry,
                    BpmnAlignmentPlanner.Plan(context.Document, ordered, horizontal: true) is not null));
                actions.Add(Definition("bpmn:align-vertical", "Align vertically", NativeActionEffect.NativeEdit, SelectedGeometry,
                    BpmnAlignmentPlanner.Plan(context.Document, ordered, horizontal: false) is not null));
            }
        }
        return actions.ToImmutable();
    }
    private static NativeActionDefinition Definition(string id, string label, NativeActionEffect effect, NativeActionDependencies dependencies,
        bool available = true, string? variant = null, string group = "native", int order = 0, string? symbol = null) =>
        new(new(id, variant), group, order, id, label, symbol ?? SymbolKey(id), true, available, available ? null : "BPMN_ACTION_UNAVAILABLE",
            effect, ArgumentSchema.Empty, dependencies);
    private static string? SymbolKey(string id) => id switch
    {
        "bpmn:background-action/add-process" or "inceptus:organizational/background-action/add-pool" => "diagram:add",
        "bpmn:properties" or "bpmn:delete" or "bpmn:edit-label" or "bpmn:align-horizontal" or
        "bpmn:align-vertical" or "bpmn:auto-arrange" or "bpmn:auto-points" => "diagram:" + id[5..],
        _ => null
    };

    private static ImmutableArray<NativeTargetGeometry> OrderedGeometry(NativeActionContext context)
    {
        if (context.Geometry is null) return [];
        var targets = ImmutableArray.CreateBuilder<NativeTargetGeometry>();
        foreach (var selected in context.OrderedSelection)
        {
            var matches = context.Geometry.Targets.Where(t => t.Target == selected).Take(2).ToArray();
            if (matches.Length != 1) return [];
            targets.Add(matches[0]);
        }
        return targets.ToImmutable();
    }
    public NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action, ActionArguments arguments, IDocumentCreationIdentityProvider identities)
    {
        if (!arguments.Fields.IsEmpty) return Rejected("This native action takes no arguments.");
        var definition = Describe(context, new()).SingleOrDefault(d => d.Key == action);
        if (definition is not { Available: true }) return new NativeActionPlanResult.Unavailable([]);
        var single = context.Targets.Length == 1 ? context.Targets[0] : null;
        if (action.ActionId == "bpmn:properties") return Ready(new NativeActionPlan.Inspect(single is null or TargetRef.Background ? new PropertyTarget.Document() :
            new PropertyTarget.Native(single, context.Geometry?.Guard)));
        if (action.ActionId == "bpmn:delete") return Ready(new NativeActionPlan.Edit(new EditIntent.Delete(context.Targets)));
        if (action.ActionId == "bpmn:edit-label" && single is not null) return Ready(new NativeActionPlan.RequestInput(HostInputKind.LabelText, new PropertyTarget.Native(single)));
        if (context.View is not ProcessScopePresentationContext process) return new NativeActionPlanResult.Unavailable([]);
        var background = _backgroundActions.SingleOrDefault(a => a.Id.Value == action.ActionId);
        if (background is not null)
        {
            var planned = background.CreatePlan(new(context.Document, process.ScopeId, identities));
            var completion = new NativeActionCompletion(planned.NavigateToScopeId is { } scope ? new NavigationIntent.OpenScope(scope) : null,
                planned.SelectSemanticElementId is { } semantic ? new SelectionRequest(SelectionMode.Replace, [new TargetRef.SemanticElement(semantic)]) : null);
            return Ready(new NativeActionPlan.Command(planned.Command, completion));
        }
        if (action.ActionId == "bpmn:auto-arrange") return Ready(new NativeActionPlan.Command(new BpmnAutoArrangeCommand(
            BpmnAutoArrangePlanner.Plan(context.Document, [process.ScopeId], context.Grid))));
        if (action.ActionId is "bpmn:align-horizontal" or "bpmn:align-vertical")
        {
            var command = BpmnAlignmentPlanner.Plan(context.Document, OrderedGeometry(context), action.ActionId == "bpmn:align-horizontal");
            return command is null ? Ready(new NativeActionPlan.NoChange()) : Ready(new NativeActionPlan.Command(command));
        }
        if (single is TargetRef.Visual visual)
        {
            if (action.ActionId == "bpmn:auto-points") return Ready(new NativeActionPlan.Command(new BpmnAutoPointsCommand(context.Document, visual.Id)));
            if (action.ActionId == "bpmn:smart-next" && action.VariantKey is { } item)
            {
                // This policy uses the fixed native BPMN in-memory handlers. Their planner is
                // shared with the development host; no browser, application callback or I/O is invoked.
                var command = new BpmnSmartCreatePlanner(native.CommandHandlers.AddRange(organizational.CommandHandlers), native.CommandValidators.AddRange(organizational.CommandValidators))
                    .PlanAsync(context.Document, visual.Id, new ToolboxItemId(item), identities, context.Grid).AsTask().GetAwaiter().GetResult();
                var target = command.CreatedVisualStateId;
                var created = command.Proposal.VisualModel.VisualStates.Single(v => v.Id == target);
                return Ready(new NativeActionPlan.Command(command, new NativeActionCompletion(Selection:
                    new SelectionRequest(SelectionMode.Replace, [new TargetRef.Visual(target, created.SemanticElementId, SemanticOwnerKind.Element)]))));
            }
        }
        return Rejected("The native action is unknown.");
    }
    private static NativeActionPlanResult.Ready Ready(NativeActionPlan plan) => new(plan);
    private static NativeActionPlanResult.Rejected Rejected(string message) => new([new("BPMN.ACTION.INVALID", DiagnosticSeverity.Error, DiagnosticPhase.Planning, message)]);
    private sealed class DiscoveryIdentities : IDocumentCreationIdentityProvider
    {
        internal static DiscoveryIdentities Instance { get; } = new();
        public DocumentCreationIdentity CreateIdentity() => throw new InvalidOperationException("Action discovery must not allocate native identities.");
    }
}
