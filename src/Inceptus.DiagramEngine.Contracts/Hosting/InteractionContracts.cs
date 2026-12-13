using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Contracts.Routing;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public enum SelectionMode { Replace, Add, Remove, Toggle }
public enum RepresentationPolicy { Exact, AllEligible }
public sealed record SelectionRequest(SelectionMode Mode, ImmutableArray<TargetRef> Targets,
    RepresentationPolicy Representations = RepresentationPolicy.Exact, TargetRef? Primary = null);
public sealed record SelectionSnapshot(SelectionGuard Guard, ImmutableArray<TargetRef> Owners,
    ImmutableArray<TargetRef> Representations, TargetRef? Primary, PresentationPartRef? ActualPart);
public sealed record DocumentPoint(PointD Position, ViewGuard View);
public sealed record ScopePoint(PointD Position, DocumentScopeId Scope, RegionRepresentationRef? Region, GeometryGuard Geometry);
public sealed record SurfacePoint(PointD Position, SurfaceLeaseId Surface, long MeasurementGeneration);
public sealed record ClientPointRequest(SurfaceLeaseId Surface, PointD ClientPosition);
public sealed record MappedPoint(SurfacePoint Surface, DocumentPoint Document, ScopePoint? Scope, GeometryGuard Geometry, bool IsClipped);
public sealed record QualifiedViewportAnchor(SurfacePoint Point, GeometryGuard Geometry);
public abstract record ViewportIntent
{
    private ViewportIntent() { }
    public sealed record Pan(VectorD CssDelta) : ViewportIntent;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716", Justification = "Accepted Stage 1 viewport intent vocabulary.")]
    public sealed record Set(Inceptus.DiagramEngine.Contracts.EditorState.ViewportSnapshot Viewport) : ViewportIntent;
    public sealed record ZoomTo(double Scale, QualifiedViewportAnchor? Anchor = null) : ViewportIntent;
    public sealed record ZoomBy(double Factor, QualifiedViewportAnchor? Anchor = null) : ViewportIntent;
    public sealed record ActualSize : ViewportIntent;
    public sealed record FitContent : ViewportIntent;
    public sealed record FitSelection(SelectionGuard Selection) : ViewportIntent;
    public sealed record Reveal(TargetRef Target) : ViewportIntent;
}
public sealed record ViewportSnapshot(ViewGuard Guard, Availability<GeometryGuard> Geometry,
    Inceptus.DiagramEngine.Contracts.EditorState.ViewportSnapshot Viewport,
    double MinimumZoom, double MaximumZoom, SizeD? CssSize, Matrix2D DocumentToSurface, RectD? VisibleBounds);
public enum AnchorPreference { Body, Label, RouteMidpoint, RegionHeader, ActualHit }
public sealed record AnchorRequest(TargetRef Target, AnchorPreference Preference = AnchorPreference.Body, PresentationPartRef? ActualPart = null);
public sealed record AnchorSnapshot(TargetRef Target, RectD Bounds, PointD DocumentPosition,
    SurfacePoint SurfacePosition, PointD ClientPosition, bool IsClipped, GeometryGuard Geometry);
public abstract record NavigationIntent
{
    private NavigationIntent() { }
    public sealed record OpenScope(DocumentScopeId Scope) : NavigationIntent;
    public sealed record OpenPresentation(PresentationViewContext View) : NavigationIntent;
    public sealed record Parent : NavigationIntent;
}
public sealed record NavigationTarget(PresentationViewContext View, string Label, bool Allowed, string? Reason);
public sealed record NavigationSnapshot(ViewGuard Guard, ImmutableArray<NavigationTarget> Targets,
    ImmutableArray<DocumentScopeId> Path, bool RecordsHistory);
public sealed record ToolRequest(ToolboxItemId ToolId, ActionArguments Arguments);
public sealed record ToolDescriptor(ToolboxItemId ToolId, string Group, string Label, string? SymbolKey,
    int Order, ArgumentSchema Arguments, bool Available, string? Reason);
public sealed record ToolboxSnapshot(ViewGuard Guard, ImmutableArray<ToolDescriptor> Tools);
public sealed record PlacementPreview(InteractionToken Interaction, GeometryGuard Geometry, DocumentScopeId? Scope,
    RegionRepresentationRef? Region, TargetRef? Attachment, bool IsValid, ImmutableArray<OperationDiagnostic> Diagnostics,
    RectD? Bounds);
