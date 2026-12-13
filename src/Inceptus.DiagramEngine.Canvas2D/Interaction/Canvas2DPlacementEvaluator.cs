using System.Collections.Immutable;
using System.Diagnostics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Toolbox;

namespace Inceptus.DiagramEngine.Canvas2D.Interaction;

/// <summary>One read-only managed placement evaluation shared by preview and final planning.</summary>
internal sealed partial class Canvas2DPlacementEvaluator
{
    private const string PlacementUnavailable = "TOOLBOX_PLACEMENT_UNAVAILABLE";
    private const string PlacementCandidateFailed = "TOOLBOX_PLACEMENT_CANDIDATE_FAILED";
    private const string PlacementBlocked = "TOOLBOX_PLACEMENT_BLOCKED";
    private const string PlacementOutsideRegion = "TOOLBOX_PLACEMENT_OUTSIDE_REGION";
    internal const string PlacementPreviewId = "inceptus:toolbox-placement-candidate";
    internal Canvas2DPlacementEvaluationMetrics? LastEvaluationMetrics { get; private set; }
    internal static bool IsAuthoritativeReadyState(EditingSessionState state) =>
        !state.IsClosed &&
        state.Status == EditingSessionStatus.Ready &&
        state.CurrentScene is { } scene &&
        scene.DocumentId == state.DocumentId &&
        scene.SourceRevision == state.DocumentRevision &&
        state.ProjectedGraph is not null &&
        state.LayoutResult is not null &&
        state.EditorState.ActiveGesture is null;

