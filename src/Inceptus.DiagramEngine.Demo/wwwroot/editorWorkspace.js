// The source control keeps pointer capture. The managed session owns all placement geometry.
export function bindToolbox(root, receiver) {
    let drag = null;
    let suppressClick = null;
    let processing = false;
    let completion = Promise.resolve();
    let pending = null;
    let terminal = null;
    let disposed = false;

    const inside = e => root.querySelector(".surface")?.contains(document.elementFromPoint(e.clientX, e.clientY)) === true;
    const listen = new AbortController();
    const on = (target, kind, handler, capture = false) =>
        target.addEventListener(kind, handler, { capture, signal: listen.signal });

    async function drain() {
        if (processing || !drag) return;
        processing = true;
        try {
            while (drag && (pending || terminal)) {
                const end = !pending;
                const current = pending ?? terminal;
                if (end) terminal = null;
                else pending = null;
                try {
                    await receiver.invokeMethodAsync("ToolboxPointer", current.kind, drag.tool, drag.guard, current.x, current.y);
                } finally {
                    if (end) drag = null;
                }
            }
        } finally { processing = false; }
    }
    function schedule() {
        if (!processing) completion = drain();
    }
    function finish(kind, e) {
        if (!drag || drag.ending || (e?.pointerId != null && e.pointerId !== drag.id)) return;
        const current = drag;
        current.ending = true;
        if (current.moved) {
            suppressClick = current.button;
            pending = null;
            terminal = { kind, x: e?.clientX ?? 0, y: e?.clientY ?? 0 };
            // A quick drag can reach pointerup before the first admission finishes.
            // Deliver the final point only after all admitted work.
            schedule();
        } else drag = null;
        if (current.button.hasPointerCapture(current.id)) current.button.releasePointerCapture(current.id);
    }
    on(root, "pointerdown", e => {
        suppressClick = null;
        const button = e.target.closest?.("button[data-placement]");
        if (!button || button.disabled || drag || disposed || !e.isPrimary || e.button !== 0) return;
        try { button.setPointerCapture(e.pointerId); } catch { return; }
        drag = { id: e.pointerId, button, tool: button.dataset.placement, guard: button.dataset.guard,
            x: e.clientX, y: e.clientY, moved: false, inside: false, ending: false };
    });
    on(root, "pointermove", e => {
        if (!drag || drag.ending || drag.id !== e.pointerId) return;
        if (!drag.moved && Math.hypot(e.clientX - drag.x, e.clientY - drag.y) < 4) return;
        drag.moved = true;
        const over = inside(e);
        if (!over && !drag.inside) return;
        drag.inside = over;
        pending = { kind: over ? "preview" : "leave", x: e.clientX, y: e.clientY };
        schedule();
    });
    on(root, "pointerup", e => finish(inside(e) ? "drop" : "cancel", e));
    on(root, "pointercancel", e => finish("cancel", e));
    on(root, "lostpointercapture", e => finish("cancel", e));
    on(window, "blur", () => finish("cancel"));
    on(window, "keydown", e => { if (drag && e.key === "Escape") finish("cancel"); }, true);
    on(root, "dragstart", e => { if (e.target.closest?.("[data-placement]")) e.preventDefault(); });
    on(root, "click", e => {
        if (suppressClick?.contains(e.target) && e.detail !== 0) {
            e.preventDefault();
            e.stopImmediatePropagation();
        }
        suppressClick = null;
    }, true);
    return { async dispose() { disposed = true; listen.abort(); finish("cancel"); await completion; } };
}

export function readPreferences() {
    try { return [localStorage.getItem("diagram-demo.theme"), localStorage.getItem("diagram-demo.language")]; }
    catch { return [null, null]; }
}
export function writePreferences(theme, language) {
    document.documentElement.lang = language;
    try {
        localStorage.setItem("diagram-demo.theme", theme);
        localStorage.setItem("diagram-demo.language", language);
    } catch { /* Preferences still apply for the current page. */ }
}

export function fitMenu(panel, x, y) {
    if (!panel) return;
    const box = panel.getBoundingClientRect();
    const margin = 8;
    const left = x + box.width <= window.innerWidth - margin ? x : x - box.width;
    const top = y + box.height <= window.innerHeight - margin ? y : y - box.height;
    panel.style.left = Math.max(margin, Math.min(left, window.innerWidth - box.width - margin)) + "px";
    panel.style.top = Math.max(margin, Math.min(top, window.innerHeight - box.height - margin)) + "px";
}

// Coordinates are CSS pixels in the measured surface. The host only fits its controls.
export function fitSmartPanels(root, left, top, right, bottom, focusSuccessor) {
    if (!root) return;
    const functions = root.querySelector(".smart-functions");
    const successors = root.querySelector(".smart-successors");
    const width = root.clientWidth, height = root.clientHeight, margin = 6, gap = 10;
    const center = (left + right) / 2;
    const clamp = (n, low, high) => Math.max(low, Math.min(n, high));
    const box = (x, y, w, h) => ({ x: clamp(x, margin, width - margin - w), y: clamp(y, margin, height - margin - h), w, h });
    const intersects = (a, b) => a.x < b.x + b.w && a.x + a.w > b.x && a.y < b.y + b.h && a.y + a.h > b.y;
    const place = (el, rect) => { el.style.left = rect.x + "px"; el.style.top = rect.y + "px"; };
    const body = { x: left, y: top, w: right - left, h: bottom - top };
    const w = functions.offsetWidth, h = functions.offsetHeight;
    const stripOptions = [box(center - w / 2, top - h - gap, w, h), box(right + gap, top, w, h),
        box(left - gap - w, top, w, h), box(center - w / 2, bottom + gap, w, h)];
    const strip = stripOptions.find(p => !intersects(p, body)) ?? stripOptions[0];
    place(functions, strip);
    if (successors) {
        const panelWidth = successors.offsetWidth;
        const spaces = [
            { start: Math.max(bottom, strip.y + strip.h) + gap, end: height - margin },
            { start: margin, end: Math.min(top, strip.y) - gap }
        ];
        const desired = successors.scrollHeight + successors.offsetHeight - successors.clientHeight;
        const available = s => s.end - s.start;
        const area = spaces.find(s => available(s) >= desired) ?? (available(spaces[0]) >= available(spaces[1]) ? spaces[0] : spaces[1]);
        const panelHeight = Math.min(desired, Math.max(40, available(area)));
        successors.style.maxHeight = panelHeight + "px";
        place(successors, box(center - panelWidth / 2, area === spaces[0] ? area.start : area.end - panelHeight, panelWidth, panelHeight));
    }
    root.style.visibility = "visible";
    if (focusSuccessor) {
        const sameTool = [...root.querySelectorAll("button[data-successor]")].find(b => b.dataset.successor === focusSuccessor);
        (sameTool ?? functions.querySelector("button:not(:disabled)"))?.focus({ preventScroll: true });
    }
}