public sealed record ExactConnectorEndpoint(VisualStateId Connector, ConnectorEndpointKind Endpoint);
public sealed record ExactEndpointRequest(TargetRef Target, ConnectorAnchorId? Anchor);
public sealed record RoutingRequest(ConnectorRoutingType Type, ImmutableArray<PointD> ManualPoints);
public abstract record LabelPlacement
{
    private LabelPlacement() { }
    public sealed record Node(NodeLabelVisualOverride? Override) : LabelPlacement;
    public sealed record Connector(ConnectorLabelPlacement? Placement) : LabelPlacement;
}
public abstract record EditIntent
{
    private EditIntent() { }
    public sealed record Delete(ImmutableArray<TargetRef> Targets) : EditIntent;
    public sealed record Move(ImmutableArray<Inceptus.DiagramEngine.Contracts.Commands.VisualStateMove> Moves) : EditIntent;
    public sealed record Resize(VisualStateId Visual, RectD Bounds) : EditIntent;
    public sealed record SetLabelText(TargetRef Owner, string Text) : EditIntent;
    public sealed record SetLabelPlacement(VisualStateId Visual, LabelPlacement Placement) : EditIntent;
    public sealed record SetRoute(VisualStateId Connector, RoutingRequest Routing) : EditIntent;
    public sealed record Reconnect(ExactConnectorEndpoint Connector, ExactEndpointRequest Endpoint) : EditIntent;
    public sealed record ApplyProperties(PropertyEditToken Edit, PropertyPatch Patch) : EditIntent;
}
public sealed record EditOutcome(CommitReceipt? Commit);
public enum InteractionKind { Move, Resize, MoveLabel, ResizeLabel, Connect, Reconnect, EditRoute }
public sealed record InteractionIntent(InteractionKind Kind, ImmutableArray<TargetRef> Targets,
    PresentationPartRef? Part = null, string? RegisteredOperationId = null);
public abstract record PropertyTarget
{
    private PropertyTarget() { }
    public sealed record Document : PropertyTarget;
    public sealed record Native(TargetRef Target, GeometryGuard? Geometry = null) : PropertyTarget;
    public sealed record Model(ModelProfileId Profile, TargetRef? Target = null, GeometryGuard? Geometry = null) : PropertyTarget;
    public sealed record Many(ImmutableArray<TargetRef> Targets, GeometryGuard? Geometry = null) : PropertyTarget;
}
public sealed record PropertyField(string Id, string Label, PropertyValueKind Kind, PropertyValue? Value,
    bool IsMixed, bool ReadOnly, string? ReadOnlyReason, ImmutableArray<PropertyValue> AllowedValues,
    double? Minimum = null, double? Maximum = null, int? MaximumLength = null);
public sealed record PropertyPatchGroup(string Id, ImmutableArray<string> FieldIds, bool AllowsTypeChange = false);
public sealed record PropertySheet(PropertyTarget Target, DocumentGuard Guard, string SchemaId, long SchemaVersion,
    ImmutableArray<PropertyField> Fields, ImmutableArray<PropertyPatchGroup> SupportedPatchGroups,
    ImmutableArray<SemanticTypeId> AllowedTypes, PropertyEditToken? Edit);
public sealed record PropertyPatch(ImmutableDictionary<string, PropertyValue> Fields, SemanticTypeId? Type = null);
public sealed record PropertyValidation(bool IsValid, ImmutableArray<OperationDiagnostic> Diagnostics);
#pragma warning disable CA1720 // Pointer is the accepted browser-input source, not a CLR pointer type.
public enum ContextSource { Pointer, Keyboard, Programmatic }
public abstract record ContextRequest
{
    private ContextRequest() { }
    public sealed record Pointer(ClientPointRequest Point, GeometryGuard Geometry) : ContextRequest;
    public sealed record Keyboard(SelectionGuard Selection) : ContextRequest;
    public sealed record Exact(ImmutableArray<TargetRef> Targets, DocumentGuard Document,
        ContextUse Use = ContextUse.InspectSemantic, ViewGuard? View = null, SelectionGuard? Selection = null, GeometryGuard? Geometry = null) : ContextRequest;
    public sealed record Captured(CapturedTargetContext Context, ContextUse Use) : ContextRequest;
}
public sealed record ContextSnapshot(ContextToken Token, ImmutableArray<TargetRef> Targets,
    ImmutableArray<TargetRef> SelectedOwners, ContextSource Source, PresentationPartRef? ActualPart,
    AnchorSnapshot? Anchor, CapturedTargetContext Captured);
#pragma warning restore CA1720
public sealed record ArgumentField(string Id, PropertyValueKind Kind, bool Required = false, PropertyValue? Default = null,
    ImmutableArray<PropertyValue> AllowedValues = default, double? Minimum = null, double? Maximum = null, int? MaximumLength = null);
