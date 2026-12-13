using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private async ValueTask<bool> TryHandleHostingPanAsync(IDiagramSurfacePort port, Canvas2DInteractionController controller,
        DiagramPointerInput input, PointD css, CancellationToken cancellationToken)
    {
        if (_hostingPan is { } pan)
        {
            var acceptedKind = pan.Touch ? input.IsTouch && input.Kind is DiagramPointerKind.TouchPanMove or DiagramPointerKind.TouchPanEnd or DiagramPointerKind.TouchPanCancel :
                input.Kind is DiagramPointerKind.Move or DiagramPointerKind.Up or DiagramPointerKind.Cancel;
            if (!acceptedKind) return true;
            if (input.Kind is not DiagramPointerKind.Cancel and not DiagramPointerKind.TouchPanCancel && css != pan.Position)
            {
                var view = ((IDiagramSession)this).CaptureState().Guards.View;
                if (view.IsAvailable)
                {
                    var result = await ((IDiagramViewport)this).ApplyAsync(new ViewportIntent.Pan(css - pan.Position), view.Value.Value, cancellationToken).ConfigureAwait(false);
                    if (result.Status is OperationStatus.Succeeded or OperationStatus.NoChange)
                        _hostingPan = (pan.Pointer, pan.Capture, css, pan.Touch);
                }
            }
            if (input.Kind is DiagramPointerKind.Up or DiagramPointerKind.Cancel or DiagramPointerKind.TouchPanEnd or DiagramPointerKind.TouchPanCancel)
            {
                _hostingPan = null;
                _hostingCapture = 0;
                await port.SetCursorAsync("default", cancellationToken).ConfigureAwait(false);
            }
            return true;
        }
        var touchStart = input.Kind == DiagramPointerKind.TouchPanStart;
        var middleStart = input.Kind == DiagramPointerKind.Down && input.Button == 1;
        if (!touchStart && !middleStart) return input.Kind is DiagramPointerKind.TouchPanMove or DiagramPointerKind.TouchPanEnd or DiagramPointerKind.TouchPanCancel;
        if (touchStart && (!input.IsTouch || input.CaptureGeneration <= 0)) return true;
        if (middleStart && EditorState.CaptureSnapshot().ActiveGesture is not null)
        {
            if (input.CaptureGeneration > 0) await port.ReleaseCaptureAsync(input.CaptureGeneration, cancellationToken).ConfigureAwait(false);
            return true;
        }
        _hostingPlacementPress = null;
        await controller.CancelActiveGestureAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
            if (_hostingInteraction is { Kind: not "Tool" }) RetireHostingInteraction("Cancelled", queueCleanup: false);
        await ClearHostingPlacementPreviewAsync(cancellationToken).ConfigureAwait(false);
        lock (_sync)
        {
            if (!_hostingState!.Guards.Geometry.IsAvailable || EditorState.CaptureSnapshot().ActiveGesture is not null) return true;
            _hostingPan = (input.PointerId, input.CaptureGeneration, css, touchStart);
        }
        await port.SetCursorAsync("grabbing", cancellationToken).ConfigureAwait(false);
        return true;
    }
}
