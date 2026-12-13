using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.History;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public enum NativeAccessMode { Editable, ReadOnly }
public enum DiagramLifecycle { Empty, Active, Closing, Disposed }
public enum DiagramRuntimeStatus { NotStarted, Ready, Rebuilding, RuntimeFaulted }
public enum DiagramSurfaceStatus { Detached, Attaching, ZeroSize, Resizing, Available, RenderFaulted }
public enum NativeSaveStatus { NoDocument, Clean, Dirty }
public enum NativeLoadBaseline { Unacknowledged, AcceptedNativeSource }
public sealed record NativeSaveState(Optional<DocumentRevision> CurrentRevision,
    Optional<DocumentRevision> AcknowledgedRevision, NativeSaveStatus Status, int OutstandingCheckpoints);
public sealed record SessionGuards(Availability<SessionGuard> Session,
    Availability<DocumentGuard> Document, Availability<HistoryGuard> History)
{
    public Availability<DecorationGuard> Decoration { get; init; } = Availability<DecorationGuard>.Unavailable("NoActiveDocument");
    public Availability<ViewGuard> View { get; init; } = Availability<ViewGuard>.Unavailable("NoActiveDocument");
    public Availability<SelectionGuard> Selection { get; init; } = Availability<SelectionGuard>.Unavailable("NoActiveDocument");
    public Availability<GeometryGuard> Geometry { get; init; } = Availability<GeometryGuard>.Unavailable("SurfaceDetached");
}
public sealed record DiagramState(Guid SessionId, long StateVersion, DiagramLifecycle Lifecycle,
    NativeAccessMode Access, SessionGuards Guards, NativeSaveState NativeSave,
    HistoryStatus History, DiagramRuntimeStatus Runtime, DiagramSurfaceStatus Surface,
    Availability<ValidationSnapshot> Validation)
{
    public Availability<SurfaceSnapshot> SurfaceInfo { get; init; } = Availability<SurfaceSnapshot>.Unavailable("SurfaceDetached");
    public ImmutableArray<OperationDiagnostic> RuntimeDiagnostics { get; init; } = [];
    public ImmutableArray<OperationDiagnostic> SurfaceDiagnostics { get; init; } = [];
    public Availability<SelectionSnapshot> Selection { get; init; } = Availability<SelectionSnapshot>.Unavailable("NoActiveDocument");
    public Availability<ViewportSnapshot> Viewport { get; init; } = Availability<ViewportSnapshot>.Unavailable("NoActiveDocument");
    public Availability<InteractionToken> Interaction { get; init; } = Availability<InteractionToken>.Unavailable("NoActiveInteraction");
    public PresentationPreferences Preferences { get; init; } = new(new Inceptus.DiagramEngine.Contracts.EditorState.GridSettings());
    public Availability<ProfileViewSnapshot> ProfileView { get; init; } = Availability<ProfileViewSnapshot>.Unavailable("NoActiveDocument");
}
public sealed record SurfaceSnapshot(SurfaceLeaseId Lease, Inceptus.DiagramEngine.Contracts.Geometry.SizeD CssSize,
    Inceptus.DiagramEngine.Contracts.Geometry.PointD ClientOrigin, double DevicePixelRatio, long MeasurementGeneration,
    Availability<FrameSnapshot> LastCompletedFrame);
public sealed record FrameSnapshot(DocumentGuard Document, long ContentGeneration, long ViewportGeneration, long Number);
public sealed record DocumentCapture(DocumentSnapshot Document, DocumentGuard Guard, long StateVersion);
public sealed record NativeSaveCapture(ImmutableArray<byte> Bytes, DocumentGuard Guard, SaveCheckpoint Checkpoint);
public sealed record CommandAvailability(bool Allowed, ImmutableArray<OperationDiagnostic> Diagnostics);
public sealed record ValidationSnapshot(DocumentGuard Guard, ImmutableArray<Inceptus.DiagramEngine.Contracts.Diagnostics.Diagnostic> Diagnostics, ImmutableArray<Inceptus.DiagramEngine.Contracts.Validation.ModelValidationIssue> Issues);
public sealed record InitialPresentationRequest(DocumentScopeId? ScopeId = null);
public sealed record ReplacementRequest(DocumentInstallationExpectation Expected, InitialPresentationRequest Presentation,
    NativeLoadBaseline SaveBaseline = NativeLoadBaseline.Unacknowledged);
