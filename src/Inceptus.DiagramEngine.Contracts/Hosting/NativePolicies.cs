using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Layout;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Projection;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Profiles;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

/// <summary>Immutable policy input. No Scene identity, live renderer or session is exposed.</summary>
public sealed record NativeTargetGeometry(TargetRef Target, RectD Bounds, RectD NativeBounds,
    Matrix2D LocalToDocument, DocumentScopeId? Scope, RegionRepresentationRef? Region,
    ImmutableArray<PointD> Route, bool IsVisible, bool IsClipped, RectD? RegionBounds = null, bool IsDerived = false);
public sealed record NativeActionGeometry(GeometryGuard Guard, ProjectedGraph Projection,
    LayoutResult Layout, RoutingResult Routing, ImmutableArray<NativeTargetGeometry> Targets);
public sealed record NativeActionContext(DocumentSnapshot Document, ImmutableArray<TargetRef> Targets,
    PresentationPartRef? ActualPart, PresentationViewContext View, ImmutableArray<TargetRef> OrderedSelection,
    NativeAccessMode Access, NativeActionGeometry? Geometry, GridSettings? Grid)
{
    public ModelProfileViewStateSnapshot ProfileVisibility { get; init; } = ModelProfileViewStateSnapshot.Empty;
    public ModelProfileElementViewStateSnapshot ProfileElements { get; init; } = ModelProfileElementViewStateSnapshot.Empty;
    public Inceptus.DiagramEngine.Contracts.History.HistoryStatus History { get; init; } = new(0, false, false);
}
public sealed record NativeActionDefinition(NativeActionKey Key, string Group, int Order, string LabelKey,
    string Label, string? SymbolKey, bool Visible, bool Available, string? Reason,
    NativeActionEffect Effect, ArgumentSchema Arguments, NativeActionDependencies Dependencies);
public interface INativeActionPolicy
{
    ImmutableArray<NativeActionDefinition> Describe(NativeActionContext context, ActionQuery query);
    NativeActionPlanResult Plan(NativeActionContext context, NativeActionKey action,
        ActionArguments arguments, IDocumentCreationIdentityProvider identities);
}
public sealed class NativeActionRegistration
{
    public NativeActionRegistration(string policyId, int order, INativeActionPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);
        if (policyId.Length > 256) throw new ArgumentOutOfRangeException(nameof(policyId));
        ArgumentOutOfRangeException.ThrowIfNegative(order);
        ArgumentNullException.ThrowIfNull(policy);
        PolicyId = policyId; Order = order; Policy = policy;
    }
    public string PolicyId { get; }
    public int Order { get; }
    public INativeActionPolicy Policy { get; }
}
public sealed record ProfileViewRequest(ImmutableDictionary<ModelProfileId, bool> Visibility,
    ImmutableDictionary<ModelProfileElementViewStateKey, bool> Expanded);
public sealed record ProfileViewSnapshot(ViewGuard Guard, ProfileViewRequest Choices);
public interface INativeProfileViewPolicy
{
    bool CanSetExpanded(NativeActionContext context, ModelProfileElementViewStateKey target, bool expanded);
}
public sealed record NativeProfileViewRegistration(ModelProfileId Profile, INativeProfileViewPolicy Policy);
public sealed record PresentationPreferences(GridSettings Grid);
public interface IDiagramPresentation
{
    ValueTask<Operation<DecorationReceipt>> ReplaceDecorationsAsync(DecorationBatch decorations, DecorationGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> ClearDecorationsAsync(DecorationGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<PresentationCapture>> CaptureAsync(ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> RetryRenderAsync(SurfaceLeaseId expectedSurface, CancellationToken cancellationToken = default);
    ValueTask<Operation<PresentationPreferences>> SetPreferencesAsync(PresentationPreferences preferences, ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<ProfileViewSnapshot>> SetProfileVisibilityAsync(ProfileViewRequest request, ViewGuard expected, CancellationToken cancellationToken = default);
}
public sealed record NativeActionCompletion(NavigationIntent? Navigation = null, SelectionRequest? Selection = null);
public enum ActionCompletionStatus { NotRequested, Applied, Unavailable, Cancelled, Failed }
public sealed record ActionCompletionResult(ActionCompletionStatus Status, ImmutableArray<OperationDiagnostic> Diagnostics);
public abstract record NativeActionPlan
{
    private NativeActionPlan() { }
    public sealed record Command(ICommand Value, NativeActionCompletion? Completion = null) : NativeActionPlan;
    public sealed record Edit(EditIntent Intent) : NativeActionPlan;
    public sealed record Interaction(InteractionIntent Intent) : NativeActionPlan;
    public sealed record Navigate(NavigationIntent Intent) : NativeActionPlan;
    public sealed record History(bool Undo) : NativeActionPlan;
    public sealed record ProfileView(ProfileViewRequest Request) : NativeActionPlan;
    public sealed record Inspect(PropertyTarget Target) : NativeActionPlan;
    public sealed record RequestInput(HostInputKind Kind, PropertyTarget Target) : NativeActionPlan;
    public sealed record NoChange : NativeActionPlan;
}
public abstract record NativeActionPlanResult
{
    private NativeActionPlanResult() { }
    public sealed record Ready(NativeActionPlan Plan) : NativeActionPlanResult;
    public sealed record Rejected(ImmutableArray<OperationDiagnostic> Diagnostics) : NativeActionPlanResult;
    public sealed record Unavailable(ImmutableArray<OperationDiagnostic> Diagnostics) : NativeActionPlanResult;
}
/// <summary>Notation policy extracted from host forms. It never retains a draft or session.</summary>
public interface INativePropertyPolicy
{
    NativePropertyDefinition? Inspect(NativeActionContext context, PropertyTarget target);
    NativeActionPlanResult Plan(NativeActionContext context, PropertyTarget target, PropertyPatch patch);
}
public sealed record NativePropertyDefinition(string SchemaId, long SchemaVersion,
    ImmutableArray<PropertyField> Fields, ImmutableArray<PropertyPatchGroup> SupportedPatchGroups,
    ImmutableArray<SemanticTypeId> AllowedTypes, string? LabelFieldId = null);
public sealed class NativePropertyRegistration
{
    public NativePropertyRegistration(string policyId, INativePropertyPolicy policy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(policyId);
        if (policyId.Length > 256) throw new ArgumentOutOfRangeException(nameof(policyId));
        ArgumentNullException.ThrowIfNull(policy);
        PolicyId = policyId; Policy = policy;
    }
    public string PolicyId { get; }
    public INativePropertyPolicy Policy { get; }
}
