using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Demo.Demo;

/// <summary>Source application's presentation state. Uses only public engine contracts.</summary>
internal sealed class EditorModel(IDiagramSession session) : IAsyncDisposable
{
    private readonly CancellationTokenSource _lifetime = new();
    private Task? _watch;
    private long _menuGeneration, _draftGeneration;
    private bool _disposed;
    private Guid? _lastInput;
    internal IDiagramSession Session { get; } = session;
    internal DiagramState State => Session.CaptureState();
    internal EditorActions Application { get; } = new(session);
    internal ContextSnapshot? Context { get; private set; }
    internal ActionCatalog? Actions { get; private set; }
    internal EditorDraft? Draft { get; private set; }
    internal string Status { get; set; } = "Ready";
    internal Func<Task>? Changed { get; set; }
    internal bool IsWatching => _watch is { IsCompleted: false };
    internal ViewGuard? View => State.Guards.View.Value.HasValue ? State.Guards.View.Value.Value : null;
    internal DocumentGuard? Document => State.Guards.Document.Value.HasValue ? State.Guards.Document.Value.Value : null;
    internal DocumentInstallationExpectation ExpectedInstallation => Document is { } document
        ? new DocumentInstallationExpectation.Active(document) : new DocumentInstallationExpectation.Empty(State.Guards.Session.Value.Value);
    internal void Start() => _watch ??= Watch();
    private async Task Watch()
    {
        try
        {
            await foreach (var notification in Session.WatchAsync(new(), _lifetime.Token))
            {
                if (_disposed) break;
                switch (notification.Kind)
                {
                    case DiagramNotificationKind.ContextRequested when notification.Context is { } context:
                        await OpenContext(context);
                        break;
                    case DiagramNotificationKind.HostInputRequested when notification.InputRequest is { } input:
                        if (_lastInput != input.RequestId)
                        {
                            _lastInput = input.RequestId;
                            if (input.Sheet is { } sheet) SetDraft(sheet, input.Kind);
                            else await Inspect(input.Target, input.Context.Document, input.Kind);
                        }
                        break;
                    case DiagramNotificationKind.AttachmentChanged:
                    case DiagramNotificationKind.DocumentClosed:
                        await Dismiss(); CloseDraft(); Application.Cancel();
                        break;
                    case DiagramNotificationKind.DocumentCommitted:
                    case DiagramNotificationKind.SelectionChanged:
                    case DiagramNotificationKind.NavigationChanged:
                    case DiagramNotificationKind.ViewportChanged:
                    case DiagramNotificationKind.SurfaceChanged:
                    case DiagramNotificationKind.AnchorMappingChanged:
                        await Dismiss();
                        break;
                    case DiagramNotificationKind.ObservationOverflow:
                    case DiagramNotificationKind.ObservationRejected:
                        await Dismiss(); CloseDraft(); Application.Cancel();
                        Status = "Observation interrupted: " + notification.Reason;
                        break;
                }
                if (Changed is { } changed) await changed();
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
    internal void Report(Operation<PropertyValidation> validation)
    {
        Report<PropertyValidation>(validation);
        if (validation.Value.HasValue && !validation.Value.Value.IsValid)
            Status = string.Join("; ", validation.Value.Value.Diagnostics.Select(d => d.Code + " — " + d.Message));
    }
    internal void Report<T>(Operation<T> operation) => Status = operation.Status +
        (operation.Diagnostics.IsEmpty ? string.Empty : ": " + string.Join("; ", operation.Diagnostics.Select(d => d.Code + " — " + d.Message)));
    internal async Task<ContextSnapshot?> OpenSelectionActions()
    {
        var state = State;
        if (!state.Guards.Selection.Value.HasValue) return null;
        return await OpenSelectionActions(state.Guards.Selection.Value.Value,
            state.Guards.Geometry.Value.HasValue ? state.Guards.Geometry.Value.Value : null);
    }
    internal async Task<ContextSnapshot?> OpenSelectionActions(SelectionGuard selection, GeometryGuard? geometry)
    {
        var generation = _menuGeneration;
        var result = await Session.Contexts.ResolveAsync(new ContextRequest.Exact(selection.Targets, selection.View.Document,
            ContextUse.NativeActions, selection.View, selection, geometry), _lifetime.Token);
        Report(result);
        if (!result.Value.HasValue) return null;
        var context = result.Value.Value;
        if (_disposed || generation != _menuGeneration) { await Session.Contexts.ReleaseAsync(context.Token); return null; }
        await OpenContext(context);
        return ReferenceEquals(context, Context) ? context : null;
    }
    internal async Task OpenBackgroundActions()
    {
        if (View is not { } view) return;
        var result = await Session.Contexts.ResolveAsync(new ContextRequest.Exact([new TargetRef.Background(view)], view.Document,
            ContextUse.NativeActions, view, State.Guards.Selection.Value.HasValue ? State.Guards.Selection.Value.Value : null,
            State.Guards.Geometry.Value.HasValue ? State.Guards.Geometry.Value.Value : null), _lifetime.Token);
        Report(result);
        if (result.Value.HasValue) await OpenContext(result.Value.Value);
    }
    internal async Task OpenContext(ContextSnapshot context)
    {
        await Dismiss();
        var generation = _menuGeneration;
        Context = context;
        var actions = await Session.Actions.GetAsync(context.Token, new(), _lifetime.Token);
        if (_disposed || generation != _menuGeneration) { await Session.Contexts.ReleaseAsync(context.Token); return; }
        Report(actions);
        Actions = actions.Value.HasValue ? actions.Value.Value : null;
    }
    internal async Task Dismiss()
    {
        _menuGeneration++;
        var context = Context;
        Context = null; Actions = null;
        if (context is not null) await Session.Contexts.ReleaseAsync(context.Token);
    }
    internal async Task<ActionOutcome?> Invoke(ActionDescriptor action, ActionArguments arguments)
    {
        if (action.Token is null) return null;
        var result = await Session.Actions.InvokeAsync(action.Token, arguments, _lifetime.Token);
        Report(result);
        await Dismiss();
        if (result.Value.HasValue && result.Value.Value is ActionOutcome.Inspection inspection) SetDraft(inspection.Sheet);
        if (result.Value.HasValue && result.Value.Value is ActionOutcome.Committed { Completion: { Status: ActionCompletionStatus.Failed or ActionCompletionStatus.Unavailable or ActionCompletionStatus.Cancelled } completion })
            Status += "; native edit committed; completion: " + completion.Status +
                (completion.Diagnostics.IsEmpty ? string.Empty : " — " + string.Join("; ", completion.Diagnostics.Select(d => d.Code + ": " + d.Message)));
        return result.Value.HasValue ? result.Value.Value : null;
    }
    internal async Task Inspect(PropertyTarget target, DocumentGuard guard, HostInputKind kind = HostInputKind.Properties)
    {
        CloseDraft();
        var generation = _draftGeneration;
        var result = await Session.Properties.InspectAsync(target, guard, _lifetime.Token);
        Report(result);
        if (!result.Value.HasValue) return;
        if (_disposed || generation != _draftGeneration)
        { if (result.Value.Value.Edit is { } edit) Session.Properties.Release(edit); return; }
        SetDraft(result.Value.Value, kind);
    }
    internal void SetDraft(PropertySheet sheet, HostInputKind kind = HostInputKind.Properties)
    {
        CloseDraft();
        SemanticTypeId? type = null;
        if (kind == HostInputKind.Properties && sheet.Target is PropertyTarget.Native native &&
            Session.Documents.Capture().Value is { HasValue: true } capture && Editor.SameDocument(sheet.Guard, capture.Value.Guard))
        {
            var id = native.Target switch
            {
                TargetRef.Visual v => v.OwnerId,
                TargetRef.SemanticElement e => e.Id,
                TargetRef.SpatialRegion r => r.Id,
                TargetRef.Relationship link => link.Id,
                _ => null
            };
            if (id is not null && capture.Value.Document.SemanticModel.TryGetElement(id, out var owner)) type = owner!.TypeId;
            else if (id is not null && capture.Value.Document.SemanticModel.TryGetRelationship(id, out var relationship)) type = relationship!.TypeId;
        }
        Draft = new(sheet, kind, type);
    }
    internal void CloseDraft()
    {
        _draftGeneration++;
        if (Draft?.Sheet.Edit is { } edit) Session.Properties.Release(edit);
        Draft = null;
    }
    internal async Task Apply(PropertyPatch patch, bool validateOnly = false)
    {
        if (Draft is not { Sheet.Edit: { } edit } draft) return;
        if (validateOnly) { Report(await Session.Properties.ValidateDraftAsync(edit, patch, _lifetime.Token)); return; }
        var result = await Session.Properties.ApplyAsync(edit, patch, _lifetime.Token);
        Report(result);
        // A rejected/stale draft is deliberately retained; never refresh its guard or replay it.
        if (ReferenceEquals(Draft, draft) && result.Status is OperationStatus.Succeeded or OperationStatus.NoChange) CloseDraft();
    }
    internal async Task Create(string template)
    {
        var expected = ExpectedInstallation;
        await Dismiss(); CloseDraft(); Application.Cancel();
        Report(await Session.Documents.CreateAsync(new(template, ActionArguments.Empty, new()), expected, _lifetime.Token));
    }
    internal async Task Close()
    {
        if (Document is not { } document) return;
        await Dismiss(); CloseDraft(); Application.Cancel();
        Report(await Session.CloseDocumentAsync(document, _lifetime.Token));
    }
    internal async Task History(bool undo)
    {
        var state = State;
        if (state.Guards.History.Value.HasValue)
            Report(undo ? await Session.History.UndoAsync(state.Guards.History.Value.Value, _lifetime.Token) :
                await Session.History.RedoAsync(state.Guards.History.Value.Value, _lifetime.Token));
    }
    internal async Task Viewport(ViewportIntent intent)
    { if (View is { } view) Report(await Session.Viewport.ApplyAsync(intent, view, _lifetime.Token)); }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true; Changed = null; Application.Dispose();
        await _lifetime.CancelAsync();
        if (_watch is { } watch) await watch;
        await Dismiss(); CloseDraft();
        await Session.DisposeAsync();
        _lifetime.Dispose();
    }
}