[Flags]
public enum IdleStages { Session = 1, Runtime = 2, Frame = 4 }
public sealed record IdleRequest(Guid AttachmentId, long MinimumStateVersion = 0, TimeSpan? Timeout = null,
    IdleStages Stages = IdleStages.Session);
public sealed record IdleSnapshot(DiagramState State, IdleStages SatisfiedStages = IdleStages.Session);
public sealed record DocumentTemplateDescriptor(string TemplateId, string DisplayName);
public sealed record NewDocumentRequest(string TemplateId, ActionArguments Arguments, InitialPresentationRequest Presentation);

public interface IDiagramSessionFactory
{
    ValueTask<Operation<IDiagramSession>> CreateAsync(DiagramSessionOptions options, CancellationToken cancellationToken = default);
}
public interface IDiagramSession : IAsyncDisposable
{
    DiagramState CaptureState();
    IAsyncEnumerable<DiagramNotification> WatchAsync(ObservationOptions options, CancellationToken cancellationToken = default);
    IDiagramDocuments Documents { get; }
    IDiagramCommands Commands { get; }
    IDiagramHistory History { get; }
    IDiagramSelection Selection { get; }
    IDiagramContexts Contexts { get; }
    IDiagramProperties Properties { get; }
    IDiagramActions Actions { get; }
    IDiagramEditing Editing { get; }
    IDiagramViewport Viewport { get; }
    IDiagramNavigation Navigation { get; }
    IDiagramToolbox Toolbox { get; }
    IDiagramPresentation Presentation { get; }
    ValueTask<Operation<Unit>> RetryRuntimeAsync(DocumentGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<IdleSnapshot>> WaitForIdleAsync(IdleRequest request, CancellationToken cancellationToken = default);
    ValueTask<Operation<Unit>> CloseDocumentAsync(DocumentGuard expected, CancellationToken cancellationToken = default);
}
public interface IDiagramDocuments
{
    Operation<DocumentCapture> Capture();
    ValueTask<Operation<ImmutableArray<DocumentTemplateDescriptor>>> GetTemplatesAsync(CancellationToken cancellationToken = default);
    ValueTask<Operation<DocumentCapture>> CreateAsync(NewDocumentRequest request, DocumentInstallationExpectation expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<DocumentCapture>> ReplaceAsync(PreparedDocument document, ReplacementRequest request, CancellationToken cancellationToken = default);
    ValueTask<Operation<ValidationSnapshot>> ValidateAsync(DocumentGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<NativeSaveCapture>> CaptureNativeSaveAsync(DocumentGuard expected, CancellationToken cancellationToken = default);
    Operation<NativeSaveState> AcknowledgeSaved(SaveCheckpoint checkpoint);
    Operation<Unit> ReleaseSaveCheckpoint(SaveCheckpoint checkpoint);
}
public interface IDiagramCommands
{
    ValueTask<Operation<CommandAvailability>> CanExecuteAsync(ICommand command, DocumentGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<CommitReceipt>> ExecuteAsync(ICommand command, DocumentGuard expected, CancellationToken cancellationToken = default);
}
public interface IDiagramHistory
{
    ValueTask<Operation<HistoryReceipt>> UndoAsync(HistoryGuard expected, CancellationToken cancellationToken = default);
    ValueTask<Operation<HistoryReceipt>> RedoAsync(HistoryGuard expected, CancellationToken cancellationToken = default);
}
