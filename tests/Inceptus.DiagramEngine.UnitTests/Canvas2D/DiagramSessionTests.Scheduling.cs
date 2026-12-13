using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Fact]
    public async Task BoundedAdmissionPreservesFifoAndCancelledQueuedTurn()
    {
        var handler = new PausedHandler();
        await using var session = (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(NativeAccessMode.Editable,
            new DiagramContributions(handlers: [new CommandHandlerRegistration(PausedCommand.Kind, handler, handler)]),
            new SessionLimits { QueuedOperations = 3 }))).Value.Value;
        await Load(session);
        var guard = Guard(session);
        var first = session.Commands.ExecuteAsync(new PausedCommand(guard.DocumentId, guard.Revision, 1), guard).AsTask();
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        using var cancellation = new CancellationTokenSource();
        var cancelled = session.Commands.ExecuteAsync(new PausedCommand(guard.DocumentId, guard.Revision, 2), guard, cancellation.Token).AsTask();
        var third = session.Commands.ExecuteAsync(new PausedCommand(guard.DocumentId, guard.Revision, 3), guard).AsTask();
        var excess = await session.Commands.ExecuteAsync(new PausedCommand(guard.DocumentId, guard.Revision, 4), guard);
        Assert.Equal(OperationStatus.Rejected, excess.Status);
        Assert.Contains(excess.Diagnostics, d => d.Code == "DIAGRAM_LIMIT_EXCEEDED");
        cancellation.Cancel();
        handler.Resume.SetResult();
        Assert.Equal(OperationStatus.NoChange, (await first).Status);
        Assert.Equal(OperationStatus.Cancelled, (await cancelled).Status);
        Assert.Equal(OperationStatus.NoChange, (await third).Status);
        Assert.Equal([1, 3], handler.Executed);
        Assert.Equal(guard.Revision, Guard(session).Revision);
        Assert.False(session.CaptureState().History.CanUndo);
    }

    [Fact]
    public async Task DisposalCancelsActiveAndQueuedCommandsWithoutLateEffects()
    {
        var handler = new PausedHandler();
        var session = (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(NativeAccessMode.Editable,
            new DiagramContributions(handlers: [new CommandHandlerRegistration(PausedCommand.Kind, handler, handler)]), new SessionLimits()))).Value.Value;
        await Load(session);
        var guard = Guard(session);
        var first = session.Commands.ExecuteAsync(new PausedCommand(guard.DocumentId, guard.Revision, 1), guard).AsTask();
        await handler.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var second = session.Commands.ExecuteAsync(new PausedCommand(guard.DocumentId, guard.Revision, 2), guard).AsTask();
        await session.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(OperationStatus.Cancelled, (await first).Status);
        Assert.Equal(OperationStatus.Cancelled, (await second).Status);
        Assert.Equal([1], handler.Executed);
        AssertHostingResourcesReleased(session);
    }

    [Fact]
    public async Task TemplateFailureIsTypedAndReleasesPreparationCapacity()
    {
        await using var session = (await new DiagramSessionFactory().CreateAsync(new DiagramSessionOptions(NativeAccessMode.Editable,
            new DiagramContributions(documentTemplates: [new DocumentTemplateRegistration(new ThrowingTemplate())]), new SessionLimits()))).Value.Value;
        var result = await session.Documents.CreateAsync(new NewDocumentRequest("test:failure", ActionArguments.Empty, new InitialPresentationRequest()), Expect(session));
        Assert.Equal(OperationStatus.Failed, result.Status);
        Assert.Equal(DiagramLifecycle.Empty, session.CaptureState().Lifecycle);
        await Load(session);
        Assert.Equal(DiagramLifecycle.Active, session.CaptureState().Lifecycle);
    }

    private sealed class ThrowingTemplate : INativeDocumentTemplate
    {
        public DocumentTemplateDescriptor Descriptor { get; } = new("test:failure", "Failure");
        public DocumentTemplateResult Create(ActionArguments arguments, Inceptus.DiagramEngine.Contracts.Creation.IDocumentCreationIdentityProvider identities) => throw new InvalidOperationException("Sensitive plugin detail");
    }
    private sealed record PausedCommand(DocumentId TargetDocumentId, DocumentRevision ExpectedRevision, int Number) : ICommand
    {
        internal static CommandTypeId Kind { get; } = new("test:paused");
        public CommandTypeId TypeId => Kind;
        public CommandCategory Category => CommandCategory.Metadata;
        public AuthoritativeDocumentComponent AffectedComponents => AuthoritativeDocumentComponent.Metadata;
    }
    private sealed class PausedHandler : ICommandHandler, ICommandEnvelopeValidator
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Resume { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal List<int> Executed { get; } = [];
        public ImmutableArray<Diagnostic> Validate(ICommand command) => [];
        public async ValueTask<CommandHandlerResult> HandleAsync(ICommand command, DocumentSnapshot document, CancellationToken cancellationToken)
        {
            var number = ((PausedCommand)command).Number;
            Executed.Add(number);
            if (number == 1)
            {
                Entered.TrySetResult();
                await Resume.Task.WaitAsync(cancellationToken);
            }
            return CommandHandlerResult.NoChange();
        }
    }
}
