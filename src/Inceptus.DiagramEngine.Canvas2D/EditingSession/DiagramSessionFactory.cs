using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.Canvas2D.EditingSession;

public sealed class DiagramSessionFactory : IDiagramSessionFactory
{
    private readonly Guid _issuer = Guid.NewGuid();
    private long _attempt;
    public ValueTask<Operation<IDiagramSession>> CreateAsync(DiagramSessionOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var id = new OperationId(_issuer, Interlocked.Increment(ref _attempt));
        return ValueTask.FromResult(cancellationToken.IsCancellationRequested
            ? new Operation<IDiagramSession>(id, OperationStatus.Cancelled)
            : new Operation<IDiagramSession>(id, OperationStatus.Succeeded, new Optional<IDiagramSession>(new PublicSession(new EditingSession(options)))));
    }
    internal static EditingSession Resolve(IDiagramSession session) => ((PublicSession)session).Owner;

    // Public facets expose only the accepted contracts. The sole state owner remains EditingSession.
    private sealed class PublicSession : IDiagramSession
    {
        internal EditingSession Owner { get; }
        private IDiagramSession Session => Owner;
        public PublicSession(EditingSession owner)
        {
            Owner = owner;
            Documents = new DocumentsFacet(owner);
            Commands = new CommandsFacet(owner);
            History = new HistoryFacet(owner);
            Selection = new SelectionFacet(owner);
            Contexts = new ContextsFacet(owner);
            Properties = new PropertiesFacet(owner);
            Actions = new ActionsFacet(owner);
            Editing = new EditingFacet(owner);
            Viewport = new ViewportFacet(owner);
            Navigation = new NavigationFacet(owner);
            Toolbox = new ToolboxFacet(owner);
            Presentation = new PresentationFacet(owner);
        }
        public IDiagramDocuments Documents { get; }
        public IDiagramCommands Commands { get; }
        public IDiagramHistory History { get; }
        public IDiagramSelection Selection { get; }
        public IDiagramContexts Contexts { get; }
        public IDiagramProperties Properties { get; }
        public IDiagramActions Actions { get; }
        public IDiagramEditing Editing { get; }
        public IDiagramViewport Viewport { get; }
        public IDiagramNavigation Navigation { get; }
        public IDiagramToolbox Toolbox { get; }
        public IDiagramPresentation Presentation { get; }
        public DiagramState CaptureState() => Session.CaptureState();
        public IAsyncEnumerable<DiagramNotification> WatchAsync(ObservationOptions options, CancellationToken cancellationToken = default) => Session.WatchAsync(options, cancellationToken);
        public ValueTask<Operation<Unit>> RetryRuntimeAsync(DocumentGuard expected, CancellationToken cancellationToken = default) => Session.RetryRuntimeAsync(expected, cancellationToken);
        public ValueTask<Operation<IdleSnapshot>> WaitForIdleAsync(IdleRequest request, CancellationToken cancellationToken = default) => Session.WaitForIdleAsync(request, cancellationToken);
        public ValueTask<Operation<Unit>> CloseDocumentAsync(DocumentGuard expected, CancellationToken cancellationToken = default) => Session.CloseDocumentAsync(expected, cancellationToken);
        public ValueTask DisposeAsync() => Owner.DisposeAsync();
    }
    private sealed class CommandsFacet(IDiagramCommands owner) : IDiagramCommands
    {
        public ValueTask<Operation<CommandAvailability>> CanExecuteAsync(Inceptus.DiagramEngine.Contracts.Commands.ICommand command, DocumentGuard expected, CancellationToken cancellationToken = default) => owner.CanExecuteAsync(command, expected, cancellationToken);
        public ValueTask<Operation<CommitReceipt>> ExecuteAsync(Inceptus.DiagramEngine.Contracts.Commands.ICommand command, DocumentGuard expected, CancellationToken cancellationToken = default) => owner.ExecuteAsync(command, expected, cancellationToken);
    }
    private sealed class SelectionFacet(IDiagramSelection owner) : IDiagramSelection
    {
        public ValueTask<Operation<SelectionSnapshot>> SetAsync(SelectionRequest request, ViewGuard expected, CancellationToken cancellationToken = default) => owner.SetAsync(request, expected, cancellationToken);
        public ValueTask<Operation<SelectionSnapshot>> ClearAsync(ViewGuard expected, CancellationToken cancellationToken = default) => owner.ClearAsync(expected, cancellationToken);
    }
    private sealed class ContextsFacet(IDiagramContexts owner) : IDiagramContexts
    {
        public ValueTask<Operation<ContextSnapshot>> ResolveAsync(ContextRequest request, CancellationToken cancellationToken = default) => owner.ResolveAsync(request, cancellationToken);
        public ValueTask<Operation<ContextSnapshot>> ValidateAsync(ContextToken context, ContextUse use, CancellationToken cancellationToken = default) => owner.ValidateAsync(context, use, cancellationToken);
        public ValueTask<Operation<Unit>> ReleaseAsync(ContextToken context) => owner.ReleaseAsync(context);
    }
    private sealed class PropertiesFacet(IDiagramProperties owner) : IDiagramProperties
    {
        public ValueTask<Operation<PropertySheet>> InspectAsync(PropertyTarget target, DocumentGuard expected, CancellationToken cancellationToken = default) => owner.InspectAsync(target, expected, cancellationToken);
        public ValueTask<Operation<PropertyValidation>> ValidateDraftAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken = default) => owner.ValidateDraftAsync(edit, patch, cancellationToken);
        public ValueTask<Operation<CommitReceipt>> ApplyAsync(PropertyEditToken edit, PropertyPatch patch, CancellationToken cancellationToken = default) => owner.ApplyAsync(edit, patch, cancellationToken);
        public Operation<Unit> Release(PropertyEditToken edit) => owner.Release(edit);
    }
    private sealed class ViewportFacet(IDiagramViewport owner) : IDiagramViewport
    {
        public ValueTask<Operation<ViewportSnapshot>> ApplyAsync(ViewportIntent intent, ViewGuard expected, CancellationToken cancellationToken = default) => owner.ApplyAsync(intent, expected, cancellationToken);
        public ValueTask<Operation<MappedPoint>> MapClientPointAsync(ClientPointRequest point, CancellationToken cancellationToken = default) => owner.MapClientPointAsync(point, cancellationToken);
        public ValueTask<Operation<AnchorSnapshot>> GetAnchorAsync(AnchorRequest request, ViewGuard expected, CancellationToken cancellationToken = default) => owner.GetAnchorAsync(request, expected, cancellationToken);
        public ValueTask<Operation<Unit>> FocusCanvasAsync(SurfaceLeaseId expectedSurface, CancellationToken cancellationToken = default) => owner.FocusCanvasAsync(expectedSurface, cancellationToken);
    }
    private sealed class NavigationFacet(IDiagramNavigation owner) : IDiagramNavigation
    {
        public ValueTask<Operation<NavigationSnapshot>> GetTargetsAsync(ViewGuard expected, CancellationToken cancellationToken = default) => owner.GetTargetsAsync(expected, cancellationToken);
        public ValueTask<Operation<NavigationSnapshot>> NavigateAsync(NavigationIntent intent, ViewGuard expected, CancellationToken cancellationToken = default) => owner.NavigateAsync(intent, expected, cancellationToken);
    }
    private sealed class EditingFacet(IDiagramEditing owner) : IDiagramEditing
    {
        public ValueTask<Operation<EditOutcome>> ApplyAsync(EditIntent intent, EditGuard expected, CancellationToken cancellationToken = default) => owner.ApplyAsync(intent, expected, cancellationToken);
        public ValueTask<Operation<InteractionToken>> BeginAsync(InteractionIntent intent, GeometryGuard expected, CancellationToken cancellationToken = default) => owner.BeginAsync(intent, expected, cancellationToken);
        public ValueTask<Operation<Unit>> CancelAsync(InteractionToken interaction, CancellationToken cancellationToken = default) => owner.CancelAsync(interaction, cancellationToken);
    }
    private sealed class ActionsFacet(IDiagramActions owner) : IDiagramActions
    {
        public ValueTask<Operation<ActionCatalog>> GetAsync(ContextToken context, ActionQuery query, CancellationToken cancellationToken = default) => owner.GetAsync(context, query, cancellationToken);
        public ValueTask<Operation<ActionOutcome>> InvokeAsync(ActionToken action, ActionArguments arguments, CancellationToken cancellationToken = default) => owner.InvokeAsync(action, arguments, cancellationToken);
    }
    private sealed class HistoryFacet(IDiagramHistory owner) : IDiagramHistory
    {
        public ValueTask<Operation<HistoryReceipt>> UndoAsync(HistoryGuard expected, CancellationToken cancellationToken = default) => owner.UndoAsync(expected, cancellationToken);
        public ValueTask<Operation<HistoryReceipt>> RedoAsync(HistoryGuard expected, CancellationToken cancellationToken = default) => owner.RedoAsync(expected, cancellationToken);
    }
    private sealed class ToolboxFacet(IDiagramToolbox owner) : IDiagramToolbox
    {
        public ValueTask<Operation<ToolboxSnapshot>> GetAsync(ViewGuard expected, CancellationToken cancellationToken = default) => owner.GetAsync(expected, cancellationToken);
        public ValueTask<Operation<InteractionToken>> ActivateAsync(ToolRequest tool, ViewGuard expected, CancellationToken cancellationToken = default) => owner.ActivateAsync(tool, expected, cancellationToken);
        public ValueTask<Operation<InteractionToken>> BeginExternalDropAsync(ToolRequest tool, ViewGuard expected, CancellationToken cancellationToken = default) => owner.BeginExternalDropAsync(tool, expected, cancellationToken);
        public ValueTask<Operation<PlacementPreview>> PreviewExternalDropAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken = default) => owner.PreviewExternalDropAsync(placement, point, cancellationToken);
        public ValueTask<Operation<CommitReceipt>> CommitExternalDropAsync(InteractionToken placement, ClientPointRequest point, CancellationToken cancellationToken = default) => owner.CommitExternalDropAsync(placement, point, cancellationToken);
    }
    private sealed class PresentationFacet(IDiagramPresentation owner) : IDiagramPresentation
    {
        public ValueTask<Operation<DecorationReceipt>> ReplaceDecorationsAsync(DecorationBatch decorations, DecorationGuard expected, CancellationToken cancellationToken = default) => owner.ReplaceDecorationsAsync(decorations, expected, cancellationToken);
        public ValueTask<Operation<Unit>> ClearDecorationsAsync(DecorationGuard expected, CancellationToken cancellationToken = default) => owner.ClearDecorationsAsync(expected, cancellationToken);
        public ValueTask<Operation<PresentationCapture>> CaptureAsync(ViewGuard expected, CancellationToken cancellationToken = default) => owner.CaptureAsync(expected, cancellationToken);
        public ValueTask<Operation<Unit>> RetryRenderAsync(SurfaceLeaseId expectedSurface, CancellationToken cancellationToken = default) => owner.RetryRenderAsync(expectedSurface, cancellationToken);
        public ValueTask<Operation<PresentationPreferences>> SetPreferencesAsync(PresentationPreferences preferences, ViewGuard expected, CancellationToken cancellationToken = default) => owner.SetPreferencesAsync(preferences, expected, cancellationToken);
        public ValueTask<Operation<ProfileViewSnapshot>> SetProfileVisibilityAsync(ProfileViewRequest request, ViewGuard expected, CancellationToken cancellationToken = default) => owner.SetProfileVisibilityAsync(request, expected, cancellationToken);
    }
    private sealed class DocumentsFacet(IDiagramDocuments owner) : IDiagramDocuments
    {
        public Operation<DocumentCapture> Capture() => owner.Capture();
        public ValueTask<Operation<System.Collections.Immutable.ImmutableArray<DocumentTemplateDescriptor>>> GetTemplatesAsync(CancellationToken cancellationToken = default) => owner.GetTemplatesAsync(cancellationToken);
        public ValueTask<Operation<DocumentCapture>> CreateAsync(NewDocumentRequest request, DocumentInstallationExpectation expected, CancellationToken cancellationToken = default) => owner.CreateAsync(request, expected, cancellationToken);
        public ValueTask<Operation<DocumentCapture>> ReplaceAsync(Inceptus.DiagramEngine.Contracts.Documents.PreparedDocument document, ReplacementRequest request, CancellationToken cancellationToken = default) => owner.ReplaceAsync(document, request, cancellationToken);
        public ValueTask<Operation<ValidationSnapshot>> ValidateAsync(DocumentGuard expected, CancellationToken cancellationToken = default) => owner.ValidateAsync(expected, cancellationToken);
        public ValueTask<Operation<NativeSaveCapture>> CaptureNativeSaveAsync(DocumentGuard expected, CancellationToken cancellationToken = default) => owner.CaptureNativeSaveAsync(expected, cancellationToken);
        public Operation<NativeSaveState> AcknowledgeSaved(SaveCheckpoint checkpoint) => owner.AcknowledgeSaved(checkpoint);
        public Operation<Unit> ReleaseSaveCheckpoint(SaveCheckpoint checkpoint) => owner.ReleaseSaveCheckpoint(checkpoint);
    }

}
