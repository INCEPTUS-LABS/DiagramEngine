using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public sealed class SessionGuard
{
    internal SessionGuard(Guid sessionId, long emptyGeneration) { SessionId = sessionId; EmptyGeneration = emptyGeneration; }
    public Guid SessionId { get; }
    public long EmptyGeneration { get; }
}
public sealed class DocumentGuard
{
    internal DocumentGuard(Guid sessionId, Guid attachmentId, DocumentId documentId, DocumentRevision revision)
    { SessionId = sessionId; AttachmentId = attachmentId; DocumentId = documentId; Revision = revision; }
    public Guid SessionId { get; }
    public Guid AttachmentId { get; }
    public DocumentId DocumentId { get; }
    public DocumentRevision Revision { get; }
}
public sealed class HistoryGuard
{
    internal HistoryGuard(DocumentGuard document, long generation) { Document = document; Generation = generation; }
    public DocumentGuard Document { get; }
    public long Generation { get; }
}
public abstract record DocumentInstallationExpectation
{
    private DocumentInstallationExpectation() { }
    public sealed record Empty(SessionGuard Guard) : DocumentInstallationExpectation;
    public sealed record Active(DocumentGuard Guard) : DocumentInstallationExpectation;
}
public sealed class SaveCheckpoint
{
    internal SaveCheckpoint(DocumentGuard document) { Document = document; TokenId = Guid.NewGuid(); }
    public DocumentGuard Document { get; }
    public Guid TokenId { get; }
    internal bool Acknowledged { get; set; }
}
public sealed record Availability<T>
{
    private Availability(Optional<T> value, string? reason) { Value = value; Reason = reason; }
    public Optional<T> Value { get; }
    public string? Reason { get; }
    public bool IsAvailable => Value.HasValue;
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "Typed factories for the accepted closed availability cases.")]
    public static Availability<T> Available(T value) => new(new Optional<T>(value), null);
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1000", Justification = "Typed factories for the accepted closed availability cases.")]
    public static Availability<T> Unavailable(string reason) => new(default, reason);
}
