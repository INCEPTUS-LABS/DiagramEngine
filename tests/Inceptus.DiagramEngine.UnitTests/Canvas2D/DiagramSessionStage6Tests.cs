using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Contracts.Publishing;
using System.Collections.Immutable;
using System.Text;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionStage6Tests
{
    private static async Task<(IDiagramSession Session, DiagramSessionStage4Tests.Surface Surface)> Create(NativeAccessMode mode = NativeAccessMode.Editable)
    {
        var session = (await new DiagramSessionFactory().CreateAsync(new(mode, BpmnPlugin.CreateContributions(new()), new()))).Value.Value;
        var surface = new DiagramSessionStage4Tests.Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(surface);
        await Install(session);
        return (session, surface);
    }
    private static async Task Install(IDiagramSession session)
    {
        var state = session.CaptureState();
        var expected = state.Guards.Session.IsAvailable ? (DocumentInstallationExpectation)new DocumentInstallationExpectation.Empty(state.Guards.Session.Value.Value)
            : new DocumentInstallationExpectation.Active(state.Guards.Document.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.CreateAsync(new("bpmn:empty", ActionArguments.Empty, new()), expected)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.WaitForIdleAsync(new(session.CaptureState().Guards.Document.Value.Value.AttachmentId,
            Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame))).Status);
    }
    private static DecorationBatch Empty(long revision) => new(revision, new("test:stage6"), Canvas2DDecorationContent.Empty, Canvas2DDecorationResourceSet.Empty);

    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task Stage6DecorationGuardsClearHighWaterAndReplacementAreExactAndPassive(NativeAccessMode mode)
    {
        var (session, _) = await Create(mode);
        await using var owned = session;
        var native = session.Documents.Capture().Value.Value.Document;
        var initial = session.CaptureState().Guards.Decoration.Value.Value;
        var accepted = await session.Presentation.ReplaceDecorationsAsync(Empty(7), initial);
        Assert.Equal(OperationStatus.Succeeded, accepted.Status);
        Assert.True(accepted.Value.Value.Presented);
        Assert.Equal(OperationStatus.Stale, (await session.Presentation.ReplaceDecorationsAsync(Empty(8), initial)).Status);
        var guard = session.CaptureState().Guards.Decoration.Value.Value;
        Assert.Equal(OperationStatus.Rejected, (await session.Presentation.ReplaceDecorationsAsync(Empty(7), guard)).Status);
        await session.Viewport.ApplyAsync(new ViewportIntent.Pan(new(3, 4)), session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.ClearDecorationsAsync(guard)).Status);
        var clear = session.CaptureState().Guards.Decoration.Value.Value;
        Assert.Equal(7, clear.ApplicationRevision);
        Assert.True(clear.Generation > guard.Generation);
        Assert.Equal(OperationStatus.Rejected, (await session.Presentation.ReplaceDecorationsAsync(Empty(7), clear)).Status);
        Assert.Equal(native, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        await Install(session);
        Assert.Equal(OperationStatus.Stale, (await session.Presentation.ReplaceDecorationsAsync(Empty(8), clear)).Status);
        Assert.Equal(0, session.CaptureState().Guards.Decoration.Value.Value.ApplicationRevision);
        Assert.Equal(OperationStatus.Succeeded, (await session.Presentation.ReplaceDecorationsAsync(Empty(1), session.CaptureState().Guards.Decoration.Value.Value)).Status);
    }

    [Fact]
    public async Task Stage6CaptureOutlivesSessionAndRetainsFrozenNativeRevisionWithoutHistory()
    {
        var (session, surface) = await Create();
        var native = session.Documents.Capture().Value.Value.Document;
        var view = session.CaptureState().Guards.View.Value.Value;
        var decoration = session.CaptureState().Guards.Decoration.Value.Value;
        var captured = await session.Presentation.CaptureAsync(view);
        Assert.True(captured.Status == OperationStatus.Succeeded, string.Join(";", captured.Diagnostics));
        var value = captured.Value.Value;
        Assert.Equal(native, value.Document);
        Assert.Equal(view.Context, value.PresentationContext);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        await session.DisposeAsync();
        Assert.True(surface.Disposed);
        Assert.Equal(native, value.Document);
        Assert.Equal(native.Revision, value.Data.Graph.SourceRevision);
        Assert.Equal(OperationStatus.Disposed, (await session.Presentation.CaptureAsync(view)).Status);
        Assert.Equal(OperationStatus.Disposed, (await session.Presentation.ClearDecorationsAsync(decoration)).Status);
        var export = await new DiagramGraphicalExporter().ExportAsync(value, new(GraphicalFormat.Svg));
        Assert.Equal(OperationStatus.Succeeded, export.Status);
        Assert.Equal(value.CaptureId, export.Value.Value.CaptureId);
        Assert.Contains("<svg", Encoding.UTF8.GetString(export.Value.Value.Bytes.AsSpan()), StringComparison.Ordinal);
        Assert.Equal(OperationStatus.Unavailable, (await new DiagramGraphicalExporter().ExportAsync(value, new(GraphicalFormat.Png))).Status);
    }

    [Fact]
    public async Task Stage6CaptureAndAnnotationCancellationPreserveAcceptedState()
    {
        var (session, _) = await Create();
        await using var owned = session;
        await session.Presentation.ReplaceDecorationsAsync(Empty(3), session.CaptureState().Guards.Decoration.Value.Value);
        var before = session.CaptureState();
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Equal(OperationStatus.Cancelled, (await session.Presentation.ReplaceDecorationsAsync(Empty(4), before.Guards.Decoration.Value.Value, cancellation.Token)).Status);
        Assert.Equal(OperationStatus.Cancelled, (await session.Presentation.CaptureAsync(before.Guards.View.Value.Value, cancellation.Token)).Status);
        Assert.Equal(3, session.CaptureState().Guards.Decoration.Value.Value.ApplicationRevision);
        var (foreign, _) = await Create();
        await using var foreignOwned = foreign;
        Assert.Equal(OperationStatus.Stale, (await session.Presentation.ClearDecorationsAsync(foreign.CaptureState().Guards.Decoration.Value.Value)).Status);
    }

    [Fact]
    public async Task Stage6PublicationRejectsShellEncodingAndLimitsBeforeBuildingNativeTopology()
    {
        var (session, _) = await Create();
        await using var owned = session;
        var capture = (await session.Presentation.CaptureAsync(session.CaptureState().Guards.View.Value.Value)).Value.Value;
        var service = new BpmnPublishingService();
        var valid = new PublishedShellAssets([.. Encoding.UTF8.GetBytes("<!doctype html><canvas></canvas>")], [.. Encoding.UTF8.GetBytes("canvas{display:block}")], "test", "1");
        foreach (var shell in new[] { valid with { IndexHtml = [0xff] }, valid with { IndexHtml = [] },
            valid with { StylesCss = [0xc0, 0x80] }, valid with { Identity = "" }, valid with { Version = new string('x', 257) },
            valid with { IndexHtml = Enumerable.Repeat((byte)'x', 1024 * 1024 + 1).ToImmutableArray() } })
        {
            var rejected = await service.GenerateAsync(capture, new(), shell);
            Assert.Equal(OperationStatus.Rejected, rejected.Status);
            Assert.Equal("PUBLISH_SHELL_INVALID", Assert.Single(rejected.Diagnostics).Code);
        }
        var invalid = await service.GenerateAsync(capture, new() { MaximumArtifactBytes = 1 }, valid);
        Assert.Equal("PUBLISH_OPTIONS_INVALID", Assert.Single(invalid.Diagnostics).Code);
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        Assert.Equal(OperationStatus.Cancelled, (await service.GenerateAsync(capture, new(), valid, cancellation.Token)).Status);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        Assert.Equal(capture.Document, session.Documents.Capture().Value.Value.Document);
    }
}
