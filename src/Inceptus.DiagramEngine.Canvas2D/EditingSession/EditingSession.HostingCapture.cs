using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private long _hostingDecorationGeneration;
    private long _hostingDecorationRevision;
    private DecorationGuard HostingDecorationGuard() => new(_hostingState!.Guards.Document.Value.Value,
        _hostingDecorationGeneration, _hostingDecorationRevision);
    private bool Matches(DecorationGuard expected) => expected is not null && Matches(expected.Document) &&
        expected.Generation == _hostingDecorationGeneration && expected.ApplicationRevision == _hostingDecorationRevision;
    private void RetireHostingDecorations()
    {
        _decorationInput = null; _decorationInputRevision = 0;
        _hostingDecorationGeneration = checked(_hostingDecorationGeneration + 1);
        _hostingDecorationRevision = 0;
    }
    private sealed class FrozenDecorationProvider(Canvas2DDecorationContent content, DocumentGuard document,
        Contracts.Presentation.PresentationViewContext view, Contracts.Profiles.ModelProfileViewStateSnapshot profiles,
        Contracts.Profiles.ModelProfileElementViewStateSnapshot elements) : ICanvas2DDecorationProvider
    {
        public Canvas2DDecorationContent Compose(Canvas2DDecorationContext context, PropertyMap input) => content;
        internal bool IsCurrent(EditingSession session) => session.Matches(document) && session._presentationContext == view &&
            session._activeModelProfileViewState.Equals(profiles) && session._activeModelProfileElementViewState.Equals(elements);
    }
    private void RetireStaleFrozenDecorations()
    {
        if (_decorationInput?.Provider is not FrozenDecorationProvider frozen || frozen.IsCurrent(this)) return;
        _decorationInput = null;
        _decorationInputRevision = checked(_decorationInputRevision + 1);
        _hostingDecorationGeneration = checked(_hostingDecorationGeneration + 1);
        _decorationComposition = null; _decorationPresentation = null;
        _decorationDiagnostics = []; _decorationResourceFailure = [];
        PublishHosting(DiagramNotificationKind.DecorationsChanged);
    }

    ValueTask<Operation<DecorationReceipt>> IDiagramPresentation.ReplaceDecorationsAsync(
        DecorationBatch decorations, DecorationGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => decorations is null ? ValueTask.FromResult(HostingResult<DecorationReceipt>(OperationStatus.Rejected, reason: "DECORATION_INPUT_INVALID")) :
            ReplaceHostingDecorationsAsync(decorations, expected, cancellationToken), cancellationToken, () => Matches(expected));

    private async ValueTask<Operation<DecorationReceipt>> ReplaceHostingDecorationsAsync(
        DecorationBatch? batch, DecorationGuard expected, CancellationToken cancellationToken)
    {
        Canvas2DDecorationInput? input = null;
        Canvas2DScene? validatedNative = null;
        Canvas2DDecorationComposition? validatedComposition = null;
        long revision;
        lock (_sync)
        {
            if (!Matches(expected)) return HostingResult<DecorationReceipt>(OperationStatus.Stale);
            if (_renderer is null || _currentScene is null || _status != EditingSessionStatus.Ready)
                return HostingResult<DecorationReceipt>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
            if (batch is not null)
            {
                if (batch.ApplicationRevision <= _hostingDecorationRevision || batch.Content is null || batch.Resources is null || batch.ProviderId is null)
                    return HostingResult<DecorationReceipt>(OperationStatus.Rejected, reason: "DECORATION_INPUT_INVALID");
                input = new(batch.ProviderId, new FrozenDecorationProvider(batch.Content, expected.Document,
                    _presentationContext, _activeModelProfileViewState, _activeModelProfileElementViewState), null, batch.Resources);
                var validation = Canvas2DDecorationResourceValidator.Validate(input.Resources, _renderer.Configuration.ImageResources.Keys);
                if (!validation.IsEmpty) return HostingResult<DecorationReceipt>(OperationStatus.Rejected, diagnostics: validation);
                var content = Canvas2DDecorationComposer.Compose(_currentScene, _document!.CaptureSnapshot(), DecorationAttachmentId,
                    _decorationBaseGeneration, batch.ApplicationRevision, input, new Canvas2DDecorationResources(
                        _renderer.Configuration.DefaultFontFamily,
                        _renderer.Configuration.FontResources.Where(f => f.FontWeight == 400 && f.FontStyle == Contracts.Text.TextFontStyle.Normal).Select(f => f.FontFamily),
                        _renderer.Configuration.ImageResources.Keys.Concat(input.Resources.SvgImages.Keys)));
                if (!content.Succeeded) return HostingResult<DecorationReceipt>(OperationStatus.Rejected, diagnostics: content.Diagnostics);
                validatedNative = _currentScene;
                validatedComposition = content;
            }
            revision = checked(_decorationInputRevision + 1);
        }
        var result = await ReplaceDecorationInputAsync(revision, input, validatedNative, validatedComposition, cancellationToken, _lifetime.Token).ConfigureAwait(false);
        lock (_sync)
        {
            if (!result.Accepted) return HostingResult<DecorationReceipt>(result.Status == Canvas2DDecorationUpdateStatus.Cancelled ? OperationStatus.Cancelled :
                result.Status == Canvas2DDecorationUpdateStatus.Rejected ? OperationStatus.Rejected : OperationStatus.Unavailable, diagnostics: result.Diagnostics);
            _hostingDecorationGeneration = checked(_hostingDecorationGeneration + 1);
            if (batch is not null) _hostingDecorationRevision = batch.ApplicationRevision;
            PublishHosting(DiagramNotificationKind.DecorationsChanged);
            return HostingResult<DecorationReceipt>(OperationStatus.Succeeded, new DecorationReceipt(HostingDecorationGuard(),
                result.Status == Canvas2DDecorationUpdateStatus.Presented), OperationEffect.TransientChanged, diagnostics: result.Diagnostics);
        }
    }

    ValueTask<Operation<Unit>> IDiagramPresentation.ClearDecorationsAsync(DecorationGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(async () =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return HostingResult<Unit>(OperationStatus.Stale);
                if (_renderer is null || _currentScene is null)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    _decorationInput = null;
                    _decorationInputRevision = checked(_decorationInputRevision + 1);
                    _hostingDecorationGeneration = checked(_hostingDecorationGeneration + 1);
                    _decorationComposition = null; _decorationPresentation = null;
                    _decorationDiagnostics = []; _decorationResourceFailure = [];
                    PublishHosting(DiagramNotificationKind.DecorationsChanged);
                    return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.TransientChanged);
                }
            }
            var result = await ReplaceHostingDecorationsAsync(null, expected, cancellationToken).ConfigureAwait(false);
            return new Operation<Unit>(result.Id, result.Status, result.Value.HasValue ? new Unit() : default(Optional<Unit>),
                result.Effect, result.Commit, result.StateVersion, result.Diagnostics);
        }, cancellationToken, () => Matches(expected));

    ValueTask<Operation<PresentationCapture>> IDiagramPresentation.CaptureAsync(ViewGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(async () =>
        {
            EditingSessionPipelineArtifacts artifacts;
            Contracts.Documents.DocumentSnapshot document;
            Contracts.EditorState.ViewportSnapshot viewport;
            Rendering.Canvas2DRenderer renderer;
            EditingSessionGeneration generation;
            Contracts.Profiles.ModelProfileViewStateSnapshot profiles;
            Contracts.Profiles.ModelProfileElementViewStateSnapshot elements;
            lock (_sync)
            {
                if (!Matches(expected)) return HostingResult<PresentationCapture>(OperationStatus.Stale);
                if (_renderer is null || _artifacts is null || _currentScene is null || _status != EditingSessionStatus.Ready)
                    return HostingResult<PresentationCapture>(OperationStatus.Unavailable, reason: "PRESENTATION_UNAVAILABLE");
                artifacts = _artifacts; document = _document!.CaptureSnapshot(); renderer = _renderer; generation = _generation;
                viewport = EditorState.CaptureSnapshot().Viewport;
                profiles = _activeModelProfileViewState; elements = _activeModelProfileElementViewState;
            }
            using var captureLifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            var captureCancellation = captureLifetime.Token;
            try
            {
                var rebuilt = await _pipeline.RebuildSceneAsync(document, artifacts, EditorStateSnapshot.Empty, profiles, elements, captureCancellation).ConfigureAwait(false);
                if (rebuilt.Status != EditingSessionPipelineStatus.Succeeded || rebuilt.Scene is null || rebuilt.Artifacts is null ||
                    !rebuilt.Artifacts.IsCompatibleWith(document.DocumentId, document.Revision, expected.Context))
                    return HostingResult<PresentationCapture>(OperationStatus.Failed, diagnostics: rebuilt.Diagnostics);
                using var scene = rebuilt.Scene;
                var resources = await renderer.CaptureExportResourcesAsync(scene.Items, captureCancellation).ConfigureAwait(false);
                lock (_sync)
                {
                    captureCancellation.ThrowIfCancellationRequested();
                    if (!Matches(expected) || _generation != generation || !ReferenceEquals(_renderer, renderer))
                        return HostingResult<PresentationCapture>(OperationStatus.Stale);
                    return HostingResult<PresentationCapture>(OperationStatus.Succeeded, new PresentationCapture(document, expected, viewport,
                        new FrozenPresentationData(rebuilt.Artifacts.ProjectedGraph, rebuilt.Artifacts.LayoutResult, rebuilt.Artifacts.RoutingResult, scene.Items,
                            Canvas2DDecorationComposer.CreateParts(scene, document)), resources));
                }
            }
            catch (Exception exception) when (IsNonFatal(exception) && exception is not OperationCanceledException)
            { return HostingResult<PresentationCapture>(OperationStatus.Failed, reason: "PRESENTATION_CAPTURE_FAILED"); }
        }, cancellationToken, () => Matches(expected));
}
