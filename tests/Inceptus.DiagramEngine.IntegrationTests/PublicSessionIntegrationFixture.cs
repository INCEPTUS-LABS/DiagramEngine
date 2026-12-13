using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.IntegrationTests;

// Test setup for the same public session and surface port used by DiagramCanvas.
// Saved native geometry is validated against the original fixture's font metrics.
internal sealed class PublicSessionIntegrationFixture(IDiagramSession session) : IAsyncDisposable
{
    internal IDiagramSession Session => session;
    internal EditingSession Owner => DiagramSessionFactory.Resolve(session);
    internal DiagramState State => session.CaptureState();
    internal DocumentGuard Guard => State.Guards.Document.Value.Value;
    internal ViewGuard View => State.Guards.View.Value.Value;
    internal DocumentSnapshot Document => session.Documents.Capture().Value.Value.Document;
    internal NativeDocumentService Native { get; } = new(BpmnPlugin.CreateContributions(new()).AnchorPolicies);

    internal static async Task<PublicSessionIntegrationFixture> CreateAsync(DocumentSnapshot document,
        NativeAccessMode access = NativeAccessMode.Editable)
    {
        var created = await new DiagramSessionFactory().CreateAsync(new(access, BpmnPlugin.CreateContributions(new()), new()));
        Assert.Equal(OperationStatus.Succeeded, created.Status);
        var fixture = new PublicSessionIntegrationFixture(created.Value.Value);
        try
        {
            Assert.Equal(OperationStatus.Succeeded, (await fixture.Owner.AttachHostingSurfaceAsync(new Surface())).Status);
            using var input = new MemoryStream(NativeDocumentSerializer.Export(document).ToArray());
            var prepared = await fixture.Native.ReadAsync(input, new());
            Assert.Equal(OperationStatus.Succeeded, prepared.Status);
            var installed = await fixture.Session.Documents.ReplaceAsync(prepared.Value.Value, new(
                new DocumentInstallationExpectation.Empty(fixture.State.Guards.Session.Value.Value), new(), NativeLoadBaseline.AcceptedNativeSource));
            Assert.True(installed.Status == OperationStatus.Succeeded, installed.Status + ": " + string.Join("; ", installed.Diagnostics));
            await fixture.IdleAsync();
            Assert.Equal(document, fixture.Document);
            return fixture;
        }
        catch { await fixture.DisposeAsync(); throw; }
    }

    internal async Task ReplaceAsync(DocumentSnapshot document)
    {
        using var input = new MemoryStream(NativeDocumentSerializer.Export(document).ToArray());
        var prepared = await Native.ReadAsync(input, new());
        Assert.Equal(OperationStatus.Succeeded, prepared.Status);
        var installed = await session.Documents.ReplaceAsync(prepared.Value.Value, new(
            new DocumentInstallationExpectation.Active(Guard), new(), NativeLoadBaseline.AcceptedNativeSource));
        Assert.True(installed.Status == OperationStatus.Succeeded, string.Join("; ", installed.Diagnostics));
        await IdleAsync();
    }

    internal async Task IdleAsync() => Assert.Equal(OperationStatus.Succeeded, (await session.WaitForIdleAsync(
        new(Guard.AttachmentId, Timeout: TimeSpan.FromSeconds(10), Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame))).Status);
    internal TargetRef.Visual Target(VisualStateId id)
    {
        var visual = Document.VisualModel.VisualStates.Single(v => v.Id == id);
        return new(id, visual.SemanticElementId, Document.SemanticModel.TryGetElement(visual.SemanticElementId, out _)
            ? SemanticOwnerKind.Element : SemanticOwnerKind.Relationship);
    }
    public ValueTask DisposeAsync() => session.DisposeAsync();

    private sealed class Surface : IDiagramSurfacePort
    {
        public string CanvasId => "public-integration";
        public Canvas2DRenderer Renderer { get; } = new(new NativeRecordingRenderExecution(), new(
            fontResources: [new("org.dejavu.DejaVuSans", "2.37", "DejaVu Sans", "fonts/DejaVuSans-2.37.ttf")],
            defaultFontFamily: "DejaVu Sans"));
        public ValueTask<DiagramBrowserMeasurement> MeasureAsync(CancellationToken cancellationToken) => ValueTask.FromResult(new DiagramBrowserMeasurement(new(0, 0), new(1600, 1000), 1));
        public ValueTask PresentAsync(DiagramSurfacePresentation presentation, long leaseGeneration, long version, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask FocusAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask ReleaseCaptureAsync(long generation, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask SetCursorAsync(string cursor, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
