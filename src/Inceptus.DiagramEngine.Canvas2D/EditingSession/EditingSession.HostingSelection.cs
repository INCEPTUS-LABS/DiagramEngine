using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using HostGeometryGuard = Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramSelection
{
    private long _hostingViewGeneration;
    private long _hostingSelectionGeneration;
    private TargetRef? _hostingPrimary;

    private bool Matches(ViewGuard guard) => Matches(guard.Document) && guard.Generation == _hostingViewGeneration && guard.Context == _presentationContext;
    private bool Matches(SelectionGuard guard) => Matches(guard.View) && guard.Generation == _hostingSelectionGeneration &&
        guard.Targets.SequenceEqual(CaptureHostingRepresentations());
    private bool Matches(HostGeometryGuard guard) => Matches(guard.View) &&
        _hostingState!.Guards.Geometry.Value.HasValue && ReferenceEquals(guard.Surface, _hostingState.Guards.Geometry.Value.Value.Surface) &&
        guard.ContentGeneration == _hostingState.Guards.Geometry.Value.Value.ContentGeneration &&
        guard.ViewportGeneration == _hostingState.Guards.Geometry.Value.Value.ViewportGeneration &&
        guard.MeasurementGeneration == _hostingState.Guards.Geometry.Value.Value.MeasurementGeneration;
    private bool HostingGeometryStillCurrent(HostGeometryGuard guard) => Matches(guard.View) && CurrentLease(guard.Surface) &&
        guard.ContentGeneration == _hostingContentGeneration && guard.ViewportGeneration == _hostingViewportGeneration &&
        guard.MeasurementGeneration == _hostingMeasurementGeneration;

    private void RefreshHostingInteractionState()
    {
        if (_document is null || _closing || _closed) return;
        var view = new ViewGuard(_hostingState!.Guards.Document.Value.Value, _presentationContext, _hostingViewGeneration);
        var representations = CaptureHostingRepresentations();
        var selection = new SelectionGuard(view, _hostingSelectionGeneration, representations);
        var owners = representations.Select(NativeOwner).Distinct().OrderBy(TargetKey, StringComparer.Ordinal).ToImmutableArray();
        var primary = _hostingPrimary is not null && representations.Contains(_hostingPrimary) ? _hostingPrimary : null;
        var geometry = _hostingLease is { } lease && _hostingMeasurement?.IsVisible == true && _hostingFrame is { } frame &&
            _presentedGeneration == _generation && _status == EditingSessionStatus.Ready && _currentScene?.SourceRevision == _document.Revision &&
            frame.Document.Revision == _document.Revision && !_closing
            ? Availability<HostGeometryGuard>.Available(new(view, _hostingContentGeneration, _hostingViewportGeneration, lease, _hostingMeasurementGeneration))
            : Availability<HostGeometryGuard>.Unavailable("NoCurrentFrame");
        var viewport = EditorState.CaptureSnapshot().Viewport;
        _hostingState = _hostingState with
        {
            Guards = _hostingState.Guards with { View = Availability<ViewGuard>.Available(view), Selection = Availability<SelectionGuard>.Available(selection), Geometry = geometry },
            Selection = Availability<SelectionSnapshot>.Available(new(selection, owners, representations, primary, null)),
            Viewport = Availability<Inceptus.DiagramEngine.Contracts.Hosting.ViewportSnapshot>.Available(new(view, geometry,
                viewport, HostingMinimumZoom, HostingMaximumZoom, _hostingMeasurement?.Size, new Matrix2D(viewport.Zoom, 0, 0, viewport.Zoom, viewport.Pan.X, viewport.Pan.Y), viewport.VisibleDocumentRegion)),
            Interaction = _hostingInteraction is { } interaction ? Availability<InteractionToken>.Available(interaction) : Availability<InteractionToken>.Unavailable("NoActiveInteraction"),
            ProfileView = Availability<ProfileViewSnapshot>.Available(CaptureHostingProfileView(view))
        };
    }
    private ImmutableArray<TargetRef> CaptureHostingRepresentations()
    {
        if (_editorState is null || _document is null) return [];
        var ordered = _editorState.CaptureOrderedSnapshot();
        if (ordered.Snapshot.SemanticSceneSelection is { } semantic) return [new TargetRef.SemanticElement(semantic)];
        var snapshot = _document.CaptureSnapshot();
        return [.. ordered.SelectionOrder.Select(id => snapshot.VisualModel.TryGetVisualState(id, out var visual) && visual is not null
                ? (TargetRef?)VisualTarget(visual) : null).OfType<TargetRef>()];
    }
    private TargetRef.Visual VisualTarget(VisualStateSnapshot visual) => new(visual.Id, visual.SemanticElementId,
        _document!.CaptureSnapshot().SemanticModel.TryGetRelationship(visual.SemanticElementId, out _) ? SemanticOwnerKind.Relationship : SemanticOwnerKind.Element);
    private static TargetRef NativeOwner(TargetRef target) => target switch
    {
        TargetRef.Visual v => v.OwnerKind == SemanticOwnerKind.Element ? new TargetRef.SemanticElement(v.OwnerId) : new TargetRef.Relationship(v.OwnerId),
        TargetRef.SpatialRegion r => new TargetRef.SemanticElement(r.Id),
        _ => target
    };
    private static string TargetKey(TargetRef target) => target switch
    {
        TargetRef.Visual v => "v:" + v.Id.Value,
        TargetRef.SemanticElement e => "e:" + e.Id.Value,
        TargetRef.Relationship r => "r:" + r.Id.Value,
        TargetRef.SpatialRegion r => "s:" + r.Id.Value + ":" + r.Representation.RegionId.Value,
        TargetRef.Background => "b:",
        _ => throw new ArgumentOutOfRangeException(nameof(target))
    };
    private bool TargetExists(TargetRef target)
    {
        if (_document is null) return false;
        var document = _document.CaptureSnapshot();
        return target switch
        {
            TargetRef.Background b => Matches(b.View),
            TargetRef.SemanticElement e => document.SemanticModel.TryGetElement(e.Id, out _),
            TargetRef.Relationship r => document.SemanticModel.TryGetRelationship(r.Id, out _),
            TargetRef.Visual v => document.VisualModel.TryGetVisualState(v.Id, out var visual) && visual is not null && visual.SemanticElementId == v.OwnerId &&
                (v.OwnerKind == SemanticOwnerKind.Element ? document.SemanticModel.TryGetElement(v.OwnerId, out _) :
                 v.OwnerKind == SemanticOwnerKind.Relationship && document.SemanticModel.TryGetRelationship(v.OwnerId, out _)),
            TargetRef.SpatialRegion r => document.SemanticModel.TryGetElement(r.Id, out _) && r.Representation.View == _presentationContext &&
                _currentScene?.Items.Any(item => item.SpatialRegion?.Id == r.Representation.RegionId && item.SpatialRegion.ContainerSemanticElementId == r.Id) == true,
            _ => false
        };
    }
    private bool InHostingView(TargetRef target)
    {
        if (_presentationContext is not ProcessScopePresentationContext process)
            return _currentScene?.Items.Any(item => item.IsVisible && HostingItemMatches(item, target)) == true;
        var owner = NativeOwner(target);
        var id = owner switch { TargetRef.SemanticElement e => e.Id, TargetRef.Relationship r => r.Id, _ => null };
        // Document-owned elements can be represented in a process view by a plugin's
        // projection (for example a participant envelope). Their membership is derived
        // from the current Scene, never fabricated as process scope membership.
        if (owner is TargetRef.SemanticElement element &&
            _document!.CaptureSnapshot().SemanticModel.TryGetElement(element.Id, out var semantic) &&
            semantic?.ContainmentKind == Inceptus.DiagramEngine.Contracts.Semantics.SemanticElementContainmentKind.Document)
            return _currentScene is { } scene && scene.DocumentId == _document.DocumentId &&
                scene.SourceRevision == _document.Revision && scene.PresentationContext == _presentationContext &&
                scene.Items.Any(item => item.IsVisible && HostingItemMatches(item, target));
        return id is not null && _document!.CaptureSnapshot().SemanticModel.TryGetScope(id, out var scope) && scope?.Id == process.ScopeId;
    }

    ValueTask<Operation<SelectionSnapshot>> IDiagramSelection.ClearAsync(ViewGuard expected, CancellationToken cancellationToken) =>
        ((IDiagramSelection)this).SetAsync(new SelectionRequest(SelectionMode.Replace, []), expected, cancellationToken);

    ValueTask<Operation<SelectionSnapshot>> IDiagramSelection.SetAsync(SelectionRequest request, ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => SetHostingSelectionUnderGateAsync(request, expected, cancellationToken), cancellationToken, () => Matches(expected));

    private async ValueTask<Operation<SelectionSnapshot>> SetHostingSelectionUnderGateAsync(SelectionRequest request, ViewGuard expected, CancellationToken cancellationToken) =>
        await PresentHostingTransientUnderGateAsync(await SetHostingSelectionStateAsync(request, expected, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);

    private ValueTask<Operation<SelectionSnapshot>> SetHostingSelectionStateAsync(SelectionRequest request, ViewGuard expected, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!Matches(expected)) return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Stale));
            if (!Enum.IsDefined(request.Mode) || !Enum.IsDefined(request.Representations))
                return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT"));
            var targets = request.Targets.IsDefault ? ImmutableArray<TargetRef>.Empty : request.Targets;
            if (targets.Length > _hostingOptions!.Limits.Targets)
                return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
            if (targets.Any(t => t is null || !TargetExists(t)) || targets.Distinct().Count() != targets.Length ||
                request.Primary is not null && !targets.Contains(request.Primary))
                return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "INVALID_TARGET"));
            var document = _document!.CaptureSnapshot();
            var resolved = new List<TargetRef>();
            TargetRef? primary = null;
            foreach (var target in targets)
            {
                if (!InHostingView(target)) return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Unavailable, reason: "TARGET_UNAVAILABLE"));
                var candidates = target is TargetRef.Visual exact ? new[] { exact } : document.VisualModel.VisualStates
                    .Where(v => NativeOwner(VisualTarget(v)) == NativeOwner(target)).Select(VisualTarget).ToArray();
                if (candidates.Length > 1 && request.Representations == RepresentationPolicy.Exact)
                    return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "TARGET_AMBIGUOUS"));
                if (candidates.Length == 0)
                {
                    // A semantic-only representation can have several hit-test pieces
                    // (for example its header and outline). They select the same owner;
                    // no Scene piece is chosen as a persistent visual representation.
                    if (NativeOwner(target) is not TargetRef.SemanticElement semantic || _currentScene?.Items.Any(item =>
                            item.Origin.SemanticElementId == semantic.Id && item.IsVisible &&
                            item.HitTestPolicy.Mode != Canvas2DHitTestMode.None && Canvas2DSemanticSceneInteractionMetadata.IsInteractionCapable(item)) != true)
                        return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Unavailable, reason: "GEOMETRY_UNAVAILABLE"));
                    resolved.Add(semantic);
                    if (target == request.Primary) primary = semantic;
                    continue;
                }
                resolved.AddRange(candidates);
                if (target == request.Primary)
                {
                    if (candidates.Length != 1) return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "TARGET_AMBIGUOUS"));
                    primary = candidates[0];
                }
            }
            if (resolved.Count > _hostingOptions.Limits.Targets || resolved.Distinct().Count() != resolved.Count)
                return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "INVALID_TARGET"));
            var old = CaptureHostingRepresentations();
            var result = request.Mode == SelectionMode.Replace ? new List<TargetRef>() : old.ToList();
            foreach (var target in resolved)
            {
                if (request.Mode is SelectionMode.Remove or SelectionMode.Toggle && result.Contains(target)) result.Remove(target);
                else if (request.Mode != SelectionMode.Remove && !result.Contains(target)) result.Add(target);
            }
            if (result.Count > _hostingOptions.Limits.Targets) return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
            if (result.Any(t => t is not TargetRef.Visual) && (result.Count != 1 || result[0] is not TargetRef.SemanticElement))
                return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "SELECTION_COMBINATION_UNSUPPORTED"));
            if (primary is not null && !result.Contains(primary)) primary = null;
            if (request.Primary is null && request.Mode != SelectionMode.Replace && _hostingPrimary is { } previous && result.Contains(previous)) primary = previous;
            if (old.SequenceEqual(result) && primary == _hostingPrimary)
                return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.NoChange, _hostingState!.Selection.Value.Value));
            cancellationToken.ThrowIfCancellationRequested();
            var current = EditorState.CaptureSnapshot();
            if (current.ActiveGesture is not null) return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE"));
            var ids = result.OfType<TargetRef.Visual>().Select(v => v.Id).ToImmutableArray();
            var next = new EditorStateSnapshot(ids, current.HoveredObjectId, current.ActiveToolId, current.FocusTargetId,
                current.Viewport, current.ActiveGesture, current.TemporaryFeedback, current.ToolState,
                result.OfType<TargetRef.SemanticElement>().SingleOrDefault()?.Id);
            if (!EditorState.TryUpdateOrdered(current, next, ids)) return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Stale));
            _hostingPrimary = primary;
            _hostingSelectionGeneration = checked(_hostingSelectionGeneration + 1);
            PublishHosting(DiagramNotificationKind.SelectionChanged);
            return ValueTask.FromResult(HostingResult<SelectionSnapshot>(OperationStatus.Succeeded, _hostingState!.Selection.Value.Value, OperationEffect.TransientChanged));
        }
    }
}
