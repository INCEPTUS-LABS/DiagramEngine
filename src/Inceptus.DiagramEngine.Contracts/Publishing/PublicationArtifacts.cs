using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Contracts.Publishing;

public sealed record PublishedShellAssets(ImmutableArray<byte> IndexHtml, ImmutableArray<byte> StylesCss,
    string Identity, string Version);
public sealed record PublicationProvenance(Guid CaptureId, DocumentGuard Source, string EngineRuntime,
    string ShellIdentity, string ShellVersion);
public sealed record PublishedProcessArtifact(ImmutableArray<byte> Archive, ImmutableArray<byte> ProcessJson,
    PublishedProcessSnapshot Snapshot, PublicationProvenance Provenance);