public sealed record ArgumentSchema(string Id, long Version, ImmutableArray<ArgumentField> Fields)
{
    public static ArgumentSchema Empty { get; } = new("diagram:none", 1, []);
}
public sealed record NativeActionKey(string ActionId, string? VariantKey = null);
public enum NativeActionEffect { NativeEdit, History, Navigation, Interaction, Inspection, HostInput, View }
public sealed record ActionQuery(ImmutableArray<NativeActionEffect> Effects = default,
    ImmutableArray<string> Categories = default, ImmutableArray<string> ActionIds = default);
public sealed record ActionDescriptor(NativeActionKey Key, string Group, int Order, string LabelKey, string Label,
    string? SymbolKey, bool Visible, bool Available, string? Reason, NativeActionEffect Effect,
    ArgumentSchema Arguments, ActionToken? Token);
public sealed record ActionCatalog(ContextToken Context, ImmutableArray<ActionDescriptor> Actions, int CompleteCount);
public abstract record ActionOutcome
{
    private ActionOutcome() { }
    public sealed record Committed(CommitReceipt Receipt, ActionCompletionResult? Completion = null) : ActionOutcome;
    public sealed record HistoryTransition(HistoryReceipt Receipt) : ActionOutcome;
    public sealed record NavigationChanged(NavigationSnapshot Navigation) : ActionOutcome;
    public sealed record InteractionStarted(InteractionToken Interaction) : ActionOutcome;
    public sealed record Inspection(PropertySheet Sheet) : ActionOutcome;
    public sealed record HostInputRequested(HostInputRequest Request) : ActionOutcome;
    public sealed record ProfileViewChanged(ProfileViewSnapshot View) : ActionOutcome;
    public sealed record NoChange : ActionOutcome;
}
public enum HostInputKind { Properties, LabelText, ModelProperties }
public sealed record HostInputRequest(Guid SessionId, Guid RequestId, OperationId? Operation,
    HostInputKind Kind, PropertyTarget Target, PropertySheet? Sheet, CapturedTargetContext Context, AnchorSnapshot? Anchor);

public interface IDiagramSelection
{
    ValueTask<Operation<SelectionSnapshot>> SetAsync(SelectionRequest request, ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<SelectionSnapshot>> ClearAsync(ViewGuard expected, CancellationToken cancellationToken = default);
}
public interface IDiagramEditing
{
    ValueTask<Operation<EditOutcome>> ApplyAsync(EditIntent intent, EditGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<InteractionToken>> BeginAsync(InteractionIntent intent, GeometryGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> CancelAsync(InteractionToken interaction, CancellationToken cancellationToken = default);
}
public interface IDiagramViewport
{
    ValueTask<Operation<ViewportSnapshot>> ApplyAsync(ViewportIntent intent, ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<MappedPoint>> MapClientPointAsync(ClientPointRequest point, CancellationToken cancellationToken = default);
    ValueTask<Operation<AnchorSnapshot>> GetAnchorAsync(AnchorRequest request, ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> FocusCanvasAsync(SurfaceLeaseId expectedSurface, CancellationToken cancellationToken = default);
}
public interface IDiagramNavigation
{
    ValueTask<Operation<NavigationSnapshot>> GetTargetsAsync(ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<NavigationSnapshot>> NavigateAsync(NavigationIntent intent, ViewGuard expected, CancellationToken cancellationToken = default);
}
public interface IDiagramToolbox
{
    ValueTask<Operation<ToolboxSnapshot>> GetAsync(ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<InteractionToken>> ActivateAsync(ToolRequest tool, ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<InteractionToken>> BeginExternalDropAsync(ToolRequest tool, ViewGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<PlacementPreview>> PreviewExternalDropAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken = default);
    ValueTask<Operation<CommitReceipt>> CommitExternalDropAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken = default);
}
public interface IDiagramProperties
{
    ValueTask<Operation<PropertySheet>> InspectAsync(PropertyTarget target, DocumentGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<PropertyValidation>> ValidateDraftAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken = default);
    ValueTask<Operation<CommitReceipt>> ApplyAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken = default);
    Operation<Unit> Release(PropertyEditToken edit);
}
public interface IDiagramContexts
{
    ValueTask<Operation<ContextSnapshot>> ResolveAsync(ContextRequest request, CancellationToken cancellationToken = default);
    ValueTask<Operation<ContextSnapshot>> ValidateAsync(ContextToken context, ContextUse use, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> ReleaseAsync(ContextToken context);
}
public interface IDiagramActions
{
    ValueTask<Operation<ActionCatalog>> GetAsync(ContextToken context, ActionQuery query, CancellationToken cancellationToken = default);
    ValueTask<Operation<ActionOutcome>> InvokeAsync(ActionToken action, ActionArguments arguments, CancellationToken cancellationToken = default);
}
