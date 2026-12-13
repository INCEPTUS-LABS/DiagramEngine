using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

internal sealed class SessionNativeActionPolicy : INativeActionPolicy
{
    internal static NativeActionRegistration Registration { get; } = new("diagram:session", 0, new SessionNativeActionPolicy());
    public ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query) =>
        [History("diagram:undo", "Undo", 0, context.History.CanUndo), History("diagram:redo", "Redo", 1, context.History.CanRedo)];
    private static NativeActionDefinition History(string id, string label, int order, bool available) =>
        new(new(id), "history", order, id, label, id, true, available, available ? null : "DIAGRAM_HISTORY_UNAVAILABLE",
            NativeActionEffect.History, ArgumentSchema.Empty, NativeActionDependencies.Document | NativeActionDependencies.History);
    public NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action, ActionArguments arguments, IDocumentCreationIdentityProvider identities) =>
        arguments.Fields.IsEmpty && Describe(context, new()).Any(d => d.Key == action && d.Available)
            ? new NativeActionPlanResult.Ready(new NativeActionPlan.History(action.ActionId == "diagram:undo"))
            : new NativeActionPlanResult.Unavailable([]);
}