    internal bool TryEvaluate(
        EditingSessionState observed,
        Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot document,
        GridSettings? grid,
        IDocumentCreationIdentityProvider identityProvider,
        ToolboxItemId itemId,
        ToolboxPlacementRegistration registration,
        PointD cssPoint,
        out Canvas2DPlacementEvaluation? evaluation,
        out ImmutableArray<Diagnostic> failure)
    {
        var evaluationStarted = Stopwatch.GetTimestamp();
        var allocationStarted = GC.GetAllocatedBytesForCurrentThread();
        LastEvaluationMetrics = null;
        evaluation = null;
        failure = [];
        if (!IsAuthoritativeReadyState(observed) ||
            document.DocumentId != observed.DocumentId ||
            document.Revision != observed.DocumentRevision)
        {
            failure = Failure(
                PlacementUnavailable,
                "Toolbox placement requires a Ready Editing Session with current authoritative artifacts.",
                observed.DocumentId.Value);
            return false;
        }

        PointD scenePoint;
        try
        {
            scenePoint = Canvas2DRenderer.ConvertCssToDocument(
                observed.CurrentScene!,
                cssPoint);
        }
        catch (Exception exception) when (IsNonFatal(exception))
        {
            failure = Failure(
                PlacementUnavailable,
                "The Canvas point could not be converted to an authoritative document position.",
                observed.DocumentId.Value,
                exception);
            return false;
        }

        if (grid is not null)
            scenePoint = GridGeometry.Snap(scenePoint, grid);

        if (!TryResolveCurrentPlacementTarget(observed, document, scenePoint,
                out var documentPoint, out var targetScopeId, out var presentation,
                out var processPlacement, out var processBoundary, out var destinationAllowed) ||
            !observed.TryGetCurrentPresentationInteraction(out var scopeScene) || scopeScene is null)
        {
            failure = Failure(
                PlacementUnavailable,
                "Toolbox placement requires a visible editable Process presentation at this point.",
                observed.DocumentId.Value);
            return false;
        }

        if (!destinationAllowed && registration.PreviewProvider is null)
        {
            failure = Failure(PlacementUnavailable,
                "Toolbox placement requires a visible editable Process presentation at this point.",
                observed.DocumentId.Value);
            return false;
        }

        // Outside a destination, preview geometry remains in Scene coordinates and follows the
        // pointer. It cannot become an attachment target or an executable canonical proposal.
        if (!destinationAllowed)
        {
            documentPoint = scenePoint;
            presentation = null;
        }

        var nodeBodyIds = scopeScene.ProjectedGraph!.Nodes
            .Where(static node => !Canvas2DNodePresentationMetadata.IsBoundaryContainer(node.ProjectedProperties))
            .Select(static node =>
            Canvas2DSceneObjectIdentity.ForProjected(node.Id, "node")).ToHashSet();
        var bodies = observed.CurrentScene!.Items.Where(item =>
            item.IsVisible && !item.Bounds.IsEmpty &&
            item.Origin.ProjectedObjectId is not null && nodeBodyIds.Contains(item.Id) &&
            (item.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) == 0).ToArray();
        var targets = new List<ToolboxPlacementTarget>();
        if (destinationAllowed)
        {
            foreach (var body in bodies)
            {
                if (body.SpatialRegion?.Id == presentation?.Id &&
                    body.Origin.SemanticElementId is { } semanticId &&
                    body.Origin.VisualStateId is { } visualId &&
                    document.SemanticModel.TryGetElement(semanticId, out var semantic) &&
                    semantic is not null &&
                    document.SemanticModel.TryGetScope(semanticId, out var targetScope) &&
                    targetScope?.Id == targetScopeId)
                {
                    targets.Add(new ToolboxPlacementTarget(semanticId, semantic.TypeId,
                        visualId, body.Origin.ProjectedObjectId!,
                        presentation?.MapSceneToLocal(body.Bounds) ??
                        processPlacement?.MapViewToLocal(body.Bounds) ?? body.Bounds));
                }
            }
        }

        var request = new ToolboxPlacementRequest(
            itemId,
            document,
            observed.DocumentRevision,
            documentPoint,
            PreviewIdentities.Instance,
            targetScopeId,
            targets);
        try
        {
            ToolboxPlacementPreview? preview = null;
            ToolboxPlacementCandidate? candidate;
            EditorFeedbackSnapshot? feedback;
            if (registration.PreviewProvider is { } provider)
            {
                var providerStarted = Stopwatch.GetTimestamp();
                preview = provider.Evaluate(new ToolboxPlacementPreviewRequest(itemId, document,
                    documentPoint, targetScopeId, targets));
                var providerElapsed = Stopwatch.GetElapsedTime(providerStarted);
                if (preview is null || preview.ToolboxItemId != itemId)
                {
                    failure = Failure(PlacementCandidateFailed,
                        "The registered Toolbox preview provider returned an invalid proposal.", itemId.Value);
                    return false;
                }

                candidate = preview.AttachmentCandidate;
                var displayedBounds = presentation?.MapLocalToScene(preview.Bounds) ??
                    processPlacement?.MapLocalToView(preview.Bounds) ?? preview.Bounds;
                var diagnostics = preview.Diagnostics.ToBuilder();
                if (!destinationAllowed)
                {
                    diagnostics.Add(Rejection(PlacementOutsideRegion,
                        "Choose an editable destination region for the complete element.", itemId));
                }
                else if (!DocumentGeometryBoundary.Contains(preview.Bounds))
                {
                    if (!diagnostics.Any(static diagnostic => diagnostic.Code == "CMD_VISUAL_STATE_GEOMETRY_INVALID"))
                    {
                        diagnostics.Add(Rejection("CMD_VISUAL_STATE_GEOMETRY_INVALID",
                            "The complete element must remain inside the Document boundary.", itemId));
                    }
                }
                else if ((presentation is not null && !presentation.Bounds.Contains(displayedBounds)) ||
                    (processBoundary is { } boundary && !boundary.Contains(displayedBounds)) ||
                    observed.CurrentScene.Items.Any(item => item.IsVisible &&
                        Canvas2DSemanticSceneInteractionMetadata.BlocksPlacement(item) &&
                        item.Bounds.Intersects(displayedBounds)))
                {
                    diagnostics.Add(Rejection(PlacementOutsideRegion,
                        "The complete element must fit inside the editable destination region.", itemId));
                }

                // Only canonical body items obstruct placement. Labels, connectors, profile
                // decoration and transient feedback never enter this set. Bounds.Intersects
                // rejects positive-area overlap and permits exact boundary contact.
                var collisionStarted = Stopwatch.GetTimestamp();
                var bodiesConsidered = 0;
                var hasCollision = false;
                foreach (var body in bodies)
                {
                    bodiesConsidered++;
                    if ((candidate is null || body.Origin.VisualStateId != candidate.Target.VisualStateId) &&
                        body.Bounds.Intersects(displayedBounds))
                    {
                        hasCollision = true;
                        break;
                    }
                }
                var collisionElapsed = Stopwatch.GetElapsedTime(collisionStarted);
                if (hasCollision)
                {
                    diagnostics.Add(Rejection(PlacementBlocked,
                        "The element overlaps an existing node body.", itemId));
                }

                preview = new ToolboxPlacementPreview(preview.ToolboxItemId, preview.SemanticTypeId,
                    preview.Bounds, preview.Hotspot, preview.Label, preview.LabelPlacement,
                    candidate, preview.IsAllowed && diagnostics.Count == preview.Diagnostics.Length,
                    diagnostics);
                feedback = new EditorFeedbackSnapshot(PlacementPreviewId, displayedBounds, preview);
                LastEvaluationMetrics = new Canvas2DPlacementEvaluationMetrics(
                    bodies.Length, bodiesConsidered, providerElapsed, collisionElapsed,
                    Stopwatch.GetElapsedTime(evaluationStarted),
                    GC.GetAllocatedBytesForCurrentThread() - allocationStarted);
            }
            else
            {
                // Registered tools without the optional preview capability retain their
                // original candidate/factory behavior and never show an invented green body.
                candidate = registration.CandidateProvider?.ResolveCandidate(request);
                feedback = candidate is null ? null : new EditorFeedbackSnapshot(
                    PlacementPreviewId, candidate.FeedbackKind,
                    presentation?.MapLocalToScene(candidate.PreviewBounds) ??
                    processPlacement?.MapLocalToView(candidate.PreviewBounds) ?? candidate.PreviewBounds,
                    properties: candidate.Properties,
                    presentationMode: candidate.FeedbackPresentationMode);
            }

            request = new ToolboxPlacementRequest(itemId, document, observed.DocumentRevision,
                documentPoint, identityProvider, targetScopeId, targets, candidate);
            evaluation = new Canvas2DPlacementEvaluation(request, presentation, feedback,
                preview?.IsAllowed ?? true, preview?.Diagnostics ?? []);
        }
        catch (Exception exception) when (IsNonFatal(exception))
        {
            failure = Failure(PlacementCandidateFailed,
                "The registered Toolbox placement provider could not evaluate a proposal.",
                itemId.Value, exception);
            return false;
        }

        return true;
    }

