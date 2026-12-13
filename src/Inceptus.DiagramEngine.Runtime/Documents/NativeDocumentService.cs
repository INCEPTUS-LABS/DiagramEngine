using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Runtime.Documents;

/// <summary>Strict immutable native I/O, independent of any attached session.</summary>
public sealed class NativeDocumentService : INativeDocumentService
{
    private readonly Guid _issuer = Guid.NewGuid();
    private long _attempt;
    private readonly IElementConnectorAnchorPolicyProvider _anchors;
    private readonly int _maximumBytes;
    public NativeDocumentService(IElementConnectorAnchorPolicyProvider? anchorPolicies = null, int maximumBytes = 64 * 1024 * 1024)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumBytes, 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maximumBytes, 512 * 1024 * 1024);
        _anchors = anchorPolicies ?? ElementConnectorAnchorPolicyRegistry.Default;
        _maximumBytes = maximumBytes;
    }
    private Operation<T> Result<T>(OperationStatus status, Optional<T> value = default, IEnumerable<Diagnostic>? diagnostics = null) =>
        new(new OperationId(_issuer, Interlocked.Increment(ref _attempt)), status, value,
            diagnostics: OperationDiagnostics.Copy(diagnostics, DiagnosticPhase.IO));

    public async ValueTask<Operation<PreparedDocument>> ReadAsync(Stream source, NativeReadOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaximumBytes, 1024 * 1024);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.MaximumBytes, 512 * 1024 * 1024);
        try
        {
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            while (true)
            {
                var count = await source.ReadAsync(chunk, cancellationToken).ConfigureAwait(false);
                if (count == 0) break;
                if (buffer.Length + count > Math.Min(options.MaximumBytes, _maximumBytes))
                    return Result<PreparedDocument>(OperationStatus.Rejected, diagnostics: [new Diagnostic("DIAGRAM_LIMIT_EXCEEDED", DiagnosticSeverity.Error, "Native input exceeds the configured byte limit.")]);
                buffer.Write(chunk, 0, count);
            }
            cancellationToken.ThrowIfCancellationRequested();
            var imported = NativeDocumentSerializer.Import(buffer.ToArray(), _anchors);
            return imported.Document is { } document
                ? Result<PreparedDocument>(OperationStatus.Succeeded, new PreparedDocument(document.CaptureSnapshot(), PreparedDocumentOrigin.StrictNativeRead, []))
                : Result<PreparedDocument>(OperationStatus.Rejected, diagnostics: imported.Diagnostics);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return Result<PreparedDocument>(OperationStatus.Cancelled); }
        catch (Exception exception) when (exception is IOException or NotSupportedException or ObjectDisposedException)
        { return Result<PreparedDocument>(OperationStatus.Failed, diagnostics: [new Diagnostic("DIAGRAM_IO_FAILED", DiagnosticSeverity.Error, "Native input could not be read.")]); }
    }

    public ValueTask<Operation<PreparedDocument>> PrepareAsync(DocumentSnapshot source, NativePreparationOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        if (cancellationToken.IsCancellationRequested)
            return ValueTask.FromResult(Result<PreparedDocument>(OperationStatus.Cancelled));
        if (options.Mode != NativePreparationMode.Strict)
            return ValueTask.FromResult(Result<PreparedDocument>(OperationStatus.Rejected, diagnostics: [new Diagnostic("DIAGRAM_RECOVERY_UNSUPPORTED", DiagnosticSeverity.Error, "This native service supports strict preparation only.")]));
        var diagnostics = DocumentInvariantValidator.Validate(source, _anchors, requirePreparedRouting: true);
        return ValueTask.FromResult(diagnostics.IsEmpty
            ? Result<PreparedDocument>(OperationStatus.Succeeded, new PreparedDocument(source, PreparedDocumentOrigin.SnapshotPreparation, []))
            : Result<PreparedDocument>(OperationStatus.Rejected, diagnostics: diagnostics));
    }

    public async ValueTask<Operation<Unit>> WriteAsync(DocumentSnapshot source, Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(destination);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var bytes = NativeDocumentSerializer.Export(source);
            if (bytes.Length > _maximumBytes) return Result<Unit>(OperationStatus.Rejected, diagnostics: [new Diagnostic("DIAGRAM_LIMIT_EXCEEDED", DiagnosticSeverity.Error, "Native output exceeds the configured byte limit.")]);
            await destination.WriteAsync(bytes.AsMemory(), cancellationToken).ConfigureAwait(false);
            return Result<Unit>(OperationStatus.Succeeded, new Unit());
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { return Result<Unit>(OperationStatus.Cancelled); }
        catch (ArgumentException) { return Result<Unit>(OperationStatus.Rejected); }
        catch (Exception exception) when (exception is IOException or NotSupportedException or ObjectDisposedException)
        { return Result<Unit>(OperationStatus.Failed, diagnostics: [new Diagnostic("DIAGRAM_IO_FAILED", DiagnosticSeverity.Error, "Native output could not be written. The caller-owned stream may contain a partial write.")]); }
    }
}
