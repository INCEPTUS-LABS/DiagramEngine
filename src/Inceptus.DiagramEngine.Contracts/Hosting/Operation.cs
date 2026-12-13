using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public enum OperationStatus { Succeeded, NoChange, Rejected, Stale, Unavailable, Cancelled, TimedOut, Failed, Disposed }
[Flags]
public enum OperationEffect { None = 0, TransientChanged = 1, NativeCommitted = 2, HistoryChanged = 4, AttachmentChanged = 8, SurfaceChanged = 16 }
public enum DiagnosticPhase { Input, Access, Planning, Command, Runtime, Surface, Resource, Observation, IO }
public readonly record struct Unit;
public readonly record struct OperationId(Guid Issuer, long Attempt);
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716", Justification = "Owner-accepted public contract name.")]
public readonly struct Optional<T>
{
    private readonly T? _value;
    public Optional(T value) { ArgumentNullException.ThrowIfNull(value); _value = value; HasValue = true; }
    public bool HasValue { get; }
    public T Value => HasValue ? _value! : throw new InvalidOperationException("No value is present.");
    public static implicit operator Optional<T>(T value) => new(value);
}
public sealed record CommitReceipt(Guid SessionId, Guid AttachmentId, DocumentId DocumentId,
    DocumentRevision BeforeRevision, DocumentRevision AfterRevision, Guid ChangeId);
public sealed record HistoryReceipt(long Generation, Optional<CommitReceipt> Commit);
public sealed record OperationDiagnostic(string Code, DiagnosticSeverity Severity, DiagnosticPhase Phase, string Message);
public sealed record Operation<T>
{
    internal Operation(OperationId id, OperationStatus status, Optional<T> value = default,
        OperationEffect effect = OperationEffect.None, Optional<CommitReceipt> commit = default,
        Optional<long> stateVersion = default, ImmutableArray<OperationDiagnostic> diagnostics = default)
    {
        if (status == OperationStatus.Succeeded && !value.HasValue)
            throw new ArgumentException("Success requires a value.", nameof(value));
        if (status is not OperationStatus.Succeeded and not OperationStatus.NoChange && (value.HasValue || effect != OperationEffect.None || commit.HasValue))
            throw new ArgumentException("An unsuccessful operation cannot carry a completed effect or value.", nameof(status));
        if (commit.HasValue != effect.HasFlag(OperationEffect.NativeCommitted))
            throw new ArgumentException("A native effect and its receipt must occur together.", nameof(commit));
        Id = id; Status = status; Value = value; Effect = effect; Commit = commit; StateVersion = stateVersion;
        Diagnostics = diagnostics.IsDefault ? [] : diagnostics;
    }
    public OperationId Id { get; }
    public OperationStatus Status { get; }
    public Optional<T> Value { get; }
    public OperationEffect Effect { get; }
    public Optional<CommitReceipt> Commit { get; }
    public Optional<long> StateVersion { get; }
    public ImmutableArray<OperationDiagnostic> Diagnostics { get; }
}
