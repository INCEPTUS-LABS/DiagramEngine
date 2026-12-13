using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    private static async Task<IDiagramSession> Session(NativeAccessMode access = NativeAccessMode.Editable, SessionLimits? limits = null) =>
        (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(access,
            new DiagramContributions(documentTemplates: [new DocumentTemplateRegistration(new PreparedTemplate())]), limits ?? new SessionLimits()))).Value.Value;
    private static async Task<PreparedDocument> Prepared(string id = "test:session") =>
        (await new NativeDocumentService().PrepareAsync(Runtime.Documents.NativeDocumentSerializationTests.PrepareCodecSnapshot(DocumentFactory.CreateEmpty(new DocumentId(id)).Document!.CaptureSnapshot()), new NativePreparationOptions())).Value.Value;
    private static DocumentGuard Guard(IDiagramSession session) => session.CaptureState().Guards.Document.Value.Value;
    private static DocumentInstallationExpectation Expect(IDiagramSession session) => session.CaptureState().Lifecycle == DiagramLifecycle.Empty
        ? new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value)
        : new DocumentInstallationExpectation.Active(Guard(session));
    private static async Task<DocumentCapture> Load(IDiagramSession session) =>
        (await session.Documents.ReplaceAsync(await Prepared(), new ReplacementRequest(Expect(session), new InitialPresentationRequest()))).Value.Value;
    private static async Task<Operation<CommitReceipt>> Edit(IDiagramSession session, string title = "Changed") =>
        await session.Commands.ExecuteAsync(new UpdateDocumentPublicationCommand(Guard(session).DocumentId, Guard(session).Revision, "test", title, null), Guard(session));

    private sealed class PreparedTemplate : INativeDocumentTemplate
    {
        public DocumentTemplateDescriptor Descriptor { get; } = new("test:prepared", "Prepared template");
        public DocumentTemplateResult Create(ActionArguments arguments, Inceptus.DiagramEngine.Contracts.Creation.IDocumentCreationIdentityProvider identities) =>
            new DocumentTemplateResult.Created(Runtime.Documents.NativeDocumentSerializationTests.PrepareCodecSnapshot(
                DocumentFactory.CreateEmpty(new DocumentId(identities.CreateDocumentScopeId().Value)).Document!.CaptureSnapshot()));
    }

    [Fact]
    public async Task EmptyFactoryHasNoDocumentAndIndependentAuthority()
    {
        await using var a = await Session();
        await using var b = await Session();
        Assert.Equal(DiagramLifecycle.Empty, a.CaptureState().Lifecycle);
        Assert.True(a.CaptureState().Guards.Session.IsAvailable);
        Assert.False(a.CaptureState().Guards.Document.IsAvailable);
        Assert.NotEqual(a.CaptureState().SessionId, b.CaptureState().SessionId);
        Assert.Equal(OperationStatus.Stale, (await b.Documents.ReplaceAsync(await Prepared(),
            new ReplacementRequest(Expect(a), new InitialPresentationRequest()))).Status);
    }

    [Fact]
    public async Task EmptyGuardDoesNotReviveAfterClose()
    {
        await using var session = await Session();
        var original = Expect(session);
        await Load(session);
        Assert.Equal(OperationStatus.Succeeded, (await session.CloseDocumentAsync(Guard(session))).Status);
        Assert.Equal(OperationStatus.Stale, (await session.Documents.ReplaceAsync(await Prepared(),
            new ReplacementRequest(original, new InitialPresentationRequest()))).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InstallationRechecksRevisionAfterPreparation(bool create)
    {
        await using var session = await Session();
        await Load(session);
        var expected = Expect(session);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DiagramSessionFactory.Resolve(session).BeforeHostingInstallation = async token =>
        {
            reached.SetResult();
            await resume.Task.WaitAsync(token);
        };
        var task = create
            ? session.Documents.CreateAsync(new NewDocumentRequest("test:prepared", ActionArguments.Empty, new InitialPresentationRequest()), expected).AsTask()
            : session.Documents.ReplaceAsync(await Prepared("test:replacement"), new ReplacementRequest(expected, new InitialPresentationRequest())).AsTask();
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(OperationStatus.Succeeded, (await Edit(session)).Status);
        var newer = session.Documents.Capture().Value.Value;
        resume.SetResult();
        Assert.Equal(OperationStatus.Stale, (await task).Status);
        Assert.Same(newer.Document, session.Documents.Capture().Value.Value.Document);
        Assert.True(session.CaptureState().History.CanUndo);
    }

    [Fact]
    public async Task ReplacementRejectsHostAwaitStalenessAndSameIdAttachmentReuse()
    {
        await using var session = await Session();
        await Load(session);
        var old = Guard(session);
        await Edit(session);
        Assert.Equal(OperationStatus.Stale, (await session.Documents.ReplaceAsync(await Prepared(),
            new ReplacementRequest(new DocumentInstallationExpectation.Active(old), new InitialPresentationRequest()))).Status);
        var before = Guard(session);
        await Load(session);
        Assert.NotEqual(before.AttachmentId, Guard(session).AttachmentId);
        Assert.Equal(OperationStatus.Stale, (await session.Commands.ExecuteAsync(
            new UpdateDocumentPublicationCommand(before.DocumentId, before.Revision, "test", "Late", null), before)).Status);
    }

    [Fact]
    public async Task CompetingPreparationRejectsSecondCandidateAndCancellationPreservesCurrent()
    {
        await using var session = await Session();
        await Load(session);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DiagramSessionFactory.Resolve(session).BeforeHostingInstallation = async token => { reached.SetResult(); await resume.Task.WaitAsync(token); };
        using var cancellation = new CancellationTokenSource();
        var first = session.Documents.ReplaceAsync(await Prepared(), new ReplacementRequest(Expect(session), new InitialPresentationRequest()), cancellation.Token).AsTask();
        await reached.Task;
        Assert.Equal(OperationStatus.Rejected, (await session.Documents.ReplaceAsync(await Prepared(),
            new ReplacementRequest(Expect(session), new InitialPresentationRequest()))).Status);
        cancellation.Cancel();
        Assert.Equal(OperationStatus.Cancelled, (await first).Status);
        Assert.Equal(DiagramLifecycle.Active, session.CaptureState().Lifecycle);
    }

    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task FixedAccessCoversDirectCommandsHistoryAndNativeCapture(NativeAccessMode access)
    {
        await using var session = await Session(access);
        await Load(session);
        var before = session.Documents.Capture().Value.Value.Document;
        var result = await Edit(session);
        Assert.Equal(access == NativeAccessMode.Editable ? OperationStatus.Succeeded : OperationStatus.Rejected, result.Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.CaptureNativeSaveAsync(Guard(session))).Status);
        var undo = await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value);
        Assert.Equal(access == NativeAccessMode.Editable ? OperationStatus.Succeeded : OperationStatus.Rejected, undo.Status);
        Assert.Equal(before.Publication, session.Documents.Capture().Value.Value.Document.Publication);
    }

    [Fact]
    public async Task CommandAdvisoryAndUndoRedoArePureOrExactAsDeclared()
    {
        await using var session = await Session();
        await Load(session);
        var guard = Guard(session);
        var command = new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision, "test", "Title", null);
        var state = session.CaptureState();
        Assert.True((await session.Commands.CanExecuteAsync(command, guard)).Value.Value.Allowed);
        Assert.Same(state, session.CaptureState());
        var result = await session.Commands.ExecuteAsync(command, guard);
        Assert.True(result.Commit.HasValue);
        Assert.Equal(guard.Revision.Increment(), result.Commit.Value.AfterRevision);
        Assert.Equal(OperationStatus.Stale, (await session.Commands.ExecuteAsync(command, guard)).Status);
        var history = session.CaptureState().Guards.History.Value.Value;
        Assert.Equal(OperationStatus.Succeeded, (await session.History.UndoAsync(history)).Status);
        Assert.Null(session.Documents.Capture().Value.Value.Document.Publication);
        Assert.Equal(OperationStatus.Stale, (await session.History.RedoAsync(history)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.History.RedoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
        Assert.Equal("Title", session.Documents.Capture().Value.Value.Document.Publication!.Title);
    }

    [Fact]
    public async Task SaveWatermarkCannotCleanNewEditsOrRegressWithOutOfOrderAcknowledgement()
    {
        await using var session = await Session();
        await Load(session);
        var first = (await session.Documents.CaptureNativeSaveAsync(Guard(session))).Value.Value;
        await Edit(session);
        var second = (await session.Documents.CaptureNativeSaveAsync(Guard(session))).Value.Value;
        Assert.Equal(NativeSaveStatus.Dirty, session.Documents.AcknowledgeSaved(first.Checkpoint).Value.Value.Status);
        Assert.Equal(NativeSaveStatus.Clean, session.Documents.AcknowledgeSaved(second.Checkpoint).Value.Value.Status);
        Assert.Equal(OperationStatus.NoChange, session.Documents.AcknowledgeSaved(first.Checkpoint).Status);
        await Edit(session, "Newer");
        Assert.Equal(NativeSaveStatus.Dirty, session.CaptureState().NativeSave.Status);
        await Load(session);
        Assert.Equal(OperationStatus.Stale, session.Documents.AcknowledgeSaved(second.Checkpoint).Status);
    }

    [Fact]
    public async Task CheckpointCapacityAndReleaseAreBounded()
    {
        await using var session = await Session(limits: new SessionLimits { SaveCheckpoints = 1 });
        await Load(session);
        var first = (await session.Documents.CaptureNativeSaveAsync(Guard(session))).Value.Value;
        Assert.Equal(OperationStatus.Rejected, (await session.Documents.CaptureNativeSaveAsync(Guard(session))).Status);
        Assert.Equal(OperationStatus.Succeeded, session.Documents.ReleaseSaveCheckpoint(first.Checkpoint).Status);
        Assert.Equal(OperationStatus.NoChange, session.Documents.ReleaseSaveCheckpoint(first.Checkpoint).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.CaptureNativeSaveAsync(Guard(session))).Status);
    }

    [Fact]
    public async Task StrictNativeLoadCanBeCleanButSnapshotImportCannotClaimSavedSource()
    {
        await using var session = await Session();
        var candidate = await Prepared();
        Assert.Equal(OperationStatus.Rejected, (await session.Documents.ReplaceAsync(candidate,
            new ReplacementRequest(Expect(session), new InitialPresentationRequest(), NativeLoadBaseline.AcceptedNativeSource))).Status);
        var service = new NativeDocumentService();
        using var stream = new MemoryStream();
        Assert.Equal(OperationStatus.Succeeded, (await service.WriteAsync(candidate.Document, stream)).Status);
        Assert.True(stream.CanWrite);
        stream.Position = 0;
        var native = (await service.ReadAsync(stream, new NativeReadOptions())).Value.Value;
        Assert.True(stream.CanRead);
        Assert.Equal(OperationStatus.Succeeded, (await session.Documents.ReplaceAsync(native,
            new ReplacementRequest(Expect(session), new InitialPresentationRequest(), NativeLoadBaseline.AcceptedNativeSource))).Status);
        Assert.Equal(NativeSaveStatus.Clean, session.CaptureState().NativeSave.Status);
    }

    [Fact]
    public async Task ObservationInitialReplayReliableOrderingAndConsumerReentry()
    {
        await using var session = await Session();
        await using var events = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.Initial, events.Current.Kind);
        var initial = events.Current.Sequence;
        await Load(session);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.AttachmentChanged, events.Current.Kind);
        Assert.True(events.Current.Sequence > initial);
        await Edit(session);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.DocumentCommitted, events.Current.Kind);
        Assert.Equal(Guard(session).Revision, events.Current.Commit.Value.AfterRevision);
    }

    [Fact]
    public async Task SlowObserverGetsTerminalGapWithoutBlockingOtherObservers()
    {
        await using var session = await Session();
        await using var slow = session.WatchAsync(new ObservationOptions(16)).GetAsyncEnumerator();
        await using var fast = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        await slow.MoveNextAsync();
        await fast.MoveNextAsync();
        await Load(session);
        await fast.MoveNextAsync();
        for (var i = 0; i < 20; i++) { await Edit(session, "Title " + i); Assert.True(await fast.MoveNextAsync()); }
        Assert.True(await slow.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.ObservationOverflow, slow.Current.Kind);
        Assert.NotNull(slow.Current.MissingFrom);
        Assert.False(await slow.MoveNextAsync());
    }

    [Fact]
    public async Task ObservationAdmissionAndDisposalReleaseResources()
    {
        var session = await Session(limits: new SessionLimits { Subscriptions = 1 });
        await using var first = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        await first.MoveNextAsync();
        await using var rejected = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        await rejected.MoveNextAsync();
        Assert.Equal(DiagramNotificationKind.ObservationRejected, rejected.Current.Kind);
        Assert.False(await rejected.MoveNextAsync());
        await Load(session);
        await session.Documents.CaptureNativeSaveAsync(Guard(session));
        await session.DisposeAsync();
        await session.DisposeAsync();
        Assert.Equal(DiagramLifecycle.Disposed, session.CaptureState().Lifecycle);
        Assert.Equal(0, session.CaptureState().NativeSave.OutstandingCheckpoints);
        Assert.True(await first.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.SessionDisposed, first.Current.Kind);
        Assert.False(await first.MoveNextAsync());
        Assert.Equal(OperationStatus.Disposed, session.Documents.Capture().Status);
    }

    [Fact]
    public async Task IdleIsBoundedAndDetachedRuntimeNeverClaimsRenderedReadiness()
    {
        await using var session = await Session();
        await Load(session);
        Assert.Equal(DiagramRuntimeStatus.NotStarted, session.CaptureState().Runtime);
        Assert.Equal(DiagramSurfaceStatus.Detached, session.CaptureState().Surface);
        Assert.Equal(OperationStatus.Unavailable, (await session.RetryRuntimeAsync(Guard(session))).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.WaitForIdleAsync(new IdleRequest(Guard(session).AttachmentId))).Status);
        Assert.Equal(OperationStatus.TimedOut, (await session.WaitForIdleAsync(new IdleRequest(Guard(session).AttachmentId,
            long.MaxValue, TimeSpan.FromMilliseconds(20)))).Status);
    }
    [Fact]
    public async Task DisposalCancelsAndAwaitsOwnedPreparation()
    {
        var session = await Session();
        await Load(session);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        DiagramSessionFactory.Resolve(session).BeforeHostingInstallation = async token =>
        {
            reached.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        };
        var replace = session.Documents.ReplaceAsync(await Prepared(),
            new ReplacementRequest(Expect(session), new InitialPresentationRequest())).AsTask();
        await reached.Task;
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(OperationStatus.Cancelled, (await replace).Status);
        Assert.Equal(DiagramLifecycle.Disposed, session.CaptureState().Lifecycle);
    }

    [Fact]
    public async Task CancelledSubmissionAndInvalidCommandLeaveNativeStateAndHistoryUntouched()
    {
        await using var session = await Session();
        await Load(session);
        var before = session.Documents.Capture().Value.Value.Document;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var guard = Guard(session);
        var cancelled = await session.Commands.ExecuteAsync(new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision,
            "test", "Cancelled", null), guard, cancellation.Token);
        Assert.Equal(OperationStatus.Cancelled, cancelled.Status);
        Assert.Equal(OperationStatus.Rejected, (await session.Commands.ExecuteAsync(
            new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision, "INVALID CODE", "", null), guard)).Status);
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.False(session.CaptureState().History.CanUndo);
    }

    [Fact]
    public async Task UnpreparedSourceIsRejectedAndTemplateWithoutGeometryReportsUnavailable()
    {
        var service = new NativeDocumentService();
        var raw = DocumentFactory.CreateEmpty(new DocumentId("raw")).Document!.CaptureSnapshot();
        var rejected = await service.PrepareAsync(raw, new NativePreparationOptions());
        Assert.Equal(OperationStatus.Rejected, rejected.Status);
        Assert.Contains(rejected.Diagnostics, d => d.Code == "DOC_ROUTING_STATE_MISSING");
        await using var session = (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(NativeAccessMode.Editable,
            BpmnPlugin.CreateContributions(new BpmnPluginOptions()), new SessionLimits()))).Value.Value;
        var create = await session.Documents.CreateAsync(new NewDocumentRequest("bpmn:empty", ActionArguments.Empty, new InitialPresentationRequest()), Expect(session));
        Assert.Equal(OperationStatus.Unavailable, create.Status);
        Assert.Equal(DiagramLifecycle.Empty, session.CaptureState().Lifecycle);
    }

    [Fact]
    public async Task NativeReadLimitAndMalformedInputHaveNoSessionEffects()
    {
        var service = new NativeDocumentService(maximumBytes: 1024 * 1024);
        using var oversized = new MemoryStream(new byte[1024 * 1024 + 1]);
        var result = await service.ReadAsync(oversized, new NativeReadOptions(1024 * 1024));
        Assert.Equal(OperationStatus.Rejected, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == "DIAGRAM_LIMIT_EXCEEDED");
        Assert.True(oversized.CanRead);
        using var malformed = new MemoryStream("invalid"u8.ToArray());
        Assert.Equal(OperationStatus.Rejected, (await service.ReadAsync(malformed, new NativeReadOptions())).Status);
    }

    [Fact]
    public async Task SuccessfulCreateUsesIssuedIdsAndExactExpectation()
    {
        await using var session = await Session();
        var expectation = Expect(session);
        var created = await session.Documents.CreateAsync(new NewDocumentRequest("test:prepared", ActionArguments.Empty,
            new InitialPresentationRequest()), expectation);
        Assert.Equal(OperationStatus.Succeeded, created.Status);
        Assert.Equal(OperationEffect.AttachmentChanged, created.Effect);
        Assert.False(created.Commit.HasValue);
        Assert.Equal(NativeSaveStatus.Dirty, session.CaptureState().NativeSave.Status);
        Assert.Equal(OperationStatus.Stale, (await session.Documents.CreateAsync(new NewDocumentRequest("test:prepared",
            ActionArguments.Empty, new InitialPresentationRequest()), expectation)).Status);
    }

}
