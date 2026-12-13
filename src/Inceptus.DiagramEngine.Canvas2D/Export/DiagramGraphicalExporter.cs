using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.Canvas2D.Export;

public interface IDiagramGraphicalExporter
{
    ValueTask<Operation<GraphicalArtifact>> ExportAsync(PresentationCapture capture,
        Contracts.Hosting.GraphicalExportOptions options, CancellationToken cancellationToken = default);
}

/// <summary>Exports an immutable capture, including intentionally historical captures.</summary>
public sealed class DiagramGraphicalExporter : IDiagramGraphicalExporter
{
    private readonly Canvas2DGraphicalExporter? _backend;
    public DiagramGraphicalExporter(IJSRuntime? javascript = null) => _backend = javascript is null ? null : new(javascript);
    private readonly Guid _identity = Guid.NewGuid();
    private long _attempt;
    public async ValueTask<Operation<GraphicalArtifact>> ExportAsync(PresentationCapture capture,
        Contracts.Hosting.GraphicalExportOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(options);
        var id = new OperationId(_identity, Interlocked.Increment(ref _attempt));
        if (!Enum.IsDefined(options.Format) || options.MaximumBytes is < 1024 * 1024 or > 512L * 1024 * 1024)
            return new(id, OperationStatus.Rejected, diagnostics: [new("GRAPHICAL_EXPORT_OPTIONS", Contracts.Diagnostics.DiagnosticSeverity.Error, DiagnosticPhase.Input, "Invalid graphical export options.")]);
        try
        {
            var raw = PresentationCaptureMaterializer.Materialize(capture);
            using var scene = raw.Scene;
            var prepared = GraphicalExportPreparer.Prepare(raw, new(options.Margin, options.RasterScale), cancellationToken);
            if (!prepared.Succeeded) return new(id, OperationStatus.Rejected, diagnostics: OperationDiagnostics.Copy(prepared.Diagnostics, DiagnosticPhase.Input, 32));
            var format = options.Format == GraphicalFormat.Svg ? GraphicalExportFormat.Svg : GraphicalExportFormat.Png;
            if (format == GraphicalExportFormat.Png && _backend is null)
                return new(id, OperationStatus.Unavailable, diagnostics: [new("GRAPHICAL_EXPORT_BROWSER_REQUIRED", Contracts.Diagnostics.DiagnosticSeverity.Error, DiagnosticPhase.Resource, "PNG encoding requires a browser.")]);
            var result = format == GraphicalExportFormat.Svg ? SvgGraphicalExporter.Export(prepared.Scene!, new GraphicalExportResources
            { Images = capture.Resources.Images, Fonts = capture.Resources.Fonts, DefaultFontFamily = capture.Resources.DefaultFontFamily }, cancellationToken) :
                await _backend!.ExportCapturedAsync(prepared.Scene!, format, capture.Resources, cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded) return new(id, result.Status == GraphicalExportStatus.Cancelled ? OperationStatus.Cancelled : OperationStatus.Failed,
                diagnostics: OperationDiagnostics.Copy(result.Diagnostics, DiagnosticPhase.Resource, 32));
            if (result.Artifact!.Content.Length > options.MaximumBytes)
                return new(id, OperationStatus.Rejected, diagnostics: [new("GRAPHICAL_EXPORT_LIMIT", Contracts.Diagnostics.DiagnosticSeverity.Error, DiagnosticPhase.Resource, "The artifact exceeds the configured byte limit.")]);
            return new(id, OperationStatus.Succeeded, new GraphicalArtifact(result.Artifact.Content, result.Artifact.ContentType,
                format == GraphicalExportFormat.Png ? new(Math.Ceiling(prepared.Scene!.Bounds.Width * options.RasterScale), Math.Ceiling(prepared.Scene.Bounds.Height * options.RasterScale)) : null,
                capture.CaptureId));
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return new(id, OperationStatus.Cancelled); }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException and not AccessViolationException)
        {
            return new(id, OperationStatus.Failed, diagnostics: [new("GRAPHICAL_EXPORT_FAILED", Contracts.Diagnostics.DiagnosticSeverity.Error,
                DiagnosticPhase.Resource, "The graphical artifact could not be completed.")]);
        }
    }
}