    private static Diagnostic Rejection(string code, string message, ToolboxItemId itemId) =>
        new(code, DiagnosticSeverity.Error, message, itemId.Value);

    internal static bool TryResolvePlacementTarget(
        Canvas2DScene scene,
        DocumentScopeId activeScopeId,
        PointD scenePoint,
        out PointD processLocalPoint,
        out DocumentScopeId targetScopeId,
        out Canvas2DSpatialRegion? presentation)
    {
        processLocalPoint = default;
        targetScopeId = activeScopeId;
        presentation = null;
        if (scene.Items.Any(item => item.IsVisible &&
            Canvas2DSemanticSceneInteractionMetadata.BlocksPlacement(item) &&
            item.Bounds.Contains(scenePoint)))
        {
            return false;
        }

        var containingInstances = (scene.SpatialPresentationPlan?.Regions ?? [])
            .Where(instance => instance.Bounds.Contains(scenePoint))
            .ToArray();
        if (containingInstances.Length == 1)
        {
            presentation = containingInstances[0];
            processLocalPoint = presentation.MapSceneToLocal(scenePoint);
            return true;
        }

        if (containingInstances.Length != 0 ||
            scene.SpatialPresentationPlan is not null)
        {
            return false;
        }

        processLocalPoint = scenePoint;
        return true;
    }

    private static ImmutableArray<Diagnostic> Failure(
        string code,
        string message,
        string sourceIdentity,
        Exception? exception = null)
    {
        var metadata = exception is null
            ? null
            : new[]
            {
                new KeyValuePair<string, string>(
                    "ExceptionType",
                    exception.GetType().FullName ?? exception.GetType().Name),
            };
        return [
            new Diagnostic(
                code,
                DiagnosticSeverity.Error,
                message,
                sourceIdentity,
                metadata),
        ];
    }

    private static bool IsNonFatal(Exception exception) =>
        exception is not OutOfMemoryException and
        not StackOverflowException and
        not AccessViolationException;

    private sealed class PreviewIdentities : IDocumentCreationIdentityProvider
    {
        internal static PreviewIdentities Instance { get; } = new();
        public DocumentCreationIdentity CreateIdentity() => throw new InvalidOperationException("Placement evaluation cannot allocate persistent identities.");
    }
}

internal sealed record Canvas2DPlacementEvaluationMetrics(
    int ApplicableBodyCount,
    int CollisionBodiesConsidered,
    TimeSpan ProviderElapsed,
    TimeSpan CollisionElapsed,
    TimeSpan EvaluationElapsed,
    long AllocatedBytes);

internal sealed record Canvas2DPlacementEvaluation(
        ToolboxPlacementRequest Request,
        Canvas2DSpatialRegion? Region,
        EditorFeedbackSnapshot? Feedback,
        bool IsAllowed,
        ImmutableArray<Diagnostic> Diagnostics);
