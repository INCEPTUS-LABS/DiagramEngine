using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed partial class EditingSession
{
    private ValueTask<Operation<T>> UnderHostingTransientGateAsync<T>(Func<ValueTask<Operation<T>>> action,
        CancellationToken cancellationToken, Func<bool>? guard = null, bool redrawCurrentOnly = false) =>
        UnderHostingGateAsync(async () => await PresentHostingTransientUnderGateAsync(
            await action().ConfigureAwait(false), cancellationToken, redrawCurrentOnly).ConfigureAwait(false), cancellationToken, guard);

    private async ValueTask<Operation<T>> PresentHostingTransientUnderGateAsync<T>(Operation<T> operation, CancellationToken cancellationToken,
        bool redrawCurrentOnly = false)
    {
        if (!operation.Effect.HasFlag(OperationEffect.TransientChanged) || _renderer is null) return operation;
        // The transient state is already installed. A later renderer failure/cancellation
        // must not claim that the selection/tool/preference change never happened.
        var diagnostics = operation.Diagnostics;
        try
        {
            if (redrawCurrentOnly)
            {
                // Grid preferences are renderer inputs, not Scene or native geometry.
                // Preserve the acknowledged content and the current derived artifacts.
                var result = await RenderCurrentCoreAsync(cancellationToken).ConfigureAwait(false);
                if (!result.Succeeded) diagnostics = diagnostics.AddRange(OperationDiagnostics.Copy(result.Diagnostics,
                    DiagnosticPhase.Runtime, _hostingOptions!.Limits.OperationDiagnostics));
            }
            else
            {
                Task<EditingSessionOperationResult>? run;
                lock (_sync)
                {
                    if (_closing || _closed || _document is null || _compatibleArtifacts is null) return operation;
                    run = BeginRun(_document.CaptureSnapshot(), _compatibleArtifacts, cancellationToken, _generation,
                        transientSource: _currentScene).Task;
                }
                if (run is not null)
                {
                    var result = await run.ConfigureAwait(false);
                    if (!result.Succeeded) diagnostics = diagnostics.AddRange(OperationDiagnostics.Copy(result.Diagnostics,
                        DiagnosticPhase.Runtime, _hostingOptions!.Limits.OperationDiagnostics));
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested || _closing)
        {
            diagnostics = diagnostics.Add(new("DIAGRAM_TRANSIENT_PRESENTATION_CANCELLED", Inceptus.DiagramEngine.Contracts.Diagnostics.DiagnosticSeverity.Warning,
                DiagnosticPhase.Runtime, "The transient state changed, but its presentation was cancelled."));
        }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            diagnostics = diagnostics.Add(new("DIAGRAM_TRANSIENT_PRESENTATION_FAILED", Inceptus.DiagramEngine.Contracts.Diagnostics.DiagnosticSeverity.Warning,
                DiagnosticPhase.Runtime, "The transient state changed, but its presentation failed."));
        }
        return new(operation.Id, operation.Status, operation.Value, operation.Effect, operation.Commit, operation.StateVersion, BoundHostingDiagnostics(diagnostics));
    }
}
