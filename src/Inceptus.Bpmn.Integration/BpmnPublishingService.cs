using System.Collections.Immutable;
using System.Text;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Organizational.Semantics;

namespace Inceptus.Bpmn.Integration;

public sealed record BpmnPublicationOptions
{
    public bool IncludePools { get; init; }
    public BpmnPublishingInitialViewMode InitialViewMode { get; init; }
    public long MaximumArtifactBytes { get; init; } = 128L * 1024 * 1024;
    public int MaximumHtmlBytes { get; init; } = 1024 * 1024;
    public int MaximumCssBytes { get; init; } = 1024 * 1024;
}
public interface IBpmnPublishingService
{
    ValueTask<Operation<PublishedProcessArtifact>> GenerateAsync(PresentationCapture capture,
        BpmnPublicationOptions options, PublishedShellAssets shell, CancellationToken cancellationToken = default);
}

public sealed class BpmnPublishingService : IBpmnPublishingService
{
    private readonly Guid _identity = Guid.NewGuid();
    private long _attempt;
    public ValueTask<Operation<PublishedProcessArtifact>> GenerateAsync(PresentationCapture capture,
        BpmnPublicationOptions options, PublishedShellAssets shell, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(capture);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(shell);
        var id = new OperationId(_identity, Interlocked.Increment(ref _attempt));
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromResult(new Operation<PublishedProcessArtifact>(id, OperationStatus.Cancelled));
        if (!Enum.IsDefined(options.InitialViewMode) || options.MaximumArtifactBytes is < 1024 * 1024 or > 512L * 1024 * 1024 ||
            options.MaximumHtmlBytes is < 64 * 1024 or > 4 * 1024 * 1024 || options.MaximumCssBytes is < 64 * 1024 or > 4 * 1024 * 1024)
            return Failure("PUBLISH_OPTIONS_INVALID", "Invalid publication resource limits or initial view mode.");
        if (!ValidAsset(shell.IndexHtml, options.MaximumHtmlBytes) || !ValidAsset(shell.StylesCss, options.MaximumCssBytes) ||
            string.IsNullOrWhiteSpace(shell.Identity) || string.IsNullOrWhiteSpace(shell.Version) || shell.Identity.Length > 256 || shell.Version.Length > 256)
            return Failure("PUBLISH_SHELL_INVALID", "Provide complete UTF-8 application shell assets and bounded identity/version values.");
        PublishedInitialView? initial = null;
        if (options.InitialViewMode == BpmnPublishingInitialViewMode.CurrentEditorView)
        {
            if (capture.PresentationContext is not ProcessScopePresentationContext || capture.Viewport.VisibleDocumentRegion is not { IsEmpty: false } region)
                return Failure("PUBLISH_INITIAL_VIEW_INVALID", "A captured Process viewport is required.");
            initial = new(new(region.X, region.Y, region.Width, region.Height));
        }
        var result = new BpmnPublicationCompiler(shell).Generate(capture, options.IncludePools, initial);
        if (cancellationToken.IsCancellationRequested) return ValueTask.FromResult(new Operation<PublishedProcessArtifact>(id, OperationStatus.Cancelled));
        if (!result.Succeeded) return ValueTask.FromResult(new Operation<PublishedProcessArtifact>(id, OperationStatus.Rejected,
            diagnostics: OperationDiagnostics.Copy(result.Diagnostics, DiagnosticPhase.Planning, 32)));
        var package = result.Package!;
        if (package.Archive.Length > options.MaximumArtifactBytes || package.ProcessJson.Length > options.MaximumArtifactBytes)
            return Failure("PUBLISH_ARTIFACT_LIMIT", "The complete publication exceeds the configured byte limit.");
        var runtime = PublishedProcessPackageBuilder.RuntimeIdentity;
        var artifact = new PublishedProcessArtifact(package.Archive, package.ProcessJson, package.Snapshot,
            new(capture.CaptureId, capture.View.Document, runtime, shell.Identity, shell.Version));
        return ValueTask.FromResult(new Operation<PublishedProcessArtifact>(id, OperationStatus.Succeeded, artifact,
            diagnostics: OperationDiagnostics.Copy(result.Diagnostics, DiagnosticPhase.Planning, 32)));

        ValueTask<Operation<PublishedProcessArtifact>> Failure(string code, string message) => ValueTask.FromResult(
            new Operation<PublishedProcessArtifact>(id, OperationStatus.Rejected,
                diagnostics: [new(code, DiagnosticSeverity.Error, DiagnosticPhase.Input, message)]));
    }

    private static bool ValidAsset(ImmutableArray<byte> bytes, int maximum)
    {
        if (bytes.IsDefaultOrEmpty || bytes.Length > maximum) return false;
        try { return !new UTF8Encoding(false, true).GetString(bytes.AsSpan()).Contains('\0', StringComparison.Ordinal); }
        catch (DecoderFallbackException) { return false; }
    }
}
