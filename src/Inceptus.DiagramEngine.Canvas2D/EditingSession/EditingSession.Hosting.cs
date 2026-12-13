using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.History;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Runtime.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Runtime.EditorState;
using Inceptus.DiagramEngine.Runtime.History;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private readonly DiagramSessionOptions? _hostingOptions;
    private readonly Guid _sessionIdentity = Guid.NewGuid();
    private Guid _attachmentIdentity;
    private long _emptyGeneration;
    private long _historyGeneration;
    private long _stateVersion;
    private long _attempt;
    private int _admitted;
    private Task _hostingAdmissionTail = Task.CompletedTask;
    private bool _preparing;
    private DocumentRevision? _savedRevision;
    private readonly HashSet<SaveCheckpoint> _saveCheckpoints = [];
    private DiagramState? _hostingState;
    private Inceptus.DiagramEngine.Contracts.Hosting.ValidationSnapshot? _hostingValidation;
    private Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot? _hostingSnapshot;
    private Task? _hostingDisposal;
    internal Func<CancellationToken, ValueTask>? BeforeHostingInstallation { get; set; }

    internal EditingSession(DiagramSessionOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(options.Contributions);
        ArgumentNullException.ThrowIfNull(options.Limits);
        if (!Enum.IsDefined(options.AccessMode)) throw new ArgumentOutOfRangeException(nameof(options));
        options.Limits.Validate();
        ArgumentNullException.ThrowIfNull(options.Preferences);
        ArgumentNullException.ThrowIfNull(options.Preferences.Grid);
        _hostingPreferences = options.Preferences;
        _hostingOptions = options;
        _accessMode = options.AccessMode == NativeAccessMode.Editable ? EditingSessionAccessMode.Editable : EditingSessionAccessMode.ReadOnly;
        _documentId = null!;
        _renderer = null!;
        _pipeline = null!;
        _projectionEngine = null!;
        _activeScopeId = null!;
        _presentationContext = null!;
        _activeScopePath = [];
        _modelProfileCatalog = options.Contributions.Profiles;
        _activeModelProfileViewState = ModelProfileViewStateSnapshot.Empty;
        _activeModelProfileElementViewState = ModelProfileElementViewStateSnapshot.Empty;
        _lastModelProfileState = ModelProfileStateSnapshot.Empty;
        _finalEditorState = EditorStateSnapshot.Empty;
        _finalHistoryStatus = new HistoryStatus(0, false, false);
        ConnectorAnchorPolicyProvider = options.Contributions.AnchorPolicies;
        _documentChangedSubscriber = new EditingSessionDocumentChangedSubscriber(this, _notificationGate);
        _commandProcessor = new CommandProcessor(options.Contributions.CommandHandlers,
            options.Contributions.CommandValidators, historyPolicies: options.Contributions.HistoryPolicies,
            connectorAnchorPolicyProvider: ConnectorAnchorPolicyProvider);
        RefreshHostingState();
    }

    IDiagramDocuments IDiagramSession.Documents => this;
    IDiagramCommands IDiagramSession.Commands => this;
    IDiagramHistory IDiagramSession.History => this;
    IDiagramSelection IDiagramSession.Selection => this;
    IDiagramContexts IDiagramSession.Contexts => this;
    IDiagramProperties IDiagramSession.Properties => this;
    IDiagramActions IDiagramSession.Actions => this;
    IDiagramEditing IDiagramSession.Editing => this;
    IDiagramViewport IDiagramSession.Viewport => this;
    IDiagramNavigation IDiagramSession.Navigation => this;
    IDiagramToolbox IDiagramSession.Toolbox => this;
    IDiagramPresentation IDiagramSession.Presentation => this;
    DiagramState IDiagramSession.CaptureState() { lock (_sync) return _hostingState!; }

    private void RefreshHostingState(bool captureNative = true)
    {
        captureNative |= _document?.Revision != _hostingSnapshot?.Revision || _document?.DocumentId != _hostingSnapshot?.DocumentId;
        var snapshot = captureNative ? _document?.CaptureSnapshot() : _hostingSnapshot;
        if (captureNative) _hostingValidation = null;
        _hostingSnapshot = snapshot;
        var guard = snapshot is null ? null : new DocumentGuard(_sessionIdentity, _attachmentIdentity, snapshot.DocumentId, snapshot.Revision);
        var unavailable = _closed || _closing;
        _hostingState = new DiagramState(_sessionIdentity, _stateVersion,
            _closed ? DiagramLifecycle.Disposed : _closing ? DiagramLifecycle.Closing : snapshot is null ? DiagramLifecycle.Empty : DiagramLifecycle.Active,
            _hostingOptions!.AccessMode,
            new SessionGuards(
                snapshot is null && !unavailable ? Availability<SessionGuard>.Available(new SessionGuard(_sessionIdentity, _emptyGeneration)) : Availability<SessionGuard>.Unavailable("NotEmpty"),
                guard is not null && !unavailable ? Availability<DocumentGuard>.Available(guard) : Availability<DocumentGuard>.Unavailable("NoActiveDocument"),
                guard is not null && !unavailable ? Availability<HistoryGuard>.Available(new HistoryGuard(guard, _historyGeneration)) : Availability<HistoryGuard>.Unavailable("NoActiveHistory")),
            new NativeSaveState(snapshot is null ? default : new Optional<DocumentRevision>(snapshot.Revision),
                _savedRevision is { } saved ? new Optional<DocumentRevision>(saved) : default,
                snapshot is null ? NativeSaveStatus.NoDocument : _savedRevision == snapshot.Revision ? NativeSaveStatus.Clean : NativeSaveStatus.Dirty,
                _saveCheckpoints.Count),
            _history?.CaptureStatus() ?? new HistoryStatus(0, false, false), DiagramRuntimeStatus.NotStarted, DiagramSurfaceStatus.Detached,
            _hostingValidation is { } validation ? Availability<Inceptus.DiagramEngine.Contracts.Hosting.ValidationSnapshot>.Available(validation)
                : Availability<Inceptus.DiagramEngine.Contracts.Hosting.ValidationSnapshot>.Unavailable("NotValidated"));
        _hostingState = _hostingState with
        {
            Preferences = _hostingPreferences,
            Guards = _hostingState.Guards with
            {
                Decoration = guard is not null && !unavailable
                ? Availability<DecorationGuard>.Available(new(guard, _hostingDecorationGeneration, _hostingDecorationRevision))
                : Availability<DecorationGuard>.Unavailable("NoActiveDocument")
            }
        };
        RefreshHostingSurfaceState();
        RefreshHostingInteractionState();
    }

    private Operation<T> HostingResult<T>(OperationStatus status, Optional<T> value = default,
        OperationEffect effect = OperationEffect.None, Optional<CommitReceipt> commit = default,
        string? reason = null, IEnumerable<Diagnostic>? diagnostics = null)
    {
        var items = OperationDiagnostics.Copy(diagnostics, DiagnosticPhase.Command, _hostingOptions!.Limits.OperationDiagnostics);
        if (reason is not null) items = items.Add(new OperationDiagnostic("DIAGRAM_" + reason, DiagnosticSeverity.Error, DiagnosticPhase.Input, reason));
        return new Operation<T>(new OperationId(_sessionIdentity, Interlocked.Increment(ref _attempt)), status,
            value, effect, commit, _stateVersion, items);
    }
    private bool Matches(DocumentGuard guard) => guard.SessionId == _sessionIdentity &&
        guard.AttachmentId == _attachmentIdentity && _document is { } document &&
        guard.DocumentId == document.DocumentId && guard.Revision == document.Revision;
    private bool Matches(DocumentInstallationExpectation expected) => expected switch
    {
        DocumentInstallationExpectation.Empty e => _document is null && e.Guard.SessionId == _sessionIdentity && e.Guard.EmptyGeneration == _emptyGeneration,
        DocumentInstallationExpectation.Active a => Matches(a.Guard),
        _ => false
    };
    private DocumentCapture CaptureHostingDocument() => new(_hostingSnapshot!,
        _hostingState!.Guards.Document.Value.Value, _stateVersion);

    private async ValueTask<Operation<T>> UnderHostingGateAsync<T>(
        Func<ValueTask<Operation<T>>> work, CancellationToken cancellationToken, Func<bool>? admissionGuard = null)
    {
        Task predecessor;
        var turnCompleted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<T>(OperationStatus.Disposed);
            if (cancellationToken.IsCancellationRequested) return HostingResult<T>(OperationStatus.Cancelled);
            if (admissionGuard is not null && !admissionGuard()) return HostingResult<T>(OperationStatus.Stale, reason: "GUARD_STALE");
            if (_admitted >= _hostingOptions!.Limits.QueuedOperations) return HostingResult<T>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
            _admitted++;
            predecessor = _hostingAdmissionTail;
            _hostingAdmissionTail = turnCompleted.Task;
        }
        var entered = false;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        try
        {
            // Cancellation retires at the queued turn, retaining its bounded slot until then.
            await predecessor.ConfigureAwait(false);
            await _commandGate.WaitAsync(linked.Token).ConfigureAwait(false);
            entered = true;
            lock (_sync)
            {
                if (_closing || _closed) return HostingResult<T>(OperationStatus.Disposed);
                if (cancellationToken.IsCancellationRequested) return HostingResult<T>(OperationStatus.Cancelled);
            }
            return await work().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { return HostingResult<T>(OperationStatus.Cancelled); }
        finally
        {
            if (entered) _commandGate.Release();
            lock (_sync) { _admitted--; PulseStateUnderLock(); }
            turnCompleted.TrySetResult();
        }
    }

    Operation<DocumentCapture> IDiagramDocuments.Capture()
    {
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<DocumentCapture>(OperationStatus.Disposed);
            return _document is null ? HostingResult<DocumentCapture>(OperationStatus.Unavailable)
                : HostingResult<DocumentCapture>(OperationStatus.Succeeded, CaptureHostingDocument());
        }
    }

    ValueTask<Operation<DocumentCapture>> IDiagramDocuments.ReplaceAsync(PreparedDocument candidate, ReplacementRequest request, CancellationToken cancellationToken) =>
        ReplaceHostingAsync(candidate, request, cancellationToken: cancellationToken);

    private async ValueTask<Operation<DocumentCapture>> ReplaceHostingAsync(PreparedDocument candidate, ReplacementRequest request, bool ownsPreparation = false, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(request);
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<DocumentCapture>(OperationStatus.Disposed);
            if (!Matches(request.Expected)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "DOCUMENT_INSTALL_STALE");
            if (_editorState?.CaptureSnapshot().ActiveGesture is not null) return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
            if (_preparing && !ownsPreparation) return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
            _preparing = true;
        }
        using var preparationCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        cancellationToken = preparationCancellation.Token;
        try
        {
            if (request.SaveBaseline == NativeLoadBaseline.AcceptedNativeSource && candidate.Origin != PreparedDocumentOrigin.StrictNativeRead)
                return HostingResult<DocumentCapture>(OperationStatus.Rejected);
            // Preparation deliberately occurs outside the canonical installation/command gate.
            var prepared = await new NativeDocumentService(ConnectorAnchorPolicyProvider, _hostingOptions!.Limits.NativeBytes)
                .PrepareAsync(candidate.Document, new NativePreparationOptions(), cancellationToken).ConfigureAwait(false);
            if (prepared.Status != OperationStatus.Succeeded) return HostingResult<DocumentCapture>(prepared.Status);
            var rebuilt = DocumentReconstructor.Reconstruct(candidate.Document, ConnectorAnchorPolicyProvider);
            if (rebuilt.Document is not { } document) return HostingResult<DocumentCapture>(OperationStatus.Rejected, diagnostics: rebuilt.Diagnostics);
            if (request.Presentation.ScopeId is { } scope && scope != document.SemanticModel.RootScopeId &&
                !candidate.Document.SemanticModel.NestedScopes.Any(s => s.Id == scope))
                return HostingResult<DocumentCapture>(OperationStatus.Rejected);
            ConnectorRoutingStatePreparer? sourcePreparer;
            SurfaceLeaseId? sourceSurface;
            lock (_sync) { sourcePreparer = _elementConnectionRoutingPreparer; sourceSurface = _hostingLease; }
            if (sourcePreparer is not null)
            {
                var geometry = await sourcePreparer.PrepareAsync(new(candidate.Document, candidate.Document, [], [], null, false,
                    Inceptus.DiagramEngine.Contracts.Routing.ConnectorRoutingPreparationPurpose.ValidateSavedState), cancellationToken).ConfigureAwait(false);
                if (!geometry.Succeeded) return HostingResult<DocumentCapture>(OperationStatus.Rejected, diagnostics: geometry.Diagnostics);
            }
            if (BeforeHostingInstallation is { } checkpoint) await checkpoint(cancellationToken).ConfigureAwait(false);
            return await UnderHostingGateAsync(async () =>
            {
                lock (_sync)
                {
                    if (!Matches(request.Expected)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "DOCUMENT_INSTALL_STALE");
                    if (sourceSurface is not null && !CurrentLease(sourceSurface)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "SURFACE_RETIRED");
                    if (_editorState?.CaptureSnapshot().ActiveGesture is not null) return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
                }
                await AwaitHostingRuntimeQuiescenceAsync(cancellationToken).ConfigureAwait(false);
                DocumentCapture installed;
                lock (_sync)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!Matches(request.Expected)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "DOCUMENT_INSTALL_STALE");
                    if (sourceSurface is not null && !CurrentLease(sourceSurface)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "SURFACE_RETIRED");
                    if (_editorState?.CaptureSnapshot().ActiveGesture is not null) return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
                    RetireHostingTokens();
                    RetireHostingDecorations();
                    ClearHostingRuntime();
                    _document = document;
                    _documentId = document.DocumentId;
                    _attachmentIdentity = Guid.NewGuid();
                    _emptyGeneration = checked(_emptyGeneration + 1);
                    RenewHostingLease();
                    ConfigureHostingProcessor();
                    _expectedEventRevision = document.Revision;
                    _observedEventRevision = document.Revision;
                    _lastDocumentRevision = document.Revision;
                    _hostingLastCommit = null;
                    _history = new HistoryManager(document);
                    _historyGeneration = checked(_historyGeneration + 1);
                    _editorState = new EditorStateStore(EditorStateSnapshot.Empty);
                    _activeModelProfileElementViewState = ModelProfileElementViewStateSnapshot.Empty;
                    _activeScopeId = request.Presentation.ScopeId ?? document.SemanticModel.RootScopeId;
                    _hostingViewGeneration = checked(_hostingViewGeneration + 1);
                    _presentationContext = new ProcessScopePresentationContext(_activeScopeId);
                    _activeScopePath = [_activeScopeId];
                    _saveCheckpoints.Clear();
                    _savedRevision = request.SaveBaseline == NativeLoadBaseline.AcceptedNativeSource ? document.Revision : null;
                    if (_renderer is not null && _hostingMeasurement is { IsVisible: true } measurement)
                    {
                        var old = EditorState.CaptureSnapshot();
                        EditorState.TryUpdate(old, CopyEditorStateWithViewport(old, Canvas2DViewportNormalizer.Normalize(old.Viewport, measurement.SurfaceSize)));
                    }
                    PublishHosting(DiagramNotificationKind.AttachmentChanged);
                    installed = CaptureHostingDocument();
                }
                // Installation has linearized. Later presentation failure cannot turn it
                // into a cancelled or rejected document replacement.
                try { await SuppressHostingSurfaceAsync().ConfigureAwait(false); }
                catch (Exception exception) when (IsNonFatal(exception)) { FailHostingSurface(exception); }
                lock (_sync)
                {
                    if (!_closing && !_closed && ReferenceEquals(_document, document) && _renderer is not null && _hostingMeasurement?.IsVisible == true)
                        BeginRun(document.CaptureSnapshot(), null, CancellationToken.None);
                    return HostingResult<DocumentCapture>(OperationStatus.Succeeded, installed, OperationEffect.AttachmentChanged);
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return HostingResult<DocumentCapture>(OperationStatus.Cancelled); }
        catch (Exception exception) when (IsNonFatal(exception))
        { return HostingResult<DocumentCapture>(OperationStatus.Unavailable, reason: "DOCUMENT_PREPARATION_FAILED"); }
        finally { if (!ownsPreparation) lock (_sync) { _preparing = false; PulseStateUnderLock(); } }
    }

    ValueTask<Operation<Unit>> IDiagramSession.CloseDocumentAsync(DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(async () =>
        {
            lock (_sync) if (!Matches(expected)) return HostingResult<Unit>(OperationStatus.Stale);
            await AwaitHostingRuntimeQuiescenceAsync(cancellationToken).ConfigureAwait(false);
            lock (_sync)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!Matches(expected)) return HostingResult<Unit>(OperationStatus.Stale);
                RetireHostingAttachment();
                PublishHosting(DiagramNotificationKind.DocumentClosed);
            }
            try { await SuppressHostingSurfaceAsync().ConfigureAwait(false); }
            catch (Exception exception) when (IsNonFatal(exception)) { FailHostingSurface(exception); }
            return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.AttachmentChanged);
        }, cancellationToken);

    private async Task AwaitHostingRuntimeQuiescenceAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task[] pending;
            lock (_sync) pending = [.. _activeRuns.Values];
            if (pending.Length == 0) return;
            await Task.WhenAll(pending).WaitAsync(cancellationToken).ConfigureAwait(false);
            // Completion and tracking retirement are separate transitions. On the
            // browser's single thread, polling completed tasks would starve the
            // continuation that removes them, so await its notification instead.
            Task trackingPulse;
            lock (_sync)
            {
                if (_activeRuns.Count == 0) return;
                trackingPulse = _statePulse.Task;
            }
            await trackingPulse.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void RetireHostingAttachment()
    {
        RetireHostingTokens();
        RetireHostingDecorations();
        ClearHostingRuntime();
        _document = null; _history = null; _editorState = null;
        _activeModelProfileElementViewState = ModelProfileElementViewStateSnapshot.Empty;
        _attachmentIdentity = Guid.Empty; _emptyGeneration = checked(_emptyGeneration + 1);
        _saveCheckpoints.Clear(); _savedRevision = null;
        RenewHostingLease();
        ConfigureHostingProcessor();
    }

    private Task DisposeHostingAsync()
    {
        lock (_sync)
        {
            if (_hostingDisposal is not null) return _hostingDisposal;
            _closing = true;
            PublishHosting(DiagramNotificationKind.SessionClosing);
            _lifetime.Cancel();
            return _hostingDisposal = CompleteHostingDisposalAsync();
        }
    }
    private async Task CompleteHostingDisposalAsync()
    {
        while (true)
        {
            Task pulse;
            lock (_sync) { if (!_preparing && _admitted == 0) break; pulse = _statePulse.Task; }
            await pulse.ConfigureAwait(false);
        }
        if (_hostingSurface is { } surface) await DetachHostingSurfaceAsync(surface).ConfigureAwait(false);
        await _hostingInteractionCleanup.ConfigureAwait(false);
        await _commandGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync)
            {
                RetireHostingAttachment();
                _closed = true;
                PublishHosting(DiagramNotificationKind.SessionDisposed);
                CompleteHostingObservers();
                BeforeHostingInstallation = null;
                _lifetime.Dispose();
            }
        }
        finally { _commandGate.Release(); }
    }
}
