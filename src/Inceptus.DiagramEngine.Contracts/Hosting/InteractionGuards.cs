using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public sealed class ViewGuard
{
    internal ViewGuard(DocumentGuard document, PresentationViewContext context, long generation)
    { Document = document; Context = context; Generation = generation; }
    public DocumentGuard Document { get; }
    public PresentationViewContext Context { get; }
    public long Generation { get; }
}
public sealed class SelectionGuard
{
    internal SelectionGuard(ViewGuard view, long generation, ImmutableArray<TargetRef> targets)
    { View = view; Generation = generation; Targets = targets; }
    public ViewGuard View { get; }
    public long Generation { get; }
    public ImmutableArray<TargetRef> Targets { get; }
}
public sealed class SurfaceLeaseId
{
    internal SurfaceLeaseId(Guid sessionId, Guid attachmentId, long generation)
    { SessionId = sessionId; AttachmentId = attachmentId; Generation = generation; }
    public Guid SessionId { get; }
    public Guid AttachmentId { get; }
    public long Generation { get; }
}
public sealed class GeometryGuard
{
    internal GeometryGuard(ViewGuard view, long contentGeneration, long viewportGeneration, SurfaceLeaseId surface, long measurementGeneration)
    { View = view; ContentGeneration = contentGeneration; ViewportGeneration = viewportGeneration; Surface = surface; MeasurementGeneration = measurementGeneration; }
    public ViewGuard View { get; }
    public long ContentGeneration { get; }
    public long ViewportGeneration { get; }
    public SurfaceLeaseId Surface { get; }
    public long MeasurementGeneration { get; }
}
public abstract record EditGuard
{
    private EditGuard() { }
    public sealed record Document(DocumentGuard Guard) : EditGuard;
    public sealed record View(ViewGuard Guard) : EditGuard;
    public sealed record Selection(SelectionGuard Guard) : EditGuard;
    public sealed record Geometry(GeometryGuard Guard) : EditGuard;
    public sealed record SelectionGeometry(SelectionGuard SelectionGuard, GeometryGuard GeometryGuard) : EditGuard;
}
public enum SemanticOwnerKind { Element, Relationship }
public sealed record RegionRepresentationRef(PresentationViewContext View, Canvas2DSpatialRegionId RegionId);
public abstract record TargetRef
{
    private TargetRef() { }
    public sealed record Background(ViewGuard View) : TargetRef;
    public sealed record SemanticElement(SemanticElementId Id) : TargetRef;
    public sealed record Relationship(SemanticElementId Id) : TargetRef;
    public sealed record SpatialRegion(SemanticElementId Id, RegionRepresentationRef Representation) : TargetRef;
    public sealed record Visual(VisualStateId Id, SemanticElementId OwnerId, SemanticOwnerKind OwnerKind) : TargetRef;
}
public enum PresentationPartKind { Body, Label, ConnectorAnchor, RouteSegment, RoutePoint, RegionHeader }
public sealed class PresentationPartRef
{
    internal PresentationPartRef(TargetRef target, PresentationPartKind kind, GeometryGuard geometry,
        int? index = null, ConnectorAnchorId? anchorId = null, Inceptus.DiagramEngine.Contracts.Geometry.PointD? documentPosition = null, SceneObjectId? sourceItem = null)
    { Target = target; Kind = kind; Geometry = geometry; Index = index; AnchorId = anchorId; DocumentPosition = documentPosition; SourceItem = sourceItem; }
    public TargetRef Target { get; }
    public PresentationPartKind Kind { get; }
    public GeometryGuard Geometry { get; }
    public int? Index { get; }
    public ConnectorAnchorId? AnchorId { get; }
    public Inceptus.DiagramEngine.Contracts.Geometry.PointD? DocumentPosition { get; }
    internal SceneObjectId? SourceItem { get; }
}
public enum ContextUse { InspectSemantic, NativeActions, GeometryAction, SelectionDependentApplicationAction, ExplicitTargetApplicationAction }
[Flags]
public enum NativeActionDependencies { Document = 1, View = 2, Selection = 4, Geometry = 8, History = 16 }
public sealed record CapturedTargetContext(ImmutableArray<TargetRef> Targets, DocumentGuard Document,
    ViewGuard? View, SelectionGuard? Selection, GeometryGuard? Geometry, ContextUse Use,
    PresentationPartRef? ActualPart = null);
public sealed class ContextToken
{
    internal ContextToken(CapturedTargetContext captured, long issuedAt, TimeSpan lifetime)
    { Captured = captured; IssuedAt = issuedAt; Lifetime = lifetime; }
    public Guid TokenId { get; } = Guid.NewGuid();
    public CapturedTargetContext Captured { get; }
    public Guid SessionId => Captured.Document.SessionId;
    public Guid AttachmentId => Captured.Document.AttachmentId;
    internal long IssuedAt { get; }
    internal TimeSpan Lifetime { get; }
    internal bool Retired { get; set; }
}
public sealed class ActionToken
{
    internal ActionToken(ContextToken context, NativeActionKey key, NativeActionDependencies dependencies,
        ViewGuard? view, SelectionGuard? selection, GeometryGuard? geometry, HistoryGuard? history, long issuedAt, TimeSpan lifetime)
    { Context = context; Key = key; Dependencies = dependencies; View = view; Selection = selection; Geometry = geometry; History = history; IssuedAt = issuedAt; Lifetime = lifetime; }
    public Guid TokenId { get; } = Guid.NewGuid();
    public ContextToken Context { get; }
    public NativeActionKey Key { get; }
    public NativeActionDependencies Dependencies { get; }
    public ViewGuard? View { get; }
    public SelectionGuard? Selection { get; }
    public GeometryGuard? Geometry { get; }
    public HistoryGuard? History { get; }
    internal long IssuedAt { get; }
    internal TimeSpan Lifetime { get; }
    internal bool Retired { get; set; }
}
public sealed class PropertyEditToken
{
    internal PropertyEditToken(DocumentGuard document, PropertyTarget target, string schemaId, long schemaVersion,
        GeometryGuard? geometry, long issuedAt, TimeSpan lifetime)
    { Document = document; Target = target; SchemaId = schemaId; SchemaVersion = schemaVersion; Geometry = geometry; IssuedAt = issuedAt; Lifetime = lifetime; }
    public Guid TokenId { get; } = Guid.NewGuid();
    public DocumentGuard Document { get; }
    public PropertyTarget Target { get; }
    public string SchemaId { get; }
    public long SchemaVersion { get; }
    public GeometryGuard? Geometry { get; }
    internal long IssuedAt { get; }
    internal TimeSpan Lifetime { get; }
    internal bool Retired { get; set; }
}
public sealed class InteractionToken
{
    internal InteractionToken(ViewGuard view, string kind, long issuedAt, InteractionIntent? intent = null)
    { View = view; Kind = kind; IssuedAt = LastProgressAt = issuedAt; Intent = intent; }
    public Guid TokenId { get; } = Guid.NewGuid();
    public ViewGuard View { get; }
    public string Kind { get; }
    internal long IssuedAt { get; }
    internal long LastProgressAt { get; set; }
    internal bool Retired { get; set; }
    internal InteractionIntent? Intent { get; }
}
