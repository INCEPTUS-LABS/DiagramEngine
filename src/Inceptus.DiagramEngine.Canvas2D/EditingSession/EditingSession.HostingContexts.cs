using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession : IDiagramContexts
{
    internal TimeProvider HostingTimeProvider { get; set; } = TimeProvider.System;
    private ITimer? _hostingTokenTimer;
    private readonly Dictionary<ContextToken, ContextSnapshot> _hostingContexts = [];
    private readonly Dictionary<ActionToken, HostingActionEntry> _hostingActions = [];
    private readonly Dictionary<PropertyEditToken, HostingPropertyEntry> _hostingProperties = [];
    private InteractionToken? _hostingInteraction;
    private Task _hostingInteractionCleanup = Task.CompletedTask;
    private bool _hostingInteractionCleanupPending;
    private sealed record HostingActionEntry(NativeActionRegistration Registration, NativeActionDefinition Definition, string QueryKey);
    private sealed record HostingPropertyEntry(NativePropertyRegistration Registration, NativePropertyDefinition Definition);

    private bool Expired(long started, TimeSpan lifetime) => HostingTimeProvider.GetElapsedTime(started) >= lifetime;
    private bool CapturedMatches(CapturedTargetContext captured, bool requireFrame = true) => Matches(captured.Document) &&
        (captured.View is null || Matches(captured.View)) && (captured.Selection is null || Matches(captured.Selection)) &&
        (captured.Geometry is null || (requireFrame ? Matches(captured.Geometry) : HostingGeometryStillCurrent(captured.Geometry))) && captured.Targets.All(TargetExists) &&
        (captured.ActualPart is null || captured.ActualPart.Geometry.View.Document.SessionId == captured.Document.SessionId &&
            captured.ActualPart.Geometry.View.Document.AttachmentId == captured.Document.AttachmentId &&
            captured.ActualPart.Geometry.View.Document.DocumentId == captured.Document.DocumentId &&
            captured.ActualPart.Geometry.View.Document.Revision == captured.Document.Revision &&
            captured.Targets.Any(t => t == captured.ActualPart.Target || NativeOwner(t) == NativeOwner(captured.ActualPart.Target)));
    private string? ContextFailure(ContextToken token)
    {
        if (token.SessionId != _sessionIdentity || token.AttachmentId != _attachmentIdentity) return "GUARD_STALE";
        if (Expired(token.IssuedAt, token.Lifetime)) return "TOKEN_EXPIRED";
        return token.Retired || !_hostingContexts.ContainsKey(token) || !CapturedMatches(token.Captured) ? "GUARD_STALE" : null;
    }
    private void RetireContext(ContextToken token)
    {
        token.Retired = true;
        _hostingContexts.Remove(token);
        foreach (var action in _hostingActions.Keys.Where(a => ReferenceEquals(a.Context, token)).ToArray())
        { action.Retired = true; _hostingActions.Remove(action); }
    }
    private void PruneHostingResources()
    {
        foreach (var context in _hostingContexts.Keys.ToArray())
            if (Expired(context.IssuedAt, context.Lifetime) || !CapturedMatches(context.Captured, requireFrame: false)) RetireContext(context);
        foreach (var action in _hostingActions.Keys.ToArray())
            if (Expired(action.IssuedAt, action.Lifetime) ||
                action.View is not null && !Matches(action.View) || action.Selection is not null && !Matches(action.Selection) ||
                action.Geometry is not null && !HostingGeometryStillCurrent(action.Geometry) || action.History is not null &&
                (!Matches(action.History.Document) || action.History.Generation != _historyGeneration))
            { action.Retired = true; _hostingActions.Remove(action); }
        foreach (var edit in _hostingProperties.Keys.ToArray())
            if (Expired(edit.IssuedAt, edit.Lifetime) || !Matches(edit.Document) || edit.Geometry is not null && !HostingGeometryStillCurrent(edit.Geometry))
            { edit.Retired = true; _hostingProperties.Remove(edit); }
        if (_hostingInteraction is { } interaction && (Expired(interaction.IssuedAt, _hostingOptions!.Limits.InteractionLifetime) ||
            Expired(interaction.LastProgressAt, _hostingOptions.Limits.InteractionInactivity) || !Matches(interaction.View)))
            RetireHostingInteraction(Matches(interaction.View) ? "Expired" : "Stale");
    }
    private void ScheduleHostingExpiry()
    {
        if (_closing || _closed) return;
        var delays = _hostingContexts.Keys.Select(t => t.Lifetime - HostingTimeProvider.GetElapsedTime(t.IssuedAt))
            .Concat(_hostingActions.Keys.Select(t => t.Lifetime - HostingTimeProvider.GetElapsedTime(t.IssuedAt)))
            .Concat(_hostingProperties.Keys.Select(t => t.Lifetime - HostingTimeProvider.GetElapsedTime(t.IssuedAt))).ToList();
        if (_hostingInteraction is { } interaction)
        {
            delays.Add(_hostingOptions!.Limits.InteractionLifetime - HostingTimeProvider.GetElapsedTime(interaction.IssuedAt));
            delays.Add(_hostingOptions.Limits.InteractionInactivity - HostingTimeProvider.GetElapsedTime(interaction.LastProgressAt));
        }
        var delay = delays.Count == 0 ? Timeout.InfiniteTimeSpan : delays.Min();
        if (delay != Timeout.InfiniteTimeSpan && delay <= TimeSpan.Zero) delay = TimeSpan.FromTicks(1);
        _hostingTokenTimer ??= HostingTimeProvider.CreateTimer(static state => ((EditingSession)state!).OnHostingExpiry(), this,
            Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _hostingTokenTimer.Change(delay, Timeout.InfiniteTimeSpan);
    }
    private void OnHostingExpiry()
    {
        lock (_sync)
        {
            if (_closing || _closed) return;
            PruneHostingResources();
            ScheduleHostingExpiry();
        }
    }
    private void RetireHostingInteraction(string reason, bool queueCleanup = true)
    {
        if (_hostingInteraction is not { } interaction) return;
        interaction.Retired = true;
        _hostingInteraction = null;
        if (_editorState is not null)
        {
            var old = EditorState.CaptureSnapshot();
            var next = new EditorStateSnapshot(old.Selection, old.HoveredObjectId, null, old.FocusTargetId,
                old.Viewport, temporaryFeedback: [], semanticSceneSelection: old.SemanticSceneSelection);
            EditorState.TryUpdate(old, next);
        }
        PublishHosting(DiagramNotificationKind.InteractionEnded, endedInteraction: interaction, reason: reason);
        if (queueCleanup) QueueHostingInteractionCleanup(resetCursor: reason != "Completed");
    }
    private void QueueHostingInteractionCleanup(bool resetCursor = true)
    {
        if (!_hostingInteractionCleanupPending && _hostingController is { } controller && _hostingSurface is { } port)
        {
            _hostingInteractionCleanupPending = true;
            _hostingInteractionCleanup = CompleteHostingInteractionCleanupAsync(controller, port, resetCursor);
        }
    }
    private async Task CompleteHostingInteractionCleanupAsync(Inceptus.DiagramEngine.Canvas2D.Interaction.Canvas2DInteractionController controller, IDiagramSurfacePort port, bool resetCursor)
    {
        await Task.Yield();
        await _hostingInputGate.WaitAsync().ConfigureAwait(false);
        try
        {
            lock (_sync) if (!ReferenceEquals(controller, _hostingController) || _hostingInteraction is not null || !CurrentSurface(port)) return;
            await controller.CancelActiveGestureAsync(CancellationToken.None).ConfigureAwait(false);
            _hostingPan = null;
            _hostingPlacementPress = null;
            if (_hostingCapture > 0) await port.ReleaseCaptureAsync(_hostingCapture, CancellationToken.None).ConfigureAwait(false);
            _hostingCapture = 0;
            if (resetCursor) await port.SetCursorAsync("default", CancellationToken.None).ConfigureAwait(false);
            await UnderHostingTransientGateAsync(() => ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Succeeded, new Unit(), OperationEffect.TransientChanged)), CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception) when (IsNonFatal(exception)) { lock (_sync) if (!_closing && !_closed) FailHostingSurface(exception); }
        finally { _hostingInputGate.Release(); lock (_sync) { _hostingInteractionCleanupPending = false; PulseStateUnderLock(); } }
    }
    private void RetireHostingTokens()
    {
        foreach (var context in _hostingContexts.Keys.ToArray()) RetireContext(context);
        foreach (var edit in _hostingProperties.Keys) edit.Retired = true;
        _hostingProperties.Clear();
        if (_hostingInteraction is { } interaction) interaction.Retired = true;
        _hostingInteraction = null;
        _hostingPrimary = null;
        _hostingTokenTimer?.Dispose();
        _hostingTokenTimer = null;
    }
    private static bool UseAllowed(CapturedTargetContext captured, ContextUse use) => Enum.IsDefined(use) && use switch
    {
        ContextUse.GeometryAction => captured.Geometry is not null || captured.ActualPart is not null,
        ContextUse.SelectionDependentApplicationAction => captured.Selection is not null,
        _ => true
    };
    ValueTask<Operation<ContextSnapshot>> IDiagramContexts.ResolveAsync(ContextRequest request, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(() =>
        {
            lock (_sync)
            {
                PruneHostingResources();
                if (_document is null) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Unavailable, reason: "NO_DOCUMENT"));
                CapturedTargetContext captured;
                AnchorSnapshot? anchor = null;
                var source = ContextSource.Programmatic;
                switch (request)
                {
                    case ContextRequest.Exact exact:
                        captured = new(exact.Targets.IsDefault ? [] : exact.Targets, exact.Document, exact.View, exact.Selection, exact.Geometry, exact.Use);
                        break;
                    case ContextRequest.Captured previous:
                        captured = previous.Context;
                        if (!UseAllowed(captured, previous.Use)) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "GUARD_REQUIRED"));
                        captured = captured with
                        {
                            Use = previous.Use,
                            Geometry = previous.Use == ContextUse.GeometryAction
                            ? captured.Geometry ?? captured.ActualPart!.Geometry : captured.Geometry
                        };
                        break;
                    case ContextRequest.Keyboard keyboard:
                        source = ContextSource.Keyboard;
                        captured = new(keyboard.Selection.Targets, keyboard.Selection.View.Document, keyboard.Selection.View, keyboard.Selection, null, ContextUse.NativeActions);
                        break;
                    case ContextRequest.Pointer pointer:
                        if (!Matches(pointer.Geometry)) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Stale, reason: "GUARD_STALE"));
                        if (CaptureHostingGeometryFrame() is not { } frame) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Unavailable, reason: "SURFACE_UNAVAILABLE"));
                        if (!ReferenceEquals(pointer.Point.Surface, frame.Guard.Surface)) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Stale));
                        var mapped = MapHostingPoint(frame, pointer.Point);
                        if (mapped.IsClipped) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Unavailable, reason: "TARGET_UNAVAILABLE"));
                        var hit = Inceptus.DiagramEngine.Canvas2D.Interaction.DiagramGeometryResolver.ResolveHit(frame.Document, frame.Scene, frame.Guard, mapped.Document.Position);
                        captured = new([hit.Target], frame.Guard.View.Document, frame.Guard.View, null, null, ContextUse.NativeActions, hit.Part);
                        source = ContextSource.Pointer;
                        if (hit.Part is not null)
                        {
                            var resolved = ResolveHostingAnchor(frame, new(hit.Target, AnchorPreference.ActualHit, hit.Part));
                            if (resolved.IsAvailable) anchor = resolved.Value.Value;
                        }
                        anchor ??= new(hit.Target, new(mapped.Document.Position.X, mapped.Document.Position.Y, 0, 0),
                            mapped.Document.Position, mapped.Surface, pointer.Point.ClientPosition, mapped.IsClipped, mapped.Geometry);
                        break;
                    default: return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "INVALID_ARGUMENT"));
                }
                if (!CapturedMatches(captured)) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Stale, reason: "GUARD_STALE"));
                if (!UseAllowed(captured, captured.Use)) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "GUARD_REQUIRED"));
                if (captured.Targets.Length > _hostingOptions!.Limits.Targets)
                    return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
                if (captured.Targets.Any(t => t is null) || captured.Targets.Distinct().Count() != captured.Targets.Length)
                    return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "INVALID_TARGET"));
                if (_hostingContexts.Count >= _hostingOptions.Limits.ContextTokens)
                    return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "LIMIT_EXCEEDED"));
                cancellationToken.ThrowIfCancellationRequested();
                var token = new ContextToken(captured, HostingTimeProvider.GetTimestamp(), _hostingOptions.Limits.ContextLifetime);
                var snapshot = new ContextSnapshot(token, captured.Targets, CaptureHostingRepresentations().Select(NativeOwner).Distinct().OrderBy(TargetKey, StringComparer.Ordinal).ToImmutableArray(),
                    source, captured.ActualPart, anchor, captured);
                _hostingContexts.Add(token, snapshot);
                ScheduleHostingExpiry();
                return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Succeeded, snapshot));
            }
        }, cancellationToken);

    ValueTask<Operation<ContextSnapshot>> IDiagramContexts.ValidateAsync(ContextToken context, ContextUse use, CancellationToken cancellationToken) =>
        UnderMeasuredHostingGateAsync(() =>
        {
            lock (_sync)
            {
                PruneHostingResources();
                if (ContextFailure(context) is { } reason) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Stale, reason: reason));
                if (!UseAllowed(context.Captured, use)) return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Rejected, reason: "GUARD_REQUIRED"));
                if (use == ContextUse.GeometryAction && !Matches(context.Captured.Geometry ?? context.Captured.ActualPart!.Geometry))
                    return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Stale, reason: "GUARD_STALE"));
                return ValueTask.FromResult(HostingResult<ContextSnapshot>(OperationStatus.Succeeded, _hostingContexts[context]));
            }
        }, cancellationToken);

    ValueTask<Operation<Unit>> IDiagramContexts.ReleaseAsync(ContextToken context)
    {
        lock (_sync)
        {
            if (_closing || _closed) return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Disposed));
            if (context.SessionId != _sessionIdentity) return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Stale));
            var present = _hostingContexts.ContainsKey(context);
            RetireContext(context);
            ScheduleHostingExpiry();
            return ValueTask.FromResult(HostingResult<Unit>(present ? OperationStatus.Succeeded : OperationStatus.NoChange, new Unit()));
        }
    }
    private Operation<T> HostingDiagnostics<T>(OperationStatus status, ImmutableArray<OperationDiagnostic> diagnostics)
    {
        var result = HostingResult<T>(status);
        return new Operation<T>(result.Id, result.Status, stateVersion: result.StateVersion, diagnostics: BoundHostingDiagnostics(diagnostics));
    }
    private ImmutableArray<OperationDiagnostic> BoundHostingDiagnostics(ImmutableArray<OperationDiagnostic> diagnostics)
    {
        var bounded = diagnostics.Take(_hostingOptions!.Limits.OperationDiagnostics).Select(d => d with
        { Message = d.Message.Length > 2048 ? d.Message[..2048] : d.Message }).ToImmutableArray();
        if (diagnostics.Length > bounded.Length) bounded = bounded.Add(new OperationDiagnostic("DIAGRAM_DIAGNOSTICS_LIMIT", DiagnosticSeverity.Warning, DiagnosticPhase.Planning, "Additional operation diagnostics were omitted."));
        return bounded;
    }
}
