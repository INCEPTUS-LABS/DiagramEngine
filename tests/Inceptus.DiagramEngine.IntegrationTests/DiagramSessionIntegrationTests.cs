using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class DiagramSessionIntegrationTests
{
    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task PublicConsumerPreservesCompleteNativeBpmnDocumentAndFixedAccess(NativeAccessMode access)
    {
        // Reuse the canonical complete native fixture (nested scopes, profiles, anchors,
        // Boundary Events and Organizational geometry). The consumer below uses public facets only.
        var source = await PhaseN102NativeDocumentImportExportIntegrationTests.CreateCompleteDocumentAsync();
        var expected = source.CaptureSnapshot();
        var contributions = BpmnPlugin.CreateContributions(new BpmnPluginOptions());
        var native = new NativeDocumentService(contributions.AnchorPolicies);
        using var input = new MemoryStream(NativeDocumentSerializer.Export(source).ToArray());
        var candidate = await native.ReadAsync(input, new NativeReadOptions());
        Assert.Equal(OperationStatus.Succeeded, candidate.Status);
        await using var session = (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(access, contributions, new SessionLimits()))).Value.Value;
        await using var observation = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        await observation.MoveNextAsync();
        var installed = await session.Documents.ReplaceAsync(candidate.Value.Value, new ReplacementRequest(
            new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value),
            new InitialPresentationRequest(), NativeLoadBaseline.AcceptedNativeSource));
        Assert.Equal(OperationStatus.Succeeded, installed.Status);
        Assert.Equal(expected, installed.Value.Value.Document);
        Assert.Equal(NativeSaveStatus.Clean, session.CaptureState().NativeSave.Status);
        Assert.True(await observation.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.AttachmentChanged, observation.Current.Kind);
        var guard = installed.Value.Value.Guard;
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.ValidateAsync(guard)).Status);
        Assert.True(await observation.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.ValidationChanged, observation.Current.Kind);
        Assert.Equal(expected, session.Documents.Capture().Value.Value.Document);
        var edit = await session.Commands.ExecuteAsync(new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision,
            "public-consumer", "Public consumer", null), guard);
        Assert.Equal(access == NativeAccessMode.Editable ? OperationStatus.Succeeded : OperationStatus.Rejected, edit.Status);
        if (access == NativeAccessMode.Editable)
        {
            Assert.True(edit.Commit.HasValue);
            Assert.True(await observation.MoveNextAsync());
            Assert.Equal(edit.Commit.Value, observation.Current.Commit.Value);
            Assert.Equal(OperationStatus.Succeeded, (await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
            Assert.Equal(expected.Publication, session.Documents.Capture().Value.Value.Document.Publication);
            Assert.Equal(OperationStatus.Succeeded, (await session.History.RedoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
        }
        var capture = await session.Documents.CaptureNativeSaveAsync(session.CaptureState().Guards.Document.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, capture.Status);
        using var roundTrip = new MemoryStream(capture.Value.Value.Bytes.ToArray());
        var reloaded = await native.ReadAsync(roundTrip, new NativeReadOptions());
        Assert.Equal(OperationStatus.Succeeded, reloaded.Status);
        Assert.Equal(session.Documents.Capture().Value.Value.Document, reloaded.Value.Value.Document);
        Assert.Equal(OperationStatus.Succeeded, session.Documents.AcknowledgeSaved(capture.Value.Value.Checkpoint).Status);
        Assert.Equal(NativeSaveStatus.Clean, session.CaptureState().NativeSave.Status);
    }
}
