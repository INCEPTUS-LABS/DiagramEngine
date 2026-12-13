import { createCanvasPointerObserver } from "../Inceptus.DiagramEngine.Canvas2D/inceptus.surface.js";

const hostingPresentationKey = Symbol.for("inceptus.canvas2d.hostingPresentationVersion");

// Browser mechanics only: measurements, input transport, capture, focus and pixel visibility.
export function createDiagramSurface(canvasId, callback) {
    const canvas = document.getElementById(canvasId);
    if (!(canvas instanceof HTMLCanvasElement)) throw new Error("Diagram canvas is missing.");
    const container = canvas.parentElement;
    if (!(container instanceof HTMLElement)) throw new Error("Diagram surface container is missing.");
    let disposed = false;
    let epoch = 0;
    let version = -1;
    let pendingFrame = 0;
    let delivering = false;
    let pending = false;
    const pointer = createCanvasPointerObserver(canvasId, callback, true);
    const measure = () => {
        const bounds = canvas.getBoundingClientRect();
        const host = container.getBoundingClientRect();
        const style = window.getComputedStyle(container);
        const pixels = name => Number.parseFloat(style[name]) || 0;
        const width = Math.max(0, host.width - pixels("borderLeftWidth") - pixels("borderRightWidth") - pixels("paddingLeft") - pixels("paddingRight"));
        const height = Math.max(0, host.height - pixels("borderTopWidth") - pixels("borderBottomWidth") - pixels("paddingTop") - pixels("paddingBottom"));
        const dpr = window.devicePixelRatio || 1;
        if (![bounds.left, bounds.top, width, height, dpr].every(Number.isFinite) || dpr <= 0) throw new Error("Invalid canvas measurements.");
        return { left: bounds.left, top: bounds.top, width, height, devicePixelRatio: dpr };
    };
    const deliver = async () => {
        if (disposed) return;
        if (delivering) { pending = true; return; }
        delivering = true;
        try {
            do {
                pending = false;
                await callback.invokeMethodAsync("OnSurfaceChanged");
            } while (pending && !disposed);
        } catch { /* The owning managed lease reports failures and retires callbacks. */ }
        finally { delivering = false; }
    };
    const schedule = () => {
        if (disposed || pendingFrame) return;
        pendingFrame = requestAnimationFrame(() => { pendingFrame = 0; void deliver(); });
    };
    const key = event => {
        if (event.target !== canvas || disposed) return;
        if (event.key === "ContextMenu" || event.key === "F10" && event.shiftKey ||
            event.key === "Escape" || event.key === "Delete" || event.key === "Backspace" ||
            (event.ctrlKey || event.metaKey) && ["z", "y"].includes(event.key.toLowerCase())) {
            event.preventDefault();
            event.stopPropagation();
        }
        void callback.invokeMethodAsync("OnKeyInput", event.key, !!event.ctrlKey, !!event.metaKey,
            !!event.shiftKey, !!event.altKey, epoch).catch(() => {});
    };
    const resize = new ResizeObserver(schedule);
    resize.observe(container);
    window.addEventListener("resize", schedule);
    window.addEventListener("scroll", schedule, true);
    canvas.addEventListener("keydown", key);
    pointer.start();
    return {
        measure,
        present(presentation, lease, nextVersion) {
            if (disposed || nextVersion <= version) return;
            version = nextVersion;
            canvas[hostingPresentationKey] = version;
            epoch = lease;
            pointer.setEpoch(epoch);
            // 0: hidden, 1: retain completed pixels, 2: current frame and viewport input.
            canvas.style.opacity = presentation === 1 || presentation === 2 ? "1" : "0";
            canvas.dataset.viewportInputEnabled = presentation === 2 ? "true" : "false";
        },
        focus() { if (!disposed && canvas.isConnected) canvas.focus({ preventScroll: true }); },
        releaseCapture(generation) { pointer.releaseCapture(generation); },
        setCursor(cursor) { pointer.setCursor(cursor); },
        dispose() {
            if (disposed) return;
            disposed = true;
            pending = false;
            if (pendingFrame) cancelAnimationFrame(pendingFrame);
            pendingFrame = 0;
            resize.disconnect();
            window.removeEventListener("resize", schedule);
            window.removeEventListener("scroll", schedule, true);
            canvas.removeEventListener("keydown", key);
            pointer.dispose();
            canvas.style.opacity = "0";
            canvas.dataset.viewportInputEnabled = "false";
            canvas[hostingPresentationKey] = "disposed";
            callback = null;
        }
    };
}
