using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.History;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    ValueTask<Operation<CommitReceipt>> IDiagramCommands.ExecuteAsync(ICommand command, DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => ExecuteHostingCommandUnderGateAsync(command, expected, cancellationToken), cancellationToken, () => Matches(expected));

    private async ValueTask<Operation<CommitReceipt>> ExecuteHostingCommandUnderGateAsync(ICommand command, DocumentGuard expected, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!Matches(expected)) return HostingResult<CommitReceipt>(OperationStatus.Stale);
            if (_accessMode == EditingSessionAccessMode.ReadOnly) return HostingResult<CommitReceipt>(OperationStatus.Rejected, reason: "ACCESS_DENIED");
            if (_hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null)
                return HostingResult<CommitReceipt>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
            if (command.TargetDocumentId != expected.DocumentId || command.ExpectedRevision != expected.Revision)
                return HostingResult<CommitReceipt>(OperationStatus.Rejected, reason: "GUARD_STALE");
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var result = await ExecuteCommandUnderGateAsync(command, linked.Token).ConfigureAwait(false);
        // Commit installation precedes asynchronous subscriber delivery. Completion must
        // wait for this revision even when the browser has not dispatched its event yet.
        RecordExpectedEvent(result);
        lock (_sync)
        {
            if (!result.IsCommitted) return HostingResult<CommitReceipt>(MapHistoryStatus(result.Status), diagnostics: result.Diagnostics);
            var commit = RecordHostingCommit(result);
            return HostingResult<CommitReceipt>(OperationStatus.Succeeded, commit, OperationEffect.NativeCommitted | OperationEffect.HistoryChanged, commit, diagnostics: result.Diagnostics);
        }
    }

    private CommitReceipt RecordHostingCommit(HistoryOperationResult result)
    {
        if (_hostingLastCommit is { } prior && prior.AttachmentId == _attachmentIdentity && prior.AfterRevision == result.CommittedRevision) return prior;
        _historyGeneration = checked(_historyGeneration + 1);
        var receipt = new CommitReceipt(_sessionIdentity, _attachmentIdentity, result.DocumentId,
            result.PreviousRevision, result.CommittedRevision!.Value, Guid.NewGuid());
        _hostingLastCommit = receipt;
        PublishHosting(DiagramNotificationKind.DocumentCommitted, receipt);
        if (_hostingPointerReleaseInProgress) RetireHostingInteraction("Completed");
        PruneHostingResources();
        ScheduleHostingExpiry();
        return receipt;
    }
    private static OperationStatus MapHistoryStatus(HistoryOperationStatus status) => status switch
    {
        HistoryOperationStatus.NoChange => OperationStatus.NoChange,
        HistoryOperationStatus.Cancelled => OperationStatus.Cancelled,
        _ => OperationStatus.Rejected
    };

    ValueTask<Operation<CommandAvailability>> IDiagramCommands.CanExecuteAsync(ICommand command, DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return ValueTask.FromResult(HostingResult<CommandAvailability>(OperationStatus.Stale));
                var validation = _commandProcessor.ValidateAdvisory(command, _document!.CaptureSnapshot());
                var diagnostics = OperationDiagnostics.Copy(validation.Diagnostics, DiagnosticPhase.Command,
                    _hostingOptions!.Limits.OperationDiagnostics - (_accessMode == EditingSessionAccessMode.ReadOnly ? 1 : 0));
                if (_accessMode == EditingSessionAccessMode.ReadOnly)
                    diagnostics = diagnostics.Add(new OperationDiagnostic("DIAGRAM_ACCESS_DENIED", DiagnosticSeverity.Error, DiagnosticPhase.Access, "Native editing is read-only."));
                var allowed = _accessMode == EditingSessionAccessMode.Editable && validation.IsValid;
                return ValueTask.FromResult(HostingResult<CommandAvailability>(OperationStatus.Succeeded, new CommandAvailability(allowed, diagnostics)));
            }
        }, cancellationToken, () => Matches(expected));

    ValueTask<Operation<HistoryReceipt>> IDiagramHistory.UndoAsync(HistoryGuard expected, CancellationToken cancellationToken) => RestoreHostingAsync(expected, true, cancellationToken);
    ValueTask<Operation<HistoryReceipt>> IDiagramHistory.RedoAsync(HistoryGuard expected, CancellationToken cancellationToken) => RestoreHostingAsync(expected, false, cancellationToken);
    private ValueTask<Operation<HistoryReceipt>> RestoreHostingAsync(HistoryGuard expected, bool undo, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() => RestoreHostingUnderGateAsync(expected, undo, cancellationToken), cancellationToken,
            () => Matches(expected.Document) && expected.Generation == _historyGeneration);
    private async ValueTask<Operation<HistoryReceipt>> RestoreHostingUnderGateAsync(HistoryGuard expected, bool undo, CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (!Matches(expected.Document) || expected.Generation != _historyGeneration) return HostingResult<HistoryReceipt>(OperationStatus.Stale);
            if (_accessMode == EditingSessionAccessMode.ReadOnly) return HostingResult<HistoryReceipt>(OperationStatus.Rejected, reason: "ACCESS_DENIED");
            if (_hostingInteraction is not null || EditorState.CaptureSnapshot().ActiveGesture is not null)
                return HostingResult<HistoryReceipt>(OperationStatus.Rejected, reason: "INTERACTION_ACTIVE");
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
        var result = undo ? await History.UndoAsync(_commandProcessor, ReplayScopeNavigationUnderCommandGateAsync, linked.Token).ConfigureAwait(false)
            : await History.RedoAsync(_commandProcessor, ReplayScopeNavigationUnderCommandGateAsync, linked.Token).ConfigureAwait(false);
        RecordExpectedEvent(result);
        lock (_sync)
        {
            if (result.IsApplied)
            {
                _historyGeneration = checked(_historyGeneration + 1);
                _hostingViewGeneration = checked(_hostingViewGeneration + 1);
                _hostingSelectionGeneration = checked(_hostingSelectionGeneration + 1);
                PublishHosting(DiagramNotificationKind.HistoryChanged);
                PruneHostingResources(); ScheduleHostingExpiry();
                return HostingResult<HistoryReceipt>(OperationStatus.Succeeded, new HistoryReceipt(_historyGeneration, default), OperationEffect.HistoryChanged | OperationEffect.TransientChanged);
            }
            if (!result.IsCommitted) return HostingResult<HistoryReceipt>(MapHistoryStatus(result.Status), diagnostics: result.Diagnostics);
            var commit = RecordHostingCommit(result);
            return HostingResult<HistoryReceipt>(OperationStatus.Succeeded, new HistoryReceipt(_historyGeneration, commit),
                OperationEffect.NativeCommitted | OperationEffect.HistoryChanged, commit);
        }
    }

    ValueTask<Operation<ValidationSnapshot>> IDiagramDocuments.ValidateAsync(DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return ValueTask.FromResult(HostingResult<ValidationSnapshot>(OperationStatus.Stale));
                var diagnostics = DocumentInvariantValidator.Validate(_document!.CaptureSnapshot(), ConnectorAnchorPolicyProvider, requirePreparedRouting: true);
                ValidationSnapshot validation;
                try
                {
                    validation = new ValidationSnapshot(expected, diagnostics, new Inceptus.DiagramEngine.Runtime.Validation.ModelValidationEngine(_hostingOptions!.Contributions.ModelValidation)
                        .Validate(new Inceptus.DiagramEngine.Contracts.Validation.ModelValidationContext(_document.CaptureSnapshot(), _activeScopeId)).Issues);
                }
                catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
                { return ValueTask.FromResult(HostingResult<ValidationSnapshot>(OperationStatus.Failed, reason: "VALIDATION_FAILED")); }
                cancellationToken.ThrowIfCancellationRequested();
                _hostingValidation = validation;
                PublishHosting(DiagramNotificationKind.ValidationChanged);
                return ValueTask.FromResult(HostingResult<ValidationSnapshot>(OperationStatus.Succeeded, validation, OperationEffect.TransientChanged));
            }
        }, cancellationToken, () => Matches(expected));

    ValueTask<Operation<NativeSaveCapture>> IDiagramDocuments.CaptureNativeSaveAsync(DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(() =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return ValueTask.FromResult(HostingResult<NativeSaveCapture>(OperationStatus.Stale));
                if (_saveCheckpoints.Count >= _hostingOptions!.Limits.SaveCheckpoints)
                    return ValueTask.FromResult(HostingResult<NativeSaveCapture>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
                var bytes = NativeDocumentSerializer.Export(_document!.CaptureSnapshot());
                if (bytes.Length > _hostingOptions.Limits.NativeBytes)
                    return ValueTask.FromResult(HostingResult<NativeSaveCapture>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
                cancellationToken.ThrowIfCancellationRequested();
                var checkpoint = new SaveCheckpoint(expected);
                _saveCheckpoints.Add(checkpoint);
                PublishHosting(DiagramNotificationKind.NativeSaveChanged);
                return ValueTask.FromResult(HostingResult<NativeSaveCapture>(OperationStatus.Succeeded, new NativeSaveCapture(bytes, expected, checkpoint)));
            }
        }, cancellationToken, () => Matches(expected));

    Operation<NativeSaveState> IDiagramDocuments.AcknowledgeSaved(SaveCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<NativeSaveState>(OperationStatus.Disposed);
            if (checkpoint.Document.SessionId != _sessionIdentity || checkpoint.Document.AttachmentId != _attachmentIdentity)
                return HostingResult<NativeSaveState>(OperationStatus.Stale);
            if (checkpoint.Acknowledged) return HostingResult<NativeSaveState>(OperationStatus.NoChange, _hostingState!.NativeSave);
            if (!_saveCheckpoints.Remove(checkpoint)) return HostingResult<NativeSaveState>(OperationStatus.Stale);
            checkpoint.Acknowledged = true;
            if (_savedRevision is null || checkpoint.Document.Revision > _savedRevision.Value) _savedRevision = checkpoint.Document.Revision;
            PublishHosting(DiagramNotificationKind.NativeSaveChanged);
            return HostingResult<NativeSaveState>(OperationStatus.Succeeded, _hostingState!.NativeSave, OperationEffect.TransientChanged);
        }
    }
    Operation<Unit> IDiagramDocuments.ReleaseSaveCheckpoint(SaveCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<Unit>(OperationStatus.Disposed);
            if (checkpoint.Document.SessionId != _sessionIdentity) return HostingResult<Unit>(OperationStatus.Stale);
            if (!_saveCheckpoints.Remove(checkpoint)) return HostingResult<Unit>(OperationStatus.NoChange, new Unit());
            PublishHosting(DiagramNotificationKind.NativeSaveChanged);
            return HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.TransientChanged);
        }
    }

    ValueTask<Operation<Unit>> IDiagramSession.RetryRuntimeAsync(DocumentGuard expected, CancellationToken cancellationToken) =>
        UnderHostingGateAsync(async () =>
        {
            lock (_sync)
            {
                if (!Matches(expected)) return HostingResult<Unit>(OperationStatus.Stale);
                if (_renderer is null || _hostingLease is null || _hostingMeasurement?.IsVisible != true) return HostingResult<Unit>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
            }
            var result = await StartFullRebuildAsync(_document!.CaptureSnapshot(), true, cancellationToken).ConfigureAwait(false);
            return HostingResult<Unit>(result.Succeeded ? OperationStatus.Succeeded : OperationStatus.Unavailable, new Unit(), diagnostics: result.Diagnostics);
        }, cancellationToken);

    async ValueTask<Operation<IdleSnapshot>> IDiagramSession.WaitForIdleAsync(IdleRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var timeout = request.Timeout ?? TimeSpan.FromSeconds(30);
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(5)) return HostingResult<IdleSnapshot>(OperationStatus.Rejected);
        if (request.Stages == 0 || (request.Stages & ~(IdleStages.Session | IdleStages.Runtime | IdleStages.Frame)) != 0 || request.MinimumStateVersion < 0)
            return HostingResult<IdleSnapshot>(OperationStatus.Rejected);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        try
        {
            while (true)
            {
                Task pulse;
                lock (_sync)
                {
                    if (_closing || _closed) return HostingResult<IdleSnapshot>(OperationStatus.Disposed);
                    if (cancellationToken.IsCancellationRequested) return HostingResult<IdleSnapshot>(OperationStatus.Cancelled);
                    if (request.AttachmentId != _attachmentIdentity) return HostingResult<IdleSnapshot>(OperationStatus.Stale);
                    var surfaceRequired = (request.Stages & (IdleStages.Runtime | IdleStages.Frame)) != 0;
                    if (surfaceRequired && (_renderer is null || _hostingLease is null || _hostingMeasurement?.IsVisible != true))
                        return HostingResult<IdleSnapshot>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE");
                    if (surfaceRequired && (_status == EditingSessionStatus.RuntimeFaulted || _hostingSurfaceStatus == DiagramSurfaceStatus.RenderFaulted))
                        return HostingResult<IdleSnapshot>(OperationStatus.Unavailable, reason: "PRESENTATION_FAILED");
                    var runtimeIdle = !surfaceRequired || _activeRuns.Count == 0 && _observedEventRevision >= _expectedEventRevision && _status == EditingSessionStatus.Ready;
                    var frameIdle = !request.Stages.HasFlag(IdleStages.Frame) || _hostingState!.Guards.Geometry.IsAvailable;
                    if (_admitted == 0 && !_preparing && !_hostingInteractionCleanupPending && _stateVersion >= request.MinimumStateVersion && runtimeIdle && frameIdle)
                        return HostingResult<IdleSnapshot>(OperationStatus.Succeeded, new IdleSnapshot(_hostingState!, request.Stages));
                    pulse = _statePulse.Task;
                }
                await pulse.WaitAsync(limit.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (limit.IsCancellationRequested)
        { return HostingResult<IdleSnapshot>(cancellationToken.IsCancellationRequested ? OperationStatus.Cancelled : OperationStatus.TimedOut); }
    }

    ValueTask<Operation<ImmutableArray<DocumentTemplateDescriptor>>> IDiagramDocuments.GetTemplatesAsync(CancellationToken cancellationToken)
    {
        lock (_sync)
        {
            if (_closing || _closed) return ValueTask.FromResult(HostingResult<ImmutableArray<DocumentTemplateDescriptor>>(OperationStatus.Disposed));
            if (cancellationToken.IsCancellationRequested) return ValueTask.FromResult(HostingResult<ImmutableArray<DocumentTemplateDescriptor>>(OperationStatus.Cancelled));
            return ValueTask.FromResult(HostingResult<ImmutableArray<DocumentTemplateDescriptor>>(OperationStatus.Succeeded,
                _hostingOptions!.Contributions.DocumentTemplates.Select(t => t.Descriptor).OrderBy(t => t.TemplateId, StringComparer.Ordinal).ToImmutableArray()));
        }
    }
    async ValueTask<Operation<DocumentCapture>> IDiagramDocuments.CreateAsync(NewDocumentRequest request, DocumentInstallationExpectation expected, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Arguments);
        ArgumentNullException.ThrowIfNull(request.Arguments.Fields);
        lock (_sync)
        {
            if (_closing || _closed) return HostingResult<DocumentCapture>(OperationStatus.Disposed);
            if (!Matches(expected)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "DOCUMENT_INSTALL_STALE");
            if (string.IsNullOrWhiteSpace(request.TemplateId) || request.TemplateId.Length > 256 || request.Arguments.Fields.Count > _hostingOptions!.Limits.ArgumentFields)
                return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
            if (_preparing) return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED");
            _preparing = true;
        }
        try
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifetime.Token);
            linked.Token.ThrowIfCancellationRequested();
            var template = _hostingOptions!.Contributions.DocumentTemplates.SingleOrDefault(t => t.Descriptor.TemplateId == request.TemplateId);
            if (template is null) return HostingResult<DocumentCapture>(OperationStatus.Rejected, reason: "TEMPLATE_UNREGISTERED");
            DocumentTemplateResult result;
            try { result = template.Template.Create(request.Arguments, new HostingCreationIdentities()); }
            catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
            { return HostingResult<DocumentCapture>(OperationStatus.Failed, reason: "TEMPLATE_FAILED"); }
            if (result is not DocumentTemplateResult.Created created)
                return HostingResult<DocumentCapture>(OperationStatus.Rejected, diagnostics: ((DocumentTemplateResult.Rejected)result).Diagnostics);
            var createdSnapshot = created.Document;
            if (createdSnapshot.VisualModel.RoutingScopes is null)
            {
                ConnectorRoutingStatePreparer? preparer;
                SurfaceLeaseId? surface;
                lock (_sync) { preparer = _elementConnectionRoutingPreparer; surface = _hostingLease; }
                if (preparer is null || surface is null) return HostingResult<DocumentCapture>(OperationStatus.Unavailable, reason: "PREPARATION_REQUIRES_SURFACE");
                var geometry = await preparer.PrepareAsync(new(createdSnapshot, createdSnapshot, [], [], null, false,
                    Inceptus.DiagramEngine.Contracts.Routing.ConnectorRoutingPreparationPurpose.InitialConstruction), linked.Token).ConfigureAwait(false);
                if (!geometry.Succeeded) return HostingResult<DocumentCapture>(OperationStatus.Rejected, diagnostics: geometry.Diagnostics);
                lock (_sync) if (!CurrentLease(surface)) return HostingResult<DocumentCapture>(OperationStatus.Stale, reason: "SURFACE_RETIRED");
                createdSnapshot = new(createdSnapshot.SemanticModel, new Inceptus.DiagramEngine.Contracts.Visuals.VisualModelSnapshot(
                    createdSnapshot.DocumentId, createdSnapshot.Revision, createdSnapshot.VisualModel.VisualStates,
                    createdSnapshot.VisualModel.ProfileElementPresentations, geometry.RoutingScopes, geometry.DocumentRoutingStates),
                    createdSnapshot.Metadata, createdSnapshot.Publication);
            }
            var prepared = await new NativeDocumentService(ConnectorAnchorPolicyProvider, _hostingOptions.Limits.NativeBytes)
                .PrepareAsync(createdSnapshot, new NativePreparationOptions(), linked.Token).ConfigureAwait(false);
            if (!prepared.Value.HasValue) return HostingResult<DocumentCapture>(prepared.Status);
            return await ReplaceHostingAsync(prepared.Value.Value,
                new ReplacementRequest(expected, request.Presentation), ownsPreparation: true, cancellationToken: linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _closing) { return HostingResult<DocumentCapture>(OperationStatus.Cancelled); }
        catch (Exception exception) when (IsNonFatal(exception))
        { return HostingResult<DocumentCapture>(OperationStatus.Unavailable, reason: "DOCUMENT_PREPARATION_FAILED"); }
        finally { lock (_sync) { _preparing = false; PulseStateUnderLock(); } }
    }
    private sealed class HostingCreationIdentities : Inceptus.DiagramEngine.Contracts.Creation.IDocumentCreationIdentityProvider
    {
        public Inceptus.DiagramEngine.Contracts.Creation.DocumentCreationIdentity CreateIdentity() =>
            new(new Inceptus.DiagramEngine.Contracts.Primitives.SemanticElementId(Guid.NewGuid().ToString()),
                new Inceptus.DiagramEngine.Contracts.Primitives.VisualStateId(Guid.NewGuid().ToString()));
    }
}
