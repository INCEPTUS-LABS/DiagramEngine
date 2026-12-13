using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Geometry;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

// Private browser transport. It cannot grant semantic or command authority.
internal interface IDiagramSurfacePort : IAsyncDisposable
{
    string CanvasId { get; }
    Canvas2DRenderer Renderer { get; }
    ValueTask<DiagramBrowserMeasurement> MeasureAsync(CancellationToken cancellationToken);
    ValueTask PresentAsync(DiagramSurfacePresentation presentation, long leaseGeneration, long version, CancellationToken cancellationToken);
    ValueTask FocusAsync(CancellationToken cancellationToken);
    ValueTask ReleaseCaptureAsync(long generation, CancellationToken cancellationToken);
    ValueTask SetCursorAsync(string cursor, CancellationToken cancellationToken);
}
internal enum DiagramSurfacePresentation { Hidden, Retained, Available }
internal sealed record DiagramBrowserMeasurement(PointD Origin, SizeD Size, double DevicePixelRatio)
{
    internal bool IsVisible => !Size.IsEmpty && Size.Width > 0 && Size.Height > 0;
    internal Canvas2DSurfaceSize SurfaceSize => new(Size.Width, Size.Height, DevicePixelRatio);
}
internal enum DiagramPointerKind { Down, Move, Up, Cancel, Leave, ContextMenu, DoubleClick, TouchPanStart, TouchPanMove, TouchPanEnd, TouchPanCancel }
internal readonly record struct DiagramPointerInput(DiagramPointerKind Kind, long PointerId, int Button, int Buttons,
    bool IsPrimary, double ClientX, double ClientY, double CanvasLeft, double CanvasTop,
    bool AltKey, bool ControlKey, bool MetaKey, bool ShiftKey, long CaptureGeneration = 0, bool IsTouch = false);
