using System.Runtime.CompilerServices;
using System.Text.Json;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private long _sequence;
    private long _observationBytes;
    private readonly HashSet<HostingObserver> _hostingObservers = [];
    private sealed class HostingObserver(ObservationOptions options)
    {
        internal ObservationOptions Options { get; } = options;
        internal Queue<(DiagramNotification Value, long Bytes)> Queue { get; } = [];
        internal TaskCompletionSource Pulse { get; set; } = NewStatePulse();
        internal long Bytes { get; set; }
        internal long LastDelivered { get; set; }
        internal bool Terminal { get; set; }
    }

    private void PublishHosting(DiagramNotificationKind kind, Optional<CommitReceipt> commit = default,
        ContextSnapshot? context = null, HostInputRequest? inputRequest = null, InteractionToken? endedInteraction = null, string? reason = null)
    {
        _stateVersion = checked(_stateVersion + 1);
        _sequence = checked(_sequence + 1);
        RefreshHostingState(kind is DiagramNotificationKind.AttachmentChanged or DiagramNotificationKind.DocumentCommitted or DiagramNotificationKind.DocumentClosed or DiagramNotificationKind.SessionDisposed);
        var notification = new DiagramNotification(_sessionIdentity, _sequence, _stateVersion, _hostingState!, kind, commit, Reason: reason)
        { Context = context, InputRequest = inputRequest, EndedInteraction = endedInteraction };
        var bytes = MeasureHostingNotification(notification);
        foreach (var observer in _hostingObservers.ToArray())
        {
            if (observer.Terminal) continue;
            if (observer.Queue.Count >= observer.Options.QueueCapacity ||
                observer.Bytes + bytes > observer.Options.PayloadBudget ||
                _observationBytes + bytes > _hostingOptions!.Limits.ObservationBytes)
            {
                _observationBytes -= observer.Bytes;
                observer.Bytes = 0;
                observer.Queue.Clear();
                observer.Terminal = true;
                _hostingObservers.Remove(observer);
                observer.Queue.Enqueue((notification with
                {
                    Kind = DiagramNotificationKind.ObservationOverflow,
                    MissingFrom = observer.LastDelivered + 1,
                    MissingThrough = _sequence,
                    Reason = "DIAGRAM_OBSERVATION_OVERFLOW"
                }, 0));
            }
            else
            {
                observer.Queue.Enqueue((notification, bytes));
                observer.Bytes += bytes;
                _observationBytes += bytes;
            }
            var pulse = observer.Pulse;
            observer.Pulse = NewStatePulse();
            pulse.TrySetResult();
        }
        PulseStateUnderLock();
    }

    private static long MeasureHostingNotification(DiagramNotification notification)
    {
        var state = notification.State;
        var document = state.Guards.Document.Value.HasValue ? state.Guards.Document.Value.Value : null;
        // Count deterministic JSON UTF-8 scalar representation, never native document or Scene data.
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            SurfaceInfo = state.SurfaceInfo.Value.HasValue ? new
            {
                state.SurfaceInfo.Value.Value.Lease,
                state.SurfaceInfo.Value.Value.CssSize,
                state.SurfaceInfo.Value.Value.ClientOrigin,
                state.SurfaceInfo.Value.Value.DevicePixelRatio,
                state.SurfaceInfo.Value.Value.MeasurementGeneration,
                Frame = state.SurfaceInfo.Value.Value.LastCompletedFrame.Value.HasValue ? state.SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value : null
            } : null,
            state.RuntimeDiagnostics,
            state.SurfaceDiagnostics,
            notification.SessionId,
            notification.Sequence,
            notification.StateVersion,
            notification.Kind,
            state.Lifecycle,
            state.Access,
            state.Runtime,
            state.Surface,
            state.Preferences,
            Decoration = state.Guards.Decoration.Value.HasValue ? state.Guards.Decoration.Value.Value : null,
            ProfileView = state.ProfileView.Value.HasValue ? new
            {
                Visibility = state.ProfileView.Value.Value.Choices.Visibility.OrderBy(p => p.Key.Value, StringComparer.Ordinal).Select(p => new { Id = p.Key.Value, p.Value }),
                Expanded = state.ProfileView.Value.Value.Choices.Expanded.OrderBy(p => p.Key.ProfileId.Value, StringComparer.Ordinal).ThenBy(p => p.Key.SemanticElementId.Value, StringComparer.Ordinal)
                    .Select(p => new { Profile = p.Key.ProfileId.Value, Element = p.Key.SemanticElementId.Value, p.Value })
            } : null,
            View = state.Guards.View.Value.HasValue ? MeasureHostingView(state.Guards.View.Value.Value) : null,
            Selection = state.Selection.Value.HasValue ? new
            {
                state.Selection.Value.Value.Guard.Generation,
                Owners = state.Selection.Value.Value.Owners.Select(MeasureHostingTarget),
                Representations = state.Selection.Value.Value.Representations.Select(MeasureHostingTarget),
                Primary = state.Selection.Value.Value.Primary is { } primary ? MeasureHostingTarget(primary) : null,
                Part = MeasureHostingPart(state.Selection.Value.Value.ActualPart)
            } : null,
            Viewport = state.Viewport.Value.HasValue ? new
            {
                Guard = MeasureHostingView(state.Viewport.Value.Value.Guard),
                Geometry = MeasureHostingGeometry(state.Viewport.Value.Value.Geometry.Value.HasValue ? state.Viewport.Value.Value.Geometry.Value.Value : null),
                state.Viewport.Value.Value.Viewport,
                state.Viewport.Value.Value.MinimumZoom,
                state.Viewport.Value.Value.MaximumZoom,
                state.Viewport.Value.Value.CssSize,
                state.Viewport.Value.Value.DocumentToSurface,
                state.Viewport.Value.Value.VisibleBounds
            } : null,
            Interaction = state.Interaction.Value.HasValue ? state.Interaction.Value.Value : null,
            Context = notification.Context is { } context ? new
            {
                context.Token.TokenId,
                Captured = MeasureHostingCaptured(context.Captured),
                Selected = context.SelectedOwners.Select(MeasureHostingTarget),
                context.Source,
                Anchor = MeasureHostingAnchor(context.Anchor)
            } : null,
            InputRequest = notification.InputRequest is { } input ? new
            {
                input.SessionId,
                input.RequestId,
                input.Operation,
                input.Kind,
                Target = MeasureHostingPropertyTarget(input.Target),
                Context = MeasureHostingCaptured(input.Context),
                Anchor = MeasureHostingAnchor(input.Anchor),
                Sheet = input.Sheet is { } sheet ? new
                {
                    sheet.SchemaId,
                    sheet.SchemaVersion,
                    sheet.Guard,
                    Fields = sheet.Fields.Select(f => new
                    {
                        f.Id,
                        f.Label,
                        f.Kind,
                        Value = MeasureHostingValue(f.Value),
                        f.IsMixed,
                        f.ReadOnly,
                        f.ReadOnlyReason,
                        Allowed = f.AllowedValues.Select(MeasureHostingValue),
                        f.Minimum,
                        f.Maximum,
                        f.MaximumLength
                    }),
                    sheet.SupportedPatchGroups,
                    sheet.AllowedTypes,
                    Edit = sheet.Edit?.TokenId
                } : null
            } : null,
            EndedInteraction = notification.EndedInteraction,
            DocumentId = document?.DocumentId.Value,
            document?.AttachmentId,
            Revision = document?.Revision.Value,
            EmptyGeneration = state.Guards.Session.Value.HasValue ? state.Guards.Session.Value.Value.EmptyGeneration : (long?)null,
            HistoryGeneration = state.Guards.History.Value.HasValue ? state.Guards.History.Value.Value.Generation : (long?)null,
            state.History.EntryCount,
            state.History.CanUndo,
            state.History.CanRedo,
            state.NativeSave.Status,
            state.NativeSave.OutstandingCheckpoints,
            Validation = state.Validation.Value.HasValue ? state.Validation.Value.Value : null,
            SavedRevision = state.NativeSave.AcknowledgedRevision.HasValue ? state.NativeSave.AcknowledgedRevision.Value.Value : (ulong?)null,
            Commit = notification.Commit.HasValue ? new
            {
                notification.Commit.Value.SessionId,
                notification.Commit.Value.AttachmentId,
                DocumentId = notification.Commit.Value.DocumentId.Value,
                BeforeRevision = notification.Commit.Value.BeforeRevision.Value,
                AfterRevision = notification.Commit.Value.AfterRevision.Value,
                notification.Commit.Value.ChangeId
            } : null,
            notification.MissingFrom,
            notification.MissingThrough,
            notification.Reason
        }).LongLength;
    }

    private static object? MeasureHostingGeometry(Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard? geometry) => geometry is null ? null : new
    {
        View = MeasureHostingView(geometry.View),
        geometry.ContentGeneration,
        geometry.ViewportGeneration,
        geometry.Surface,
        geometry.MeasurementGeneration
    };
    private static object? MeasureHostingPart(PresentationPartRef? part) => part is null ? null : new
    {
        Target = MeasureHostingTarget(part.Target),
        part.Kind,
        Geometry = MeasureHostingGeometry(part.Geometry),
        part.Index,
        part.AnchorId,
        part.DocumentPosition
    };
    private static object? MeasureHostingAnchor(AnchorSnapshot? anchor) => anchor is null ? null : new
    {
        Target = MeasureHostingTarget(anchor.Target),
        anchor.Bounds,
        anchor.DocumentPosition,
        anchor.SurfacePosition,
        anchor.ClientPosition,
        anchor.IsClipped,
        Geometry = MeasureHostingGeometry(anchor.Geometry)
    };

    private static object MeasureHostingView(ViewGuard view) => new { view.Document, view.Generation, Context = view.Context.ToString() };
    private static object MeasureHostingTarget(TargetRef target) => new
    {
        Key = TargetKey(target),
        Owner = TargetKey(NativeOwner(target)),
        View = target is TargetRef.Background b ? MeasureHostingView(b.View) : null,
        RegionView = target is TargetRef.SpatialRegion r ? r.Representation.View.ToString() : null
    };
    private static object MeasureHostingCaptured(CapturedTargetContext captured) => new
    {
        Targets = captured.Targets.Select(MeasureHostingTarget),
        captured.Document,
        View = captured.View is null ? null : MeasureHostingView(captured.View),
        Selection = captured.Selection is { } selection ? new { selection.Generation, Targets = selection.Targets.Select(MeasureHostingTarget) } : null,
        Geometry = MeasureHostingGeometry(captured.Geometry),
        captured.Use,
        ActualPart = MeasureHostingPart(captured.ActualPart)
    };
    private static object MeasureHostingPropertyTarget(PropertyTarget target) => new
    {
        Kind = target.GetType().Name,
        Targets = PropertyTargets(target).Select(MeasureHostingTarget),
        Profile = target is PropertyTarget.Model model ? model.Profile.Value : null,
        Geometry = MeasureHostingGeometry(PropertyGeometry(target))
    };
    private static object? MeasureHostingValue(Inceptus.DiagramEngine.Contracts.Properties.PropertyValue? value) => value?.Kind switch
    {
        Inceptus.DiagramEngine.Contracts.Properties.PropertyValueKind.Text => value.TextValue,
        Inceptus.DiagramEngine.Contracts.Properties.PropertyValueKind.Boolean => value.BooleanValue,
        Inceptus.DiagramEngine.Contracts.Properties.PropertyValueKind.Integer => value.IntegerValue,
        Inceptus.DiagramEngine.Contracts.Properties.PropertyValueKind.Number => value.NumberValue,
        _ => null
    };

    private void CompleteHostingObservers()
    {
        foreach (var observer in _hostingObservers)
        {
            _observationBytes -= observer.Bytes;
            observer.Bytes = 0;
            observer.Queue.Clear();
            observer.Queue.Enqueue((new DiagramNotification(_sessionIdentity, _sequence, _stateVersion, _hostingState!,
                DiagramNotificationKind.SessionDisposed, MissingFrom: observer.LastDelivered + 1, MissingThrough: _sequence), 0));
            observer.Terminal = true;
            observer.Pulse.TrySetResult();
        }
        // Enumerators retain only their terminal snapshot; the session releases registrations now.
        _hostingObservers.Clear();
    }

    async IAsyncEnumerable<DiagramNotification> IDiagramSession.WatchAsync(ObservationOptions options,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        HostingObserver? observer = null;
        DiagramNotification initial;
        lock (_sync)
        {
            var reason = options.QueueCapacity is < 16 or > 4096 ||
                options.PayloadBudget is < 262144 or > 67108864 ||
                options.PayloadBudget > _hostingOptions!.Limits.ObservationBytes ||
                _hostingObservers.Count >= _hostingOptions.Limits.Subscriptions;
            initial = new DiagramNotification(_sessionIdentity, _sequence, _stateVersion, _hostingState!,
                _closed ? DiagramNotificationKind.SessionDisposed : reason ? DiagramNotificationKind.ObservationRejected : DiagramNotificationKind.Initial,
                Reason: reason ? "DIAGRAM_LIMIT_EXCEEDED" : null);
            if (!_closed && !reason)
            {
                observer = new HostingObserver(options) { LastDelivered = _sequence };
                _hostingObservers.Add(observer);
            }
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return initial;
            if (observer is null) yield break;
            while (true)
            {
                DiagramNotification? next = null;
                Task pulse;
                bool terminal;
                lock (_sync)
                {
                    if (observer.Queue.TryDequeue(out var item))
                    {
                        next = item.Value; observer.Bytes -= item.Bytes; _observationBytes -= item.Bytes;
                        observer.LastDelivered = next.Sequence;
                    }
                    terminal = observer.Terminal;
                    pulse = observer.Pulse.Task;
                }
                if (next is not null) { cancellationToken.ThrowIfCancellationRequested(); yield return next; }
                else if (terminal) yield break;
                else await pulse.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            if (observer is not null)
                lock (_sync) { _observationBytes -= observer.Bytes; observer.Bytes = 0; observer.Queue.Clear(); _hostingObservers.Remove(observer); }
        }
    }
}
