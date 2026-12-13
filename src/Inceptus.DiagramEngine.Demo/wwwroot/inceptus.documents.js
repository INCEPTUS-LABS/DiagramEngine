export function downloadFile(bytes, contentType, fileName) {
    if (!(bytes instanceof Uint8Array)) {
        throw new TypeError("Download bytes must be a Uint8Array.");
    }
    if (typeof contentType !== "string" || contentType.trim().length === 0) {
        throw new TypeError("Download content type must be a non-empty string.");
    }
    if (typeof fileName !== "string" || fileName.trim().length === 0) {
        throw new TypeError("Download file name must be a non-empty string.");
    }

    const blob = new Blob([bytes], { type: contentType });
    const objectUrl = URL.createObjectURL(blob);
    const anchor = document.createElement("a");
    try {
        anchor.href = objectUrl;
        anchor.download = fileName;
        anchor.hidden = true;
        document.body.appendChild(anchor);
        anchor.click();
    } finally {
        anchor.remove();
        URL.revokeObjectURL(objectUrl);
    }
}

// Host-owned focus mechanics only. No canvas DOM inspection or native key dispatch.
export function focusHostPanel(panel, trap) {
    if (!panel) return;
    const controls = () => Array.from(panel.querySelectorAll("button:not(:disabled), input:not(:disabled), select:not(:disabled), textarea:not(:disabled), a[href]"));
    const initial = controls();
    (initial.find(control => control.dataset?.autofocus !== undefined) ?? initial[0] ?? panel).focus();
    panel.onkeydown = event => {
        if (!trap || event.key !== "Tab") return;
        const items = controls();
        const first = items[0] ?? panel;
        const last = items[items.length - 1] ?? panel;
        if (event.shiftKey && (document.activeElement === first || document.activeElement === panel)) {
            event.preventDefault(); last.focus();
        } else if (!event.shiftKey && document.activeElement === last) {
            event.preventDefault(); first.focus();
        }
    };
}


