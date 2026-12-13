using System.Diagnostics;
using System.Reflection;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;
using Xunit.Abstractions;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    private readonly ITestOutputHelper _output;
    public DiagramSessionTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task ValidationPublishesImmutableResultsWithoutNativeMutationAndCommitInvalidatesThem()
    {
        await using var session = await Session();
        await Load(session);
        await using var events = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        await events.MoveNextAsync();
        var before = session.Documents.Capture().Value.Value.Document;
        var result = await session.Documents.ValidateAsync(Guard(session));
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        Assert.Same(before, session.Documents.Capture().Value.Value.Document);
        Assert.False(session.CaptureState().History.CanUndo);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.ValidationChanged, events.Current.Kind);
        Assert.Same(result.Value.Value, events.Current.State.Validation.Value.Value);
        var captured = events.Current.State;
        await Edit(session);
        Assert.False(session.CaptureState().Validation.IsAvailable);
        Assert.True(captured.Validation.IsAvailable);
    }

    [Fact]
    public async Task PublicFacetsDoNotExposeMutableEditingSession()
    {
        await using var session = await Session();
        Assert.False(session is EditingSession);
        Assert.False(session.Documents is EditingSession);
        Assert.False(session.Commands is EditingSession);
        Assert.False(session.History is EditingSession);
        Assert.Empty(typeof(DocumentGuard).GetConstructors());
        Assert.Empty(typeof(SessionGuard).GetConstructors());
        Assert.Empty(typeof(SaveCheckpoint).GetConstructors());
        var state = session.CaptureState();
        await Load(session);
        Assert.Equal(DiagramLifecycle.Empty, state.Lifecycle);
        Assert.True(state.Guards.Session.IsAvailable);
    }

    [Fact]
    public async Task ObserverCancellationReturnsCapacityAndDisposedEnumerationIsTerminal()
    {
        var session = await Session(limits: new SessionLimits { Subscriptions = 1 });
        using var cancel = new CancellationTokenSource();
        await using var first = session.WatchAsync(new ObservationOptions(), cancel.Token).GetAsyncEnumerator();
        await first.MoveNextAsync();
        var pending = first.MoveNextAsync().AsTask();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        await using var next = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        Assert.True(await next.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.Initial, next.Current.Kind);
        await session.DisposeAsync();
        AssertHostingResourcesReleased(session);
        await using var terminal = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
        Assert.True(await terminal.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.SessionDisposed, terminal.Current.Kind);
        Assert.False(await terminal.MoveNextAsync());
    }

    [Fact]
    public async Task ByteBudgetOverflowIsExplicitAndIndependentOfQueueCount()
    {
        await using var session = await Session();
        // Native IDs retain their existing domain rules; their UTF-8 bytes count in observation.
        var candidate = await Prepared("test:" + new string('x', 40000));
        await session.Documents.ReplaceAsync(candidate, new ReplacementRequest(Expect(session), new InitialPresentationRequest()));
        await using var events = session.WatchAsync(new ObservationOptions(4096, 262144)).GetAsyncEnumerator();
        await events.MoveNextAsync();
        for (var i = 0; i < 10; i++) Assert.Equal(OperationStatus.Succeeded, (await Edit(session, "Byte " + i)).Status);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.ObservationOverflow, events.Current.Kind);
        Assert.False(await events.MoveNextAsync());
    }

    [Fact]
    public async Task IdleCancellationAndUnavailableFrameBarrierCannotReportSuccess()
    {
        await using var session = await Session();
        await Load(session);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        Assert.Equal(OperationStatus.Cancelled, (await session.WaitForIdleAsync(new IdleRequest(Guard(session).AttachmentId), cancellation.Token)).Status);
        Assert.Equal(OperationStatus.Unavailable, (await session.WaitForIdleAsync(new IdleRequest(Guard(session).AttachmentId,
            Stages: IdleStages.Frame))).Status);
    }

    [Fact]
    public async Task NativeStreamFailureAndUnsupportedRecoveryAreTyped()
    {
        var service = new NativeDocumentService();
        var prepared = await Prepared();
        using var closed = new MemoryStream();
        closed.Dispose();
        Assert.Equal(OperationStatus.Failed, (await service.ReadAsync(closed, new NativeReadOptions())).Status);
        Assert.Equal(OperationStatus.Failed, (await service.WriteAsync(prepared.Document, closed)).Status);
        var recovery = await service.PrepareAsync(prepared.Document, new NativePreparationOptions(NativePreparationMode.RecoverRouting));
        Assert.Equal(OperationStatus.Rejected, recovery.Status);
        Assert.Contains(recovery.Diagnostics, d => d.Code == "DIAGRAM_RECOVERY_UNSUPPORTED");
    }

    [Fact]
    public async Task RepeatedLifecycleAndRepresentativeNativeWorkloadMeasurements()
    {
        // Measurements are evidence for the owner-reviewed Stage 2 machine budgets,
        // not portable timing assertions or a new mandatory benchmark runner.
        var warm = new List<double>();
        await using (var small = await Session())
        {
            await Load(small);
            for (var i = 0; i < 110; i++)
            {
                var start = Stopwatch.GetTimestamp();
                Assert.Equal(OperationStatus.Succeeded, (await Edit(small, "Warm " + i)).Status);
                Assert.Equal(OperationStatus.Succeeded, small.Documents.Capture().Status);
                Assert.Equal(OperationStatus.Succeeded, (await small.WaitForIdleAsync(new IdleRequest(Guard(small).AttachmentId))).Status);
                if (i >= 10) warm.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            }
        }
        var raw = DocumentFactory.CreateEmpty(new DocumentId("test:1000")).Document!.CaptureSnapshot();
        var elements = Enumerable.Range(0, 1000).Select(i => new SemanticElementSnapshot(new SemanticElementId("task:" + i), new SemanticTypeId("bpmn:task"))).ToArray();
        var visuals = elements.Select((e, i) => new VisualStateSnapshot(new VisualStateId("visual:" + i), e.Id,
            new PointD(i % 40 * 150, i / 40 * 100), new SizeD(100, 60), VisualPlacementMode.Manual)).ToArray();
        var snapshot = Runtime.Documents.NativeDocumentSerializationTests.PrepareCodecSnapshot(new DocumentSnapshot(
            new SemanticModelSnapshot(raw.DocumentId, raw.Revision, elements), new VisualModelSnapshot(raw.DocumentId, raw.Revision, visuals), raw.Metadata));
        var large = new List<double>();
        var bytes = 0;
        for (var i = 0; i < 35; i++)
        {
            var session = await Session();
            await using var events = session.WatchAsync(new ObservationOptions()).GetAsyncEnumerator();
            await events.MoveNextAsync();
            var start = Stopwatch.GetTimestamp();
            var candidate = await new NativeDocumentService().PrepareAsync(snapshot, new NativePreparationOptions());
            Assert.Equal(OperationStatus.Succeeded, candidate.Status);
            Assert.Equal(OperationStatus.Succeeded, (await session.Documents.ReplaceAsync(candidate.Value.Value,
                new ReplacementRequest(Expect(session), new InitialPresentationRequest()))).Status);
            var capture = await session.Documents.CaptureNativeSaveAsync(Guard(session));
            Assert.Equal(OperationStatus.Succeeded, capture.Status);
            bytes = capture.Value.Value.Bytes.Length;
            if (i >= 5) large.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            await session.DisposeAsync();
            AssertHostingResourcesReleased(session);
        }
        static double P95(List<double> values) => values.Order().ElementAt((int)Math.Ceiling(values.Count * .95) - 1);
        _output.WriteLine(FormattableString.Invariant($"Stage2: warm samples={warm.Count}, p95={P95(warm):F3} ms; 1000-element samples={large.Count}, p95={P95(large):F3} ms; native bytes={bytes}; disposal cycles=35, live subscriptions/checkpoints/queued payload=0."));
    }

    private static void AssertHostingResourcesReleased(IDiagramSession session)
    {
        Assert.Equal(0, session.CaptureState().NativeSave.OutstandingCheckpoints);
        // Inspect ownership at the managed boundary without adding a product diagnostics API.
        var owner = DiagramSessionFactory.Resolve(session);
        var flags = BindingFlags.Instance | BindingFlags.NonPublic;
        var observers = typeof(EditingSession).GetField("_hostingObservers", flags)!.GetValue(owner)!;
        Assert.Equal(0, observers.GetType().GetProperty("Count")!.GetValue(observers));
        Assert.Equal(0L, typeof(EditingSession).GetField("_observationBytes", flags)!.GetValue(owner));
    }
}
