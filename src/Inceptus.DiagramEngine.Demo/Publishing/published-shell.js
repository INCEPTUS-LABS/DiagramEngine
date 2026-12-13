// Application-owned offline controls. The engine receives only the canvas and data.
globalThis.DiagramDemoPublishedShell = Object.freeze({
    mount() {
        const status = document.getElementById("viewer-status");
        if (status) { status.textContent = ""; status.hidden = true; }
        const canvas = document.getElementById("process-canvas");
        const start = document.getElementById("start-process");
        const guidance = document.getElementById("start-guidance");
        const plus = document.getElementById("zoom-in");
        const minus = document.getElementById("zoom-out");
        const fit = document.getElementById("fit-process");
        const reset = document.getElementById("reset-process");
        const measurements = document.getElementById("reference-measurements");
        const measure = document.getElementById("measure-process");
        const output = document.getElementById("process-measurements");
        let mounted;
        try { mounted = InceptusPublishedProcess.mount({ canvas, process: globalThis.__INCEPTUS_PUBLISHED_PROCESS__ }); }
        catch { return null; }
        if (mounted.status !== "Succeeded") return null;
        const surface = mounted.value;
        const present = state => {
            if (status) {
                const messages = { RuntimeFailed: "Process execution failed.", RenderFailed: "The process could not be drawn.",
                    SurfaceUnavailable: "The canvas has no visible area.", Disposed: "The viewer is closed." };
                status.textContent = state.reasonCodes.map(code => messages[code] ?? code).join(" ");
                status.hidden = !status.textContent;
            }
            if (start) {
                start.disabled = !state.canActivateOnlyStart;
                start.title = state.canActivateOnlyStart ? "Start" : "Click a Start element in the diagram.";
            }
            if (guidance) {
                guidance.textContent = "Click a Start element in the diagram.";
                guidance.hidden = state.canActivateOnlyStart;
            }
        };
        present(surface.captureState());
        const observed = surface.subscribe(present);
        const startClick = () => surface.activateOnlyStart();
        const zoomIn = () => surface.zoomTo({ scale: surface.captureState().viewport.scale * 1.2 });
        const zoomOut = () => surface.zoomTo({ scale: surface.captureState().viewport.scale / 1.2 });
        const fitClick = () => surface.fit();
        const resetClick = () => surface.reset();
        // Opt-in source Demo measurements. This is application UI, never runtime policy.
        if (measurements && typeof location !== "undefined") measurements.hidden = !new URLSearchParams(location.search).has("measure");
        let disposed = false;
        const frames = new Map();
        const nextFrame = () => new Promise(resolve => {
            if (disposed) { resolve(false); return; }
            const id = requestAnimationFrame(() => { frames.delete(id); resolve(!disposed); });
            frames.set(id, resolve);
        });
        const measureClick = async () => {
            if (!measure || !output || measure.disabled || disposed) return;
            measure.disabled = true;
            try {
                for (const kind of ["Start", "pan", "zoom"]) {
                    const samples = [];
                    for (let index = 0; index < 35; index++) {
                        if (kind === "Start") surface.reset();
                        if (!await nextFrame()) return;
                        const started = performance.now();
                        const result = kind === "Start" ? surface.activateOnlyStart() : kind === "pan" ?
                            surface.panBy({ x: index % 2 ? 8 : -8, y: 0 }) :
                            surface.zoomTo({ scale: index % 2 ? .8 : 1 });
                        if (result.status !== "Succeeded" || !await nextFrame() || !surface.captureState().surfaceAvailable) {
                            output.textContent += `${kind}: incomplete (${result.status}).\n`; return;
                        }
                        const elapsed = performance.now() - started;
                        if (index >= 5) samples.push(elapsed);
                    }
                    samples.sort((a, b) => a - b);
                    output.textContent += `${kind}: warmup=5 n=30 p95=${samples[28].toFixed(3)} ms max=${samples[29].toFixed(3)} ms; public request to following renderer frame, not physical paint.\n`;
                }
            } finally { if (!disposed) measure.disabled = false; }
        };
        start?.addEventListener("click", startClick);
        plus?.addEventListener("click", zoomIn);
        minus?.addEventListener("click", zoomOut);
        fit?.addEventListener("click", fitClick);
        reset?.addEventListener("click", resetClick);
        measure?.addEventListener("click", measureClick);
        return Object.freeze({ surface, dispose() {
            if (disposed) return;
            disposed = true;
            if (observed.status === "Succeeded") observed.value.dispose();
            start?.removeEventListener("click", startClick);
            plus?.removeEventListener("click", zoomIn);
            minus?.removeEventListener("click", zoomOut);
            fit?.removeEventListener("click", fitClick);
            reset?.removeEventListener("click", resetClick);
            measure?.removeEventListener("click", measureClick);
            for (const [id, resolve] of frames) { cancelAnimationFrame(id); resolve(false); }
            frames.clear();
            surface.dispose();
        } });
    }
});
