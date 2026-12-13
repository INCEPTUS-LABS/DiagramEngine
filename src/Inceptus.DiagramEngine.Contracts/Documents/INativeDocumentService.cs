using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Contracts.Documents;

public enum NativePreparationMode { Strict, RecoverRouting }
public enum PreparedDocumentOrigin { StrictNativeRead, SnapshotPreparation, Recovered }
public sealed class PreparedDocument
{
    internal PreparedDocument(DocumentSnapshot document, PreparedDocumentOrigin origin, ImmutableArray<Diagnostic> changes)
    { Document = document; Origin = origin; Changes = changes; }
    public DocumentSnapshot Document { get; }
    public PreparedDocumentOrigin Origin { get; }
    public ImmutableArray<Diagnostic> Changes { get; }
}
public sealed class NativeReadOptions(int maximumBytes = 64 * 1024 * 1024)
{
    public int MaximumBytes { get; } = maximumBytes;
}
public sealed class NativePreparationOptions(NativePreparationMode mode = NativePreparationMode.Strict)
{
    public NativePreparationMode Mode { get; } = mode;
}
public interface INativeDocumentService
{
    ValueTask<Operation<PreparedDocument>> ReadAsync(Stream source, NativeReadOptions options, CancellationToken cancellationToken = default);
    ValueTask<Operation<PreparedDocument>> PrepareAsync(DocumentSnapshot source, NativePreparationOptions options, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> WriteAsync(DocumentSnapshot source, Stream destination, CancellationToken cancellationToken = default);
}
