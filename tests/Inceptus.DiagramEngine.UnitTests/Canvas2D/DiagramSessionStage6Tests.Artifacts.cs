using System.Collections.Immutable;
using System.IO.Compression;
using System.Text;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Demo.Publishing;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionStage6Tests
{
    private static async Task<(IDiagramSession Session, DiagramSessionStage4Tests.Surface Surface)> Sample(
        string template = "sample:12", NativeAccessMode mode = NativeAccessMode.Editable)
    {
        var session = (await new DiagramSessionFactory().CreateAsync(new(mode, CanvasSurfaceTemplates.Contributions(), new()))).Value.Value;
        var surface = new DiagramSessionStage4Tests.Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(surface);
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.CreateAsync(new(template, ActionArguments.Empty, new()),
            new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value))).Status);
        await Ready(session);
        return (session, surface);
    }
    private static async Task Ready(IDiagramSession session) => Assert.Equal(OperationStatus.Succeeded,
        (await session.WaitForIdleAsync(new(session.CaptureState().Guards.Document.Value.Value.AttachmentId,
            Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame))).Status);
    private static async Task<PresentationCapture> Capture(IDiagramSession session)
    {
        var result = await session.Presentation.CaptureAsync(session.CaptureState().Guards.View.Value.Value);
        Assert.True(result.Status == OperationStatus.Succeeded, string.Join(";", result.Diagnostics));
        return result.Value.Value;
    }
    private static DecorationBatch TextBatch(PresentationCapture capture, long revision, string text = "passive annotation")
    {
        var part = capture.Data.DecorationParts.First(p => p.Kind == Canvas2DDecorationPartKind.NodeBody);
        var provider = new Canvas2DSceneContributorId("test:stage6");
        return new(revision, provider, new([new Canvas2DSceneItem(Canvas2DSceneObjectIdentity.ForExtension(provider, "text"),
            Canvas2DSceneLayer.Decoration, 0, Canvas2DSceneGeometry.Text(new RectD(part.Item.Bounds.Left, part.Item.Bounds.Bottom + 8, 120, 18), text),
            part.CreateOrigin("text"), style: new Canvas2DSceneStyle(fill: "#112233", fontFamily: capture.Resources.DefaultFontFamily))]),
            Canvas2DDecorationResourceSet.Empty);
    }

    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task Stage6PassiveContentIsRenderedButExcludedFromNativeGeometryAndExport(NativeAccessMode mode)
    {
        var (session, surface) = await Sample(mode: mode);
        await using var owned = session;
        var engine = DiagramSessionFactory.Resolve(session);
        var before = engine.CaptureState();
        var capture = await Capture(session);
        var bytes = NativeDocumentSerializer.Export(capture.Document);
        var batch = TextBatch(capture, 1);
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.ReplaceDecorationsAsync(batch, session.CaptureState().Guards.Decoration.Value.Value)).Status);
        Assert.Contains(surface.Execution.LastFrame!.Items, item => item.Content == "passive annotation");
        var after = engine.CaptureState();
        Assert.Same(before.CurrentScene, after.CurrentScene);
        Assert.Same(before.ProjectedGraph, after.ProjectedGraph);
        Assert.Same(before.LayoutResult, after.LayoutResult);
        Assert.Same(before.RoutingResult, after.RoutingResult);
        Assert.Equal(before.HistoryStatus, after.HistoryStatus);
        Assert.Equal(before.EditorState, after.EditorState);
        var exportedCapture = await Capture(session);
        Assert.DoesNotContain(exportedCapture.Data.Items, item => item.Geometry.Content == "passive annotation");
        var svg = await new DiagramGraphicalExporter().ExportAsync(exportedCapture, new(GraphicalFormat.Svg));
        Assert.Equal(OperationStatus.Succeeded, svg.Status);
        Assert.DoesNotContain("passive annotation", Encoding.UTF8.GetString(svg.Value.Value.Bytes.AsSpan()), StringComparison.Ordinal);
        Assert.Same(capture.Document, session.Documents.Capture().Value.Value.Document);
        Assert.True(bytes.AsSpan().SequenceEqual(NativeDocumentSerializer.Export(session.Documents.Capture().Value.Value.Document).AsSpan()));
        await session.Presentation.ClearDecorationsAsync(session.CaptureState().Guards.Decoration.Value.Value);
        Assert.DoesNotContain(surface.Execution.LastFrame!.Items, item => item.Content == "passive annotation");
    }

    [Fact]
    public async Task Stage6InvalidContentAndResourcesPreserveLastAcceptedBatchAtomically()
    {
        var (session, surface) = await Sample();
        await using var owned = session;
        var capture = await Capture(session);
        var batch = TextBatch(capture, 1);
        await session.Presentation.ReplaceDecorationsAsync(batch, session.CaptureState().Guards.Decoration.Value.Value);
        var guard = session.CaptureState().Guards.Decoration.Value.Value;
        var frame = surface.Execution.LastFrame;
        var unsafeSvg = new Canvas2DDecorationResourceSet([new("test:unsafe", "<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>")]);
        Assert.Equal(OperationStatus.Rejected, (await session.Presentation.ReplaceDecorationsAsync(batch with { ApplicationRevision = 2, Resources = unsafeSvg }, guard)).Status);
        Assert.Equal(OperationStatus.Rejected, (await session.Presentation.ReplaceDecorationsAsync(batch with
        {
            ApplicationRevision = 2,
            Content = new([capture.Data.Items.First()])
        }, guard)).Status);
        Assert.Equal(OperationStatus.Rejected, (await session.Presentation.ReplaceDecorationsAsync(null!, guard)).Status);
        Assert.Same(frame, surface.Execution.LastFrame);
        Assert.Equal(guard.Generation, session.CaptureState().Guards.Decoration.Value.Value.Generation);
        Assert.Equal(1, session.CaptureState().Guards.Decoration.Value.Value.ApplicationRevision);
    }

    [Fact]
    public async Task Stage6RenderFailurePreservesAcceptedRevisionAndClearWorksAfterDetach()
    {
        var (session, surface) = await Sample();
        await using var owned = session;
        var batch = TextBatch(await Capture(session), 8);
        surface.Execution.RenderException = new InvalidOperationException("controlled graphics failure");
        var accepted = await session.Presentation.ReplaceDecorationsAsync(batch, session.CaptureState().Guards.Decoration.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, accepted.Status);
        Assert.False(accepted.Value.Value.Presented);
        Assert.Equal(8, accepted.Value.Value.Guard.ApplicationRevision);
        surface.Execution.RenderException = null;
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.RetryRenderAsync(session.CaptureState().SurfaceInfo.Value.Value.Lease)).Status);
        Assert.Contains(surface.Execution.LastFrame!.Items, item => item.Content == "passive annotation");
        await DiagramSessionFactory.Resolve(session).DetachHostingSurfaceAsync(surface);
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.ClearDecorationsAsync(session.CaptureState().Guards.Decoration.Value.Value)).Status);
        Assert.Equal(8, session.CaptureState().Guards.Decoration.Value.Value.ApplicationRevision);
        var remounted = new DiagramSessionStage4Tests.Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(remounted);
        await Ready(session);
        Assert.DoesNotContain(remounted.Execution.LastFrame!.Items, item => item.Content == "passive annotation");
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("url")]
    [InlineData("throw")]
    public async Task Stage6ResourceCaptureFailureReturnsNoPartialArtifactOrNativeMutation(string fault)
    {
        var (session, surface) = await Sample();
        await using var owned = session;
        var native = session.Documents.Capture().Value.Value.Document;
        surface.Execution.CaptureResources = _ => fault == "throw" ? throw new IOException("resource failure") :
            ValueTask.FromResult(new FrozenPresentationResources(ImmutableDictionary<string, string>.Empty,
                fault == "missing" ? ImmutableDictionary<string, string>.Empty : ImmutableDictionary<string, string>.Empty.Add("sans-serif", "https://invalid/font.woff2"), "sans-serif"));
        var result = await session.Presentation.CaptureAsync(session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.False(result.Value.HasValue);
        Assert.Same(native, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
    }

    [Fact]
    public async Task Stage6PublicationMetadataRebindsCompletedFrameWithoutRenderingOrRouting()
    {
        var (session, surface) = await Sample();
        await using var owned = session;
        var before = session.CaptureState();
        var frame = before.SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value;
        var calls = surface.Execution.Calls.ToArray();
        var guard = before.Guards.Document.Value.Value;
        var edit = await session.Commands.ExecuteAsync(new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision, "metadata", "Title", null), guard);
        Assert.Equal(OperationStatus.Succeeded, edit.Status);
        await Ready(session);
        var after = session.CaptureState();
        Assert.True(after.Guards.Geometry.IsAvailable);
        var rebound = after.SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value;
        Assert.Equal(frame.Number, rebound.Number);
        Assert.Equal(frame.ContentGeneration, rebound.ContentGeneration);
        Assert.Equal(guard.Revision.Increment(), rebound.Document.Revision);
        Assert.Equal(calls, surface.Execution.Calls);
        Assert.Equal(before.History.EntryCount + 1, after.History.EntryCount);
    }

    [Fact]
    public async Task Stage6NativeRevisionRetiresFrozenContentAndPreservesApplicationHighWater()
    {
        var (session, surface) = await Sample();
        await using var owned = session;
        var captured = await Capture(session);
        await session.Presentation.ReplaceDecorationsAsync(TextBatch(captured, 7), session.CaptureState().Guards.Decoration.Value.Value);
        var old = session.CaptureState().Guards.Decoration.Value.Value;
        var guard = session.CaptureState().Guards.Document.Value.Value;
        Assert.Equal(OperationStatus.Succeeded, (await session.Commands.ExecuteAsync(
            new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision, "changed", "Changed", null), guard)).Status);
        await Ready(session);
        Assert.DoesNotContain(surface.Execution.LastFrame!.Items, item => item.Content == "passive annotation");
        Assert.Equal(7, session.CaptureState().Guards.Decoration.Value.Value.ApplicationRevision);
        Assert.True(session.CaptureState().Guards.Decoration.Value.Value.Generation > old.Generation);
        Assert.Equal(OperationStatus.Stale, (await session.Presentation.ClearDecorationsAsync(old)).Status);
    }

    [Fact]
    public async Task Stage6DisposalCancelsCaptureResourcesAndPreventsLateSuccess()
    {
        var (session, surface) = await Sample();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        surface.Execution.CaptureResources = async cancellation =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            return FrozenPresentationResources.Empty;
        };
        var capture = session.Presentation.CaptureAsync(session.CaptureState().Guards.View.Value.Value).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(OperationStatus.Cancelled, (await capture).Status);
        Assert.True(surface.Execution.IsDisposed);
        Assert.True(surface.Disposed);
        Assert.Equal(DiagramLifecycle.Disposed, session.CaptureState().Lifecycle);
    }

    [Fact]
    public async Task Stage6FrozenPublicationHasExactShellRuntimeAndHistoricalProvenance()
    {
        var (session, _) = await Sample("sample:representative");
        await using var owned = session;
        var guard = session.CaptureState().Guards.Document.Value.Value;
        var publication = new Inceptus.DiagramEngine.Contracts.Documents.DocumentPublicationSnapshot("stage6", "Stage 6 process", "A frozen publication");
        Assert.Equal(OperationStatus.Succeeded, (await session.Commands.ExecuteAsync(
            new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision, publication), guard)).Status);
        await Ready(session);
        var capture = await Capture(session);
        var native = NativeDocumentSerializer.Export(capture.Document);
        var shell = DemoPublishedShell.Create();
        var service = new BpmnPublishingService();
        var generated = await service.GenerateAsync(capture, new(), shell);
        Assert.True(generated.Status == OperationStatus.Succeeded, string.Join(";", generated.Diagnostics));
        var artifact = generated.Value.Value;
        using var archive = new ZipArchive(new MemoryStream(artifact.Archive.ToArray()));
        Assert.Equal(["inceptus.publish.js", "index.html", "process.data.js", "process.json", "styles.css"],
            archive.Entries.Select(e => e.FullName).Order(StringComparer.Ordinal));
        byte[] Read(string name) { using var stream = archive.GetEntry(name)!.Open(); using var memory = new MemoryStream(); stream.CopyTo(memory); return memory.ToArray(); }
        Assert.Equal(shell.IndexHtml.ToArray(), Read("index.html"));
        Assert.Equal(shell.StylesCss.ToArray(), Read("styles.css"));
        Assert.Equal(artifact.ProcessJson.ToArray(), Read("process.json"));
        Assert.Equal("sha256:" + Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(Read("inceptus.publish.js"))), artifact.Provenance.EngineRuntime);
        Assert.Equal(capture.CaptureId, artifact.Provenance.CaptureId);
        Assert.Equal(shell.Identity, artifact.Provenance.ShellIdentity);
        Assert.Equal(capture.View.Document, artifact.Provenance.Source);
        Assert.Same(capture.Document, session.Documents.Capture().Value.Value.Document);
        Assert.True(native.AsSpan().SequenceEqual(NativeDocumentSerializer.Export(session.Documents.Capture().Value.Value.Document).AsSpan()));
        await session.DisposeAsync();
        var repeated = await service.GenerateAsync(capture, new(), shell);
        Assert.Equal(OperationStatus.Succeeded, repeated.Status);
        Assert.True(artifact.Archive.AsSpan().SequenceEqual(repeated.Value.Value.Archive.AsSpan()));
    }
}
