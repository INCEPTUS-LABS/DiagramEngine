using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Runtime.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Runtime.Layout;
using Inceptus.DiagramEngine.Runtime.Projection;
using Inceptus.DiagramEngine.Runtime.Routing;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private readonly SemaphoreSlim _hostingSurfaceGate = new(1, 1);
    private readonly SemaphoreSlim _hostingInputGate = new(1, 1);
    private IDiagramSurfacePort? _hostingSurface;
    private SurfaceLeaseId? _hostingLease;
    private long _hostingLeaseGeneration;
    private long _hostingMeasurementGeneration;
    private long _hostingFrameNumber;
    private long _hostingPresentationVersion;
    private DiagramBrowserMeasurement? _hostingMeasurement;
    private DiagramSurfaceStatus _hostingSurfaceStatus = DiagramSurfaceStatus.Detached;
    private EditingSessionConfiguration? _hostingConfiguration;
    private Canvas2DInteractionController? _hostingController;
    private FrameSnapshot? _hostingFrame;
    private PresentationViewContext? _hostingFrameContext;
    private DocumentRevision? _hostingRetainedForRevision;
    private CommitReceipt? _hostingLastCommit;

    private sealed class HostingMeasurements(EditingSession owner) : IDiagramSurfaceMeasurements
    {
        public DiagramSurfaceMeasurement? Capture() => owner._hostingLease is { } lease && owner._hostingMeasurement is { } measurement
            ? new(lease, owner._hostingMeasurementGeneration, measurement.Origin, measurement.Size) : null;
    }
    private sealed class HostingDocumentSubscriber(EditingSession owner, Guid attachment) : IDocumentChangedSubscriber
    {
        public ValueTask OnDocumentChangedAsync(DocumentChangedEvent change)
        {
            lock (owner._sync)
            {
                if (owner._closing || owner._closed || owner._attachmentIdentity != attachment || owner._document?.Revision < change.CommittedRevision)
                    return ValueTask.CompletedTask;
                owner.RecordHostingChange(change);
                if (owner._renderer is null || owner._hostingMeasurement?.IsVisible != true)
                {
                    owner._observedEventRevision = change.CommittedRevision;
                    owner._status = EditingSessionStatus.Rebuilding;
                    owner.PulseStateUnderLock();
                    return ValueTask.CompletedTask;
                }
                owner.ObserveDocumentChangedCore(change);
            }
            return ValueTask.CompletedTask;
        }
    }
    private void ConfigureHostingProcessor()
    {
        var contributions = _hostingOptions!.Contributions;
        _commandProcessor = _elementConnectionRoutingPreparer is { } preparer
            ? new CommandProcessor(contributions.CommandHandlers, contributions.CommandValidators,
                [new HostingDocumentSubscriber(this, _attachmentIdentity)], contributions.HistoryPolicies, ConnectorAnchorPolicyProvider, preparer)
            : new CommandProcessor(contributions.CommandHandlers, contributions.CommandValidators,
                [new HostingDocumentSubscriber(this, _attachmentIdentity)], contributions.HistoryPolicies, ConnectorAnchorPolicyProvider);
    }
    private EditingSessionConfiguration CreateHostingConfiguration()
    {
        var c = _hostingOptions!.Contributions;
        var p = c.Pipeline ?? throw new InvalidOperationException("No presentation pipeline is registered.");
        return new EditingSessionConfiguration(new ProjectionEngine(p.Projection, c.PresentationViews),
            new LayoutEngine(p.Layout), p.LayoutAlgorithm, new RoutingEngine(p.Routing), p.RoutingAlgorithm,
            new Canvas2DSceneBuilder(contributors: p.Scene), commandHandlers: c.CommandHandlers,
            commandValidators: c.CommandValidators, historyPolicies: c.HistoryPolicies,
            connectorAnchorPolicyProvider: c.AnchorPolicies, modelProfileCatalog: c.Profiles,
            routingInputPreparer: p.RoutingInputs).WithAccessMode(_accessMode);
    }
    private void RenewHostingLease()
    {
        _hostingLease = _hostingSurface is null ? null : new SurfaceLeaseId(_sessionIdentity, _attachmentIdentity, checked(++_hostingLeaseGeneration));
        _hostingFrame = null;
        HostingSurfaceMeasurements = _hostingSurface is null ? null : new HostingMeasurements(this);
    }
    private bool CurrentSurface(IDiagramSurfacePort port) => !_closing && !_closed && _hostingLease is not null && ReferenceEquals(port, _hostingSurface);
    private bool CurrentLease(SurfaceLeaseId lease) => ReferenceEquals(lease, _hostingLease) && lease.AttachmentId == _attachmentIdentity;
    internal bool OwnsHostingSurface(IDiagramSurfacePort port) { lock (_sync) return CurrentSurface(port); }
    internal void ReportHostingSurfaceInitializationFailure(Exception exception)
    {
        lock (_sync)
            if (!_closing && !_closed && _hostingSurface is null) FailHostingSurface(exception);
    }

    internal async ValueTask<Operation<Unit>> AttachHostingSurfaceAsync(IDiagramSurfacePort port, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(port);
        await _hostingSurfaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                if (_closing || _closed) return HostingResult<Unit>(OperationStatus.Disposed);
                if (_hostingSurface is not null)
                {
                    PublishHosting(DiagramNotificationKind.SurfaceChanged, reason: "DIAGRAM_SURFACE_ALREADY_ATTACHED");
                    return HostingResult<Unit>(OperationStatus.Rejected, reason: "SURFACE_ALREADY_ATTACHED");
                }
                if (_hostingOptions!.Contributions.Pipeline is null) return HostingResult<Unit>(OperationStatus.Unavailable, reason: "PIPELINE_UNREGISTERED");
                _hostingSurface = port;
                RenewHostingLease();
                _hostingSurfaceStatus = DiagramSurfaceStatus.Attaching;
                PublishHosting(DiagramNotificationKind.SurfaceChanged);
            }
            return await UpdateHostingSurfaceCoreAsync(port, cancellationToken).ConfigureAwait(false);
        }
        finally { _hostingSurfaceGate.Release(); }
    }

    internal async ValueTask<Operation<Unit>> UpdateHostingSurfaceAsync(IDiagramSurfacePort port, CancellationToken cancellationToken = default)
    {
        await _hostingSurfaceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try { return await UpdateHostingSurfaceCoreAsync(port, cancellationToken).ConfigureAwait(false); }
        finally { _hostingSurfaceGate.Release(); }
    }
    private async ValueTask<Operation<Unit>> UpdateHostingSurfaceCoreAsync(IDiagramSurfacePort port, CancellationToken cancellationToken, bool commandGateHeld = false)
    {
        lock (_sync) if (!CurrentSurface(port)) return HostingResult<Unit>(OperationStatus.Stale);
        if (!commandGateHeld) await _commandGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var measured = await port.MeasureAsync(cancellationToken).ConfigureAwait(false);
            bool sizeChanged;
            lock (_sync)
            {
                if (!CurrentSurface(port)) return HostingResult<Unit>(OperationStatus.Stale);
                if (measured == _hostingMeasurement && _renderer is not null)
                    return HostingResult<Unit>(OperationStatus.NoChange, new Unit());
                sizeChanged = measured.Size != _hostingMeasurement?.Size || measured.DevicePixelRatio != _hostingMeasurement?.DevicePixelRatio;
                _hostingMeasurement = measured;
                _hostingMeasurementGeneration = checked(_hostingMeasurementGeneration + 1);
                if (sizeChanged)
                {
                    _surfaceGeneration = checked(_surfaceGeneration + 1);
                    _presentedGeneration = null; _hostingFrame = null; _hostingPan = null;
                    if (_hostingInteraction is not null) RetireHostingInteraction("SurfaceChanged");
                }
                _hostingSurfaceStatus = measured.IsVisible ? DiagramSurfaceStatus.Resizing : DiagramSurfaceStatus.ZeroSize;
                PublishHosting(DiagramNotificationKind.AnchorMappingChanged);
            }
            if (!sizeChanged && _renderer is not null && _hostingFrame is not null)
            {
                lock (_sync) { _hostingSurfaceStatus = DiagramSurfaceStatus.Available; PublishHosting(DiagramNotificationKind.AnchorMappingChanged); }
                return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.SurfaceChanged);
            }
            if (!measured.IsVisible)
            {
                CancelRun(_runCancellation);
                await AwaitAllPipelineRunsAsync().ConfigureAwait(false);
                await SuppressHostingSurfaceAsync().ConfigureAwait(false);
                return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.SurfaceChanged);
            }
            if (_renderer is null)
            {
                var initialized = await port.Renderer.InitializeAsync(port.CanvasId, measured.SurfaceSize, cancellationToken).ConfigureAwait(false);
                if (!initialized.Succeeded) return FailHostingSurface(initialized.Diagnostics);
                lock (_sync)
                {
                    if (!CurrentSurface(port)) return HostingResult<Unit>(OperationStatus.Stale);
                    _renderer = port.Renderer;
                    _hostingConfiguration = CreateHostingConfiguration();
                    _pipeline = new EditingSessionPipeline(_hostingConfiguration, _renderer);
                    _projectionEngine = _hostingConfiguration.ProjectionEngine;
                    _elementConnectionRoutingPreparer = new(_hostingConfiguration, _renderer);
                    ConfigureHostingProcessor();
                    var c = _hostingOptions!.Contributions;
                    _hostingController = new Canvas2DInteractionController(this, connectionCreationCatalog: c.Connections,
                        creationIdentityProvider: new HostingCreationIdentities(), endpointReconnectionCatalog: c.Reconnection, spatialEditPlanners: c.SpatialEdits,
                        gridSnapEligibility: c.Pipeline!.GridSnapEligibility);
                }
            }
            else if (sizeChanged)
            {
                await SuppressHostingSurfaceAsync().ConfigureAwait(false);
                await _rendererGate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    var resized = await _renderer.ResizeAsync(measured.SurfaceSize, cancellationToken).ConfigureAwait(false);
                    if (!resized.Succeeded) return FailHostingSurface(resized.Diagnostics);
                }
                finally { _rendererGate.Release(); }
            }
            if (_document is not null)
            {
                var validation = await ValidateHostingSavedGeometryAsync(_document.CaptureSnapshot(), cancellationToken).ConfigureAwait(false);
                if (!validation.IsEmpty)
                {
                    lock (_sync) { _status = EditingSessionStatus.RuntimeFaulted; _runtimeDiagnostics = validation; PublishHosting(DiagramNotificationKind.RuntimeChanged); }
                    await SuppressHostingSurfaceAsync().ConfigureAwait(false);
                    return HostingResult<Unit>(OperationStatus.Unavailable, diagnostics: validation);
                }
                lock (_sync)
                {
                    var old = EditorState.CaptureSnapshot();
                    var viewport = Canvas2DViewportNormalizer.Normalize(old.Viewport, measured.SurfaceSize);
                    EditorState.TryUpdate(old, CopyEditorStateWithViewport(old, viewport));
                    if (sizeChanged) _hostingViewportGeneration++;
                }
                if (_currentScene is null || _currentScene.SourceRevision != _document.Revision || sizeChanged)
                    await StartFullRebuildAsync(_document.CaptureSnapshot(), true, cancellationToken).ConfigureAwait(false);
                else await RenderCurrentCoreAsync(cancellationToken).ConfigureAwait(false);
            }
            else await SuppressHostingSurfaceAsync().ConfigureAwait(false);
            lock (_sync)
            {
                _hostingSurfaceStatus = _presentationDiagnostics.IsEmpty ? DiagramSurfaceStatus.Available : DiagramSurfaceStatus.RenderFaulted;
                PublishHosting(DiagramNotificationKind.SurfaceChanged);
                return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.SurfaceChanged);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return HostingResult<Unit>(OperationStatus.Cancelled); }
        catch (Exception exception) when (IsNonFatal(exception)) { return FailHostingSurface(exception); }
        finally { if (!commandGateHeld) _commandGate.Release(); }
    }

    private Operation<Unit> FailHostingSurface(Exception exception) => FailHostingSurface(
        [new Diagnostic("DIAGRAM_SURFACE_FAILED", DiagnosticSeverity.Error, "The browser surface failed: " + exception.GetType().Name)]);
    private Operation<Unit> FailHostingSurface(IEnumerable<Diagnostic> diagnostics)
    {
        lock (_sync)
        {
            _presentationDiagnostics = diagnostics.ToImmutableArray();
            _presentedGeneration = null;
            _hostingFrame = null;
            _hostingSurfaceStatus = DiagramSurfaceStatus.RenderFaulted;
            PublishHosting(DiagramNotificationKind.SurfaceChanged);
            return HostingResult<Unit>(OperationStatus.Unavailable, diagnostics: diagnostics);
        }
    }
    private async ValueTask<ImmutableArray<Diagnostic>> ValidateHostingSavedGeometryAsync(DocumentSnapshot snapshot, CancellationToken cancellationToken)
    {
        if (_elementConnectionRoutingPreparer is null) return [];
        var result = await _elementConnectionRoutingPreparer.PrepareAsync(new(snapshot, snapshot, [], [], null, false,
            ConnectorRoutingPreparationPurpose.ValidateSavedState), cancellationToken).ConfigureAwait(false);
        return result.Succeeded ? [] : result.Diagnostics;
    }

    private ValueTask SuppressHostingSurfaceAsync(EditingSessionGeneration? generation = null) =>
        PrepareHostingPresentationAsync(generation, allowRetention: false);

    private async ValueTask PrepareHostingPresentationAsync(EditingSessionGeneration? generation,
        bool allowRetention)
    {
        IDiagramSurfacePort? port;
        long version;
        long lease;
        DiagramSurfacePresentation presentation;
        lock (_sync)
        {
            if (generation is { } expected && (expected != _generation || _hostingLease is null || _closing || _closed)) return;
            port = _hostingSurface;
            if (port is null) return;
            // Retention keeps the last completed pixels only. The new generation must
            // finish before RefreshHostingInteractionState can expose a geometry guard.
            var retain = allowRetention && _hostingLease is not null && _hostingMeasurement?.IsVisible == true &&
                _presentationDiagnostics.IsEmpty && _document is { } document &&
                _hostingFrameContext == _presentationContext && _hostingFrame is { } frame &&
                frame.Document.AttachmentId == _attachmentIdentity && frame.Document.DocumentId == document.DocumentId &&
                (frame.Document.Revision == document.Revision || _hostingRetainedForRevision == document.Revision);
            presentation = retain ? DiagramSurfacePresentation.Retained : DiagramSurfacePresentation.Hidden;
            if (!retain) { _hostingFrame = null; _hostingRetainedForRevision = null; }
            version = ++_hostingPresentationVersion;
            lease = _hostingLease?.Generation ?? 0;
        }
        await port.PresentAsync(presentation, lease, version, CancellationToken.None).ConfigureAwait(false);
    }
    private async ValueTask CompleteHostingFrameAsync(EditingSessionGeneration generation)
    {
        IDiagramSurfacePort? port;
        SurfaceLeaseId? lease;
        long version;
        bool available;
        lock (_sync)
        {
            port = _hostingSurface; lease = _hostingLease;
            if (port is null || lease is null || generation != _generation) return;
            available = !_closing && !_closed && _document is not null && _hostingMeasurement?.IsVisible == true &&
                _presentedGeneration == generation && _currentScene?.SourceRevision == _document.Revision && _presentationDiagnostics.IsEmpty;
            version = ++_hostingPresentationVersion;
        }
        await port.PresentAsync(available ? DiagramSurfacePresentation.Available : DiagramSurfacePresentation.Hidden,
            lease.Generation, version, CancellationToken.None).ConfigureAwait(false);
        lock (_sync)
        {
            if (!CurrentSurface(port) || !CurrentLease(lease) || generation != _generation || version != _hostingPresentationVersion) return;
            if (available) UpdateHostingContentGeneration();
            _hostingSurfaceStatus = _presentationDiagnostics.IsEmpty ? DiagramSurfaceStatus.Available : DiagramSurfaceStatus.RenderFaulted;
            _hostingFrame = available ? new(new(_sessionIdentity, _attachmentIdentity, _document!.DocumentId, _document.Revision),
                _hostingContentGeneration, _hostingViewportGeneration, ++_hostingFrameNumber) : null;
            _hostingFrameContext = available ? _presentationContext : null;
            _hostingRetainedForRevision = null;
            if (!available && !_presentationDiagnostics.IsEmpty)
            {
                RetireHostingInteraction("RenderFailed");
                // A failed pointer-down frame can precede issuance of an interaction token.
                // Cleanup still owns the controller feedback, browser capture and cursor.
                QueueHostingInteractionCleanup();
            }
            PublishHosting(available ? DiagramNotificationKind.FrameCompleted : DiagramNotificationKind.SurfaceChanged);
        }
    }

    internal async ValueTask DetachHostingSurfaceAsync(IDiagramSurfacePort port)
    {
        long version;
        lock (_sync)
        {
            if (!ReferenceEquals(port, _hostingSurface)) return;
            _hostingLease = null; _presentedGeneration = null; _hostingFrame = null;
            _hostingSurfaceStatus = DiagramSurfaceStatus.Detached;
            version = ++_hostingPresentationVersion;
            RetireHostingTokens();
            PublishHosting(DiagramNotificationKind.SurfaceChanged);
        }
        try { await port.PresentAsync(DiagramSurfacePresentation.Hidden, 0, version, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception exception) when (IsNonFatal(exception)) { /* Disposal below still retires the surface. */ }
        await _hostingSurfaceGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync) if (!ReferenceEquals(port, _hostingSurface)) return;
            await _hostingInputGate.WaitAsync().ConfigureAwait(false);
            try
            {
                if (_hostingController is { } controller) await controller.DisposeAsync().ConfigureAwait(false);
                _hostingController = null;
                await _commandGate.WaitAsync().ConfigureAwait(false);
                try
                {
                    await AwaitAllPipelineRunsAsync().ConfigureAwait(false);
                    await _rendererGate.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        lock (_sync)
                        {
                            ClearHostingRuntime();
                            _hostingSurface = null; _hostingMeasurement = null; HostingSurfaceMeasurements = null;
                            _renderer = null!; _pipeline = null!; _elementConnectionRoutingPreparer = null;
                            _hostingConfiguration = null;
                            ConfigureHostingProcessor();
                            if (!_closed) PublishHosting(DiagramNotificationKind.SurfaceChanged);
                        }
                        try { await port.Renderer.DisposeAsync().ConfigureAwait(false); }
                        finally { await port.DisposeAsync().ConfigureAwait(false); }
                    }
                    finally { _rendererGate.Release(); }
                }
                finally { _commandGate.Release(); }
            }
            finally { _hostingInputGate.Release(); }
        }
        finally { _hostingSurfaceGate.Release(); }
    }
    private void ClearHostingRuntime()
    {
        _hostingPan = null; _hostingPlacementPress = null;
        CancelRun(_runCancellation);
        _generation = new(checked(_generation.Value + 1));
        _currentScene?.Dispose();
        if (!ReferenceEquals(_currentScene, _lastKnownGoodScene)) _lastKnownGoodScene?.Dispose();
        if (!ReferenceEquals(_activeGestureFallbackScene, _currentScene) && !ReferenceEquals(_activeGestureFallbackScene, _lastKnownGoodScene)) _activeGestureFallbackScene?.Dispose();
        _currentScene = null; _lastKnownGoodScene = null; _activeGestureFallbackScene = null;
        _artifacts = null; _compatibleArtifacts = null; _nodeLayoutHistory = [];
        _hostingContentGeometry = null;
        _decorationBaseScene = null; _decorationBaseGeneration = 0;
        _decorationComposition = null; _decorationPresentation = null;
        _decorationDiagnostics = []; _decorationResourceFailure = [];
        _inactiveScopeViews.Clear(); _inactiveScopeArtifacts.Clear();
        _pendingPanPresentation = null; _presentedGeneration = null; _hostingFrame = null;
        _runtimeDiagnostics = []; _presentationDiagnostics = [];
        _status = EditingSessionStatus.Rebuilding;
    }

    private void RefreshHostingSurfaceState()
    {
        if (_hostingState is null) return;
        var runtime = _renderer is null || _document is null ? DiagramRuntimeStatus.NotStarted : _status switch
        {
            EditingSessionStatus.Ready => DiagramRuntimeStatus.Ready,
            EditingSessionStatus.RuntimeFaulted => DiagramRuntimeStatus.RuntimeFaulted,
            _ => DiagramRuntimeStatus.Rebuilding
        };
        var surface = _hostingLease is { } lease && _hostingMeasurement is { } measurement
            ? Availability<SurfaceSnapshot>.Available(new(lease, measurement.Size, measurement.Origin, measurement.DevicePixelRatio,
                _hostingMeasurementGeneration, _hostingFrame is { } frame ? Availability<FrameSnapshot>.Available(frame) : Availability<FrameSnapshot>.Unavailable("NoCurrentFrame")))
            : Availability<SurfaceSnapshot>.Unavailable("SurfaceDetached");
        _hostingState = _hostingState with
        {
            Runtime = runtime,
            Surface = _hostingSurfaceStatus,
            SurfaceInfo = surface,
            RuntimeDiagnostics = OperationDiagnostics.Copy(_runtimeDiagnostics, DiagnosticPhase.Runtime, _hostingOptions!.Limits.OperationDiagnostics),
            SurfaceDiagnostics = OperationDiagnostics.Copy(_presentationDiagnostics, DiagnosticPhase.Surface, _hostingOptions.Limits.OperationDiagnostics)
        };
    }
    private void RecordHostingChange(DocumentChangedEvent change)
    {
        if (_hostingLastCommit is { } prior && prior.AttachmentId == _attachmentIdentity && prior.AfterRevision >= change.CommittedRevision) return;
        _hostingLastCommit = new(_sessionIdentity, _attachmentIdentity, change.DocumentId, change.PreviousRevision, change.CommittedRevision, Guid.NewGuid());
        _historyGeneration++;
        PublishHosting(DiagramNotificationKind.DocumentCommitted, _hostingLastCommit);
        if (_hostingPointerReleaseInProgress) RetireHostingInteraction("Completed");
        PruneHostingResources(); ScheduleHostingExpiry();
    }
}
