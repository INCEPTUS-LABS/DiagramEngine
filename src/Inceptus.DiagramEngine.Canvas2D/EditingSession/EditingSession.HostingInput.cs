using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using GeometryGuard = Inceptus.DiagramEngine.Contracts.Hosting.GeometryGuard;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private (long Pointer, long Capture, PointD Position, bool Touch)? _hostingPan;
    private (InteractionToken Tool, long Pointer, long Capture)? _hostingPlacementPress;
    private long _hostingCapture;
    private bool _hostingPointerReleaseInProgress;
    private bool CurrentInput(IDiagramSurfacePort port, long epoch) => CurrentSurface(port) && _hostingLease?.Generation == epoch;
    private bool CurrentHostingGeometryInput() => _status == EditingSessionStatus.Ready &&
        _presentedGeneration == _generation && _hostingFrame is { } frame && frame.Document.Revision == _document?.Revision &&
        _hostingState!.Guards.Geometry.IsAvailable;

    internal async ValueTask DeliverHostingPointerAsync(IDiagramSurfacePort port, long epoch, DiagramPointerInput input, CancellationToken cancellationToken)
    {
        if (!Enum.IsDefined(input.Kind) || input.PointerId < 0 || !double.IsFinite(input.ClientX) || !double.IsFinite(input.ClientY)) return;
        lock (_sync) if (!CurrentInput(port, epoch)) return;
        await _hostingInteractionCleanup.ConfigureAwait(false);
        await UpdateHostingSurfaceAsync(port, cancellationToken).ConfigureAwait(false);
        await _hostingInputGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            Canvas2DInteractionController controller;
            PointD css;
            GeometryGuard? geometry;
            InteractionToken? interaction;
            lock (_sync)
            {
                PruneHostingResources();
                if (!CurrentInput(port, epoch) || _hostingController is null || _hostingMeasurement is null) return;
                controller = _hostingController;
                geometry = CurrentHostingGeometryInput() ? _hostingState!.Guards.Geometry.Value.Value : null;
                css = new(input.ClientX - _hostingMeasurement.Origin.X, input.ClientY - _hostingMeasurement.Origin.Y);
                interaction = _hostingInteraction;
                if (_hostingPan is { } currentPan && (input.PointerId != currentPan.Pointer || input.CaptureGeneration != currentPan.Capture)) return;
                // A rejected priority change must not replace the capture still owned
                // by the active editing gesture. Its later cancellation releases that
                // original generation, not the rejected middle-button press.
                if (!(input.Kind == DiagramPointerKind.Down && input.Button == 1 && EditorState.CaptureSnapshot().ActiveGesture is not null))
                    _hostingCapture = input.CaptureGeneration;
            }
            if (await TryHandleHostingPanAsync(port, controller, input, css, cancellationToken).ConfigureAwait(false)) return;
            if (input.Kind is DiagramPointerKind.Cancel or DiagramPointerKind.TouchPanCancel)
            {
                _hostingPan = null;
                _hostingPlacementPress = null;
                await controller.PointerCancelledAsync(input.PointerId, cancellationToken).ConfigureAwait(false);
                if (interaction is not null) await ((IDiagramEditing)this).CancelAsync(interaction, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (geometry is null) return;
            var client = new ClientPointRequest(geometry.Surface, new(input.ClientX, input.ClientY));
            if (input.Kind == DiagramPointerKind.ContextMenu)
            {
                await RequestHostingContextAsync(new ContextRequest.Pointer(client, geometry), cancellationToken).ConfigureAwait(false);
                return;
            }
            if (input.Kind == DiagramPointerKind.DoubleClick)
            {
                await ActivateHostingTargetAsync(client, geometry, cancellationToken).ConfigureAwait(false);
                return;
            }
            if (interaction is { Kind: "Tool" } && EditorState.CaptureSnapshot().ActiveToolId is { } tool &&
                _hostingOptions!.Contributions.Placement.TryGetRegistration(new(tool), out _))
            {
                if (input.Kind == DiagramPointerKind.Down && input.IsTouch)
                    _hostingPlacementPress = (interaction, input.PointerId, input.CaptureGeneration);
                else if (input.Kind == DiagramPointerKind.Move)
                    await PreviewHostingCanvasPlacementAsync(interaction, client, cancellationToken).ConfigureAwait(false);
                else if (input.Kind == DiagramPointerKind.Up && input.Button == 0)
                {
                    var press = _hostingPlacementPress;
                    _hostingPlacementPress = null;
                    if (input.IsTouch && (press is null || !ReferenceEquals(press.Value.Tool, interaction) ||
                        press.Value.Pointer != input.PointerId || press.Value.Capture != input.CaptureGeneration)) return;
                    await CommitHostingPlacementAsync(interaction, client, cancellationToken).ConfigureAwait(false);
                }
                else if (input.Kind == DiagramPointerKind.Leave)
                    await ClearHostingPlacementPreviewAsync(cancellationToken).ConfigureAwait(false);
                return;
            }
            if (interaction is { Kind: "ExternalDrop" }) return;
            if (interaction?.Intent is { } intent && input.Kind == DiagramPointerKind.Down &&
                !controller.CanBeginHostingIntent(intent, css, CaptureHostingRepresentations()))
            {
                if (input.CaptureGeneration > 0) await port.ReleaseCaptureAsync(input.CaptureGeneration, cancellationToken).ConfigureAwait(false);
                return;
            }
            var before = CaptureHostingRepresentations();
            var normalized = new Canvas2DPointerInput(input.PointerId, css, input.IsPrimary, input.Button, input.Buttons, input.ControlKey || input.MetaKey);
            lock (_sync) _hostingPointerReleaseInProgress = input.Kind == DiagramPointerKind.Up;
            Canvas2DInteractionResult? result;
            try
            {
                result = input.Kind switch
                {
                    DiagramPointerKind.Down => await controller.PointerPressedAsync(normalized, cancellationToken).ConfigureAwait(false),
                    DiagramPointerKind.Move => await controller.PointerMovedAsync(normalized, cancellationToken).ConfigureAwait(false),
                    DiagramPointerKind.Up => await controller.PointerReleasedAsync(normalized, cancellationToken).ConfigureAwait(false),
                    DiagramPointerKind.Leave => await controller.PointerLeftAsync(cancellationToken).ConfigureAwait(false),
                    _ => null
                };
            }
            finally { lock (_sync) _hostingPointerReleaseInProgress = false; }
            if (result is null) return;
            lock (_sync)
            {
                if (!CurrentInput(port, epoch)) return;
                var after = CaptureHostingRepresentations();
                if (!before.SequenceEqual(after))
                {
                    _hostingPrimary = after.Length == 1 ? after[0] : null;
                    _hostingSelectionGeneration++;
                    PublishHosting(DiagramNotificationKind.SelectionChanged);
                }
                if (_hostingInteraction is null && EditorState.CaptureSnapshot().ActiveGesture is { } gesture)
                {
                    _hostingInteraction = new(_hostingState!.Guards.View.Value.Value, gesture.Kind, HostingTimeProvider.GetTimestamp());
                    PublishHosting(DiagramNotificationKind.InteractionChanged);
                }
                if (_hostingInteraction is { } active)
                {
                    if (input.Kind == DiagramPointerKind.Up && ConnectionToolState.GetSelection(EditorState.CaptureSnapshot()) is null)
                        RetireHostingInteraction(result.PersistentOperation?.IsCommitted == true ? "Completed" : "Cancelled");
                    else if (input.Kind is DiagramPointerKind.Down or DiagramPointerKind.Move && result.Succeeded)
                        active.LastProgressAt = HostingTimeProvider.GetTimestamp();
                    ScheduleHostingExpiry();
                }
            }
            await port.SetCursorAsync(result.CssCursor, cancellationToken).ConfigureAwait(false);
        }
        finally { _hostingInputGate.Release(); }
    }

    internal async ValueTask DeliverHostingWheelAsync(IDiagramSurfacePort port, long epoch, double x, double y, int mode, bool modified, CancellationToken cancellationToken)
    {
        if (modified || !double.IsFinite(x) || !double.IsFinite(y) || mode is < 0 or > 2) return;
        await UpdateHostingSurfaceAsync(port, cancellationToken).ConfigureAwait(false);
        ViewGuard view;
        VectorD delta;
        lock (_sync)
        {
            if (!CurrentInput(port, epoch) || _hostingPan is { Touch: true } || !CurrentHostingGeometryInput() || _hostingMeasurement is null) return;
            view = _hostingState!.Guards.View.Value.Value;
            delta = mode switch { 1 => new(-x * 16, -y * 16), 2 => new(-x * _hostingMeasurement.Size.Width, -y * _hostingMeasurement.Size.Height), _ => new(-x, -y) };
        }
        await ((IDiagramViewport)this).ApplyAsync(new ViewportIntent.Pan(delta), view, cancellationToken).ConfigureAwait(false);
    }

    internal async ValueTask DeliverHostingKeyAsync(IDiagramSurfacePort port, long epoch, string key, bool modified, bool shift, bool alt, CancellationToken cancellationToken)
    {
        DiagramState state;
        lock (_sync) { if (!CurrentInput(port, epoch) || _document is null) return; state = _hostingState!; }
        if (alt) return;
        if (key == "Escape")
        {
            if (_hostingController is { } controller) await controller.CancelActiveGestureAsync(cancellationToken).ConfigureAwait(false);
            if (state.Interaction.Value.HasValue) await ((IDiagramEditing)this).CancelAsync(state.Interaction.Value.Value, cancellationToken).ConfigureAwait(false);
            if (_hostingCapture > 0) await port.ReleaseCaptureAsync(_hostingCapture, cancellationToken).ConfigureAwait(false);
            _hostingPan = null;
        }
        else if (!modified && (key == "ContextMenu" || key == "F10" && shift))
            await RequestHostingContextAsync(new ContextRequest.Keyboard(state.Guards.Selection.Value.Value), cancellationToken).ConfigureAwait(false);
        else if (modified && key.Equals("z", StringComparison.OrdinalIgnoreCase) && !shift)
            await ((IDiagramHistory)this).UndoAsync(state.Guards.History.Value.Value, cancellationToken).ConfigureAwait(false);
        else if (modified && (key.Equals("y", StringComparison.OrdinalIgnoreCase) || key.Equals("z", StringComparison.OrdinalIgnoreCase) && shift))
            await ((IDiagramHistory)this).RedoAsync(state.Guards.History.Value.Value, cancellationToken).ConfigureAwait(false);
        else if (!modified && key is "Delete" or "Backspace" && state.Selection.Value.HasValue && !state.Selection.Value.Value.Representations.IsEmpty)
            await ((IDiagramEditing)this).ApplyAsync(new EditIntent.Delete(state.Selection.Value.Value.Representations), new EditGuard.Selection(state.Guards.Selection.Value.Value), cancellationToken).ConfigureAwait(false);
    }
    private async ValueTask RequestHostingContextAsync(ContextRequest request, CancellationToken cancellationToken)
    {
        var result = await ((IDiagramContexts)this).ResolveAsync(request, cancellationToken).ConfigureAwait(false);
        lock (_sync)
            if (result.Value.HasValue && ContextFailure(result.Value.Value.Token) is null)
                PublishHosting(DiagramNotificationKind.ContextRequested, context: result.Value.Value);
    }
    private async ValueTask ActivateHostingTargetAsync(ClientPointRequest point, GeometryGuard geometry, CancellationToken cancellationToken)
    {
        var resolved = await ((IDiagramContexts)this).ResolveAsync(new ContextRequest.Pointer(point, geometry), cancellationToken).ConfigureAwait(false);
        if (!resolved.Value.HasValue) return;
        var context = resolved.Value.Value;
        try
        {
            var target = context.Targets.Single();
            if (context.ActualPart?.Kind == PresentationPartKind.Body && NativeOwner(target) is TargetRef.SemanticElement owner)
            {
                var document = _document!.CaptureSnapshot();
                if (document.SemanticModel.TryGetElement(owner.Id, out var element) && element is not null &&
                    _hostingOptions!.Contributions.Navigation.TryGetRegistration(element.TypeId, out var registration) &&
                    registration.Contribution.TryResolveTargetScope(document, element, out var scope))
                {
                    await ((IDiagramNavigation)this).NavigateAsync(new NavigationIntent.OpenScope(scope), geometry.View, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }
            if (context.ActualPart?.Kind != PresentationPartKind.Label) return;
            await UnderHostingGateAsync(() =>
            {
                lock (_sync)
                {
                    var targetProperty = new PropertyTarget.Native(target);
                    var sheet = InspectHostingProperties(targetProperty, context.Captured.Document, cancellationToken);
                    if (!sheet.Value.HasValue) return ValueTask.FromResult(HostingResult<Unit>(sheet.Status));
                    var input = new HostInputRequest(_sessionIdentity, Guid.NewGuid(), null, HostInputKind.LabelText,
                        targetProperty, sheet.Value.Value, context.Captured, context.Anchor);
                    PublishHosting(DiagramNotificationKind.HostInputRequested, inputRequest: input);
                    return ValueTask.FromResult(HostingResult<Unit>(OperationStatus.Succeeded, new Unit()));
                }
            }, cancellationToken).ConfigureAwait(false);
        }
        finally { await ((IDiagramContexts)this).ReleaseAsync(context.Token).ConfigureAwait(false); }
    }
}
