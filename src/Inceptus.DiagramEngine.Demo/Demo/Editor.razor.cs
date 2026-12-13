using System.Collections.Immutable;
using System.Diagnostics;
using System.Globalization;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Validation;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;
using ValidationSnapshot = Inceptus.DiagramEngine.Contracts.Hosting.ValidationSnapshot;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private EditorModel? _model;
    private readonly CancellationTokenSource _lifetime = new();
    private ImmutableArray<DocumentTemplateDescriptor> _templates = [];
    private ImmutableArray<ToolDescriptor> _tools = [];
    private ImmutableArray<NavigationTarget> _navigation = [];
    private ImmutableArray<ModelProfileDefinition> _profiles = [];
    private ViewGuard? _catalogView;
    private string CurrentNavigationIndex => _model?.View is { } view &&
        _navigation.FirstOrDefault(target => target.View == view.Context) is { } target
        ? _navigation.IndexOf(target).ToString(CultureInfo.InvariantCulture) : "";
    private string _template = "sample:12", _measurements = "";
    private bool _mounted = true, _compact, _delayApplication, _failApplication, _disposed;
    private InteractionToken? _drop;
    private ValidationSnapshot? _validation;
    private ElementReference _menuElement, _draftElement;
    private object? _focusedMenu, _focusedDraft, _positionedMenu;
    private (Guid Attachment, string Variant)? _successorFocus;
    private IJSObjectReference? _hostModule;
    [Parameter] public DemoWorkspaceMode Mode { get; set; }
    [Parameter] public string? Sample { get; set; }
    private bool ReadOnly => Mode != DemoWorkspaceMode.Editable;
    protected override async Task OnInitializedAsync()
    {

        var contributions = CanvasSurfaceTemplates.Contributions();
        var session = await Factory.CreateAsync(new(ReadOnly ? NativeAccessMode.ReadOnly : NativeAccessMode.Editable, contributions, new()), _lifetime.Token);
        if (!session.Value.HasValue) return;
        _model = new(session.Value.Value);
        _templates = (await _model.Session.Documents.GetTemplatesAsync(_lifetime.Token)).Value.Value;
        _profiles = contributions.Profiles.Definitions;
        _scopeActions = contributions.Navigation;
        _placementItems = [.. contributions.Placement.Registrations.Select(r => r.ToolboxItemId)];
        _model.Changed = () => InvokeAsync(async () => { await StartWorkspace(); await RefreshCatalogs(); await RefreshActions(); StateHasChanged(); });
        await RefreshCatalogs();
        _model.Start();
    }
    protected override async Task OnAfterRenderAsync(bool firstRender)
    {
        _hostRender?.TrySetResult();
        if (_disposed || _model is null) return;
        _hostModule ??= await JavaScript.InvokeAsync<IJSObjectReference>("import", _lifetime.Token, ["./inceptus.documents.js"]);
        if (!_browserStarting)
        {
            _browserStarting = true;
            _workspaceModule = await JavaScript.InvokeAsync<IJSObjectReference>("import", _lifetime.Token, ["./editorWorkspace.js"]);
            _receiver = DotNetObjectReference.Create(this);
            _binding = await _workspaceModule.InvokeAsync<IJSObjectReference>("bindToolbox", _root, _receiver);
            var preferences = await _workspaceModule.InvokeAsync<string?[]>("readPreferences");
            _dark = preferences[0] == "dark";
            _language = SupportedLanguage(preferences[1]);
            _browserReady = true;
            await StartWorkspace();
            if (!_disposed) StateHasChanged();
        }
        if (_model.Context is { } menu && _model.Actions is not null && !HasModal &&
            (_smartMenu || !ReferenceEquals(_positionedMenu, menu)) && _workspaceModule is not null)
        {
            _positionedMenu = menu;
            if (_smartMenu && _smartAnchor is { } anchor && _model.State.Viewport.Value is { HasValue: true } viewport)
            {
                var map = viewport.Value.DocumentToSurface;
                var from = map.TransformPoint(anchor.Bounds.TopLeft);
                var to = map.TransformPoint(new(anchor.Bounds.Right, anchor.Bounds.Bottom));
                var point = anchor.Target is TargetRef.Visual { OwnerKind: SemanticOwnerKind.Relationship };
                var focus = _successorFocus;
                _successorFocus = null;
                await _workspaceModule.InvokeVoidAsync("fitSmartPanels", _menuElement,
                    point ? anchor.SurfacePosition.Position.X : from.X, point ? anchor.SurfacePosition.Position.Y : from.Y,
                    point ? anchor.SurfacePosition.Position.X : to.X, point ? anchor.SurfacePosition.Position.Y : to.Y,
                    focus?.Attachment == anchor.Geometry.View.Document.AttachmentId ? focus?.Variant : null);
            }
            else if (menu.Anchor is { IsClipped: false } popup)
                await _workspaceModule.InvokeVoidAsync("fitMenu", _menuElement, popup.ClientPosition.X, popup.ClientPosition.Y);
        }
        if (_leave is not null)
        {
            _focusedSettings = null;
            if (!ReferenceEquals(_focusedLeave, _leave))
            { _focusedLeave = _leave; await _hostModule.InvokeVoidAsync("focusHostPanel", _leaveElement, true); }
        }
        else if (_settingsDraft is { } settings)
        {
            if (!ReferenceEquals(_focusedSettings, settings))
            { _focusedSettings = settings; await _hostModule.InvokeVoidAsync("focusHostPanel", _settingsElement, true); }
        }
        else if (_model.Draft is { } draft)
        {
            object activeForm = (object?)ColoursFor(draft) ?? draft;
            if (!ReferenceEquals(activeForm, _focusedDraft))
            {
                _focusedDraft = activeForm;
                await _hostModule.InvokeVoidAsync("focusHostPanel", _draftElement, true);
                if (ReferenceEquals(_returnToColoursButton, draft)) _returnToColoursButton = null;
            }
        }
        else if (_restoreSettingsFocus)
        {
            _restoreSettingsFocus = false;
            if (_model.View is not null) await _settingsButton.FocusAsync(preventScroll: true);
        }
        else if (!_smartMenu && _model.Context is { } context && !ReferenceEquals(context, _focusedMenu))
        { _focusedMenu = context; await _hostModule.InvokeVoidAsync("focusHostPanel", _menuElement, false); }
    }
    private bool _browserStarting, _browserReady, _started;
    private async Task StartWorkspace()
    {
        if (!_browserReady || _started || _disposed || _model is not { } model || model.State.Surface != DiagramSurfaceStatus.Available) return;
        _started = true;
        if (model.Document is not null) return;
        if (ReadOnly) await WorkspaceSamples.Install(model, Sample ?? "pool", JavaScript, _measurementId, _lifetime.Token);
        else await model.Create("bpmn:empty");
    }

    private async Task RefreshCatalogs()
    {
        if (_disposed || _model?.View is not { } view) { _tools = []; _navigation = []; _catalogView = null; return; }
        if (_catalogView is { } previous && SameDocument(previous.Document, view.Document) && previous.Generation == view.Generation && previous.Context == view.Context) return;
        _catalogView = view;
        var tools = await _model.Session.Toolbox.GetAsync(view, _lifetime.Token);
        var navigation = await _model.Session.Navigation.GetTargetsAsync(view, _lifetime.Token);
        if (_disposed || !ReferenceEquals(_catalogView, view)) return;
        _tools = tools.Value.HasValue ? tools.Value.Value.Tools : [];
        _navigation = navigation.Value.HasValue ? navigation.Value.Value.Targets : [];
    }
    private async Task Create()
    {
        await _model!.Create(_template);
        await RefreshCatalogs();
    }
    private async Task OpenNative(InputFileChangeEventArgs input)
    {
        var model = _model!;
        var expected = model.ExpectedInstallation; // Capture before any file I/O, never silently rebase.
        try
        {
            await using var stream = input.File.OpenReadStream(64 * 1024 * 1024, _lifetime.Token);
            var service = new NativeDocumentService(CanvasSurfaceTemplates.Contributions().AnchorPolicies);
            var prepared = await service.ReadAsync(stream, new(), _lifetime.Token);
            model.Report(prepared);
            if (prepared.Value.HasValue && !_disposed)
                model.Report(await model.Session.Documents.ReplaceAsync(prepared.Value.Value,
                    new(expected, new(), NativeLoadBaseline.AcceptedNativeSource), _lifetime.Token));
        }
        catch (IOException) { model.Status = "Native input could not be read; current document retained."; }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
    private async Task Save()
    {
        var model = _model!;
        if (model.Document is not { } guard) return;
        var result = await model.Session.Documents.CaptureNativeSaveAsync(guard, _lifetime.Token);
        model.Report(result);
        if (!result.Value.HasValue) return;
        var capture = result.Value.Value;
        try
        {
            await BrowserFileDownload.DownloadAsync(JavaScript, capture.Bytes.AsMemory(), "application/json", "diagram.inceptus.json", _lifetime.Token);
            // Browser acknowledgment means delivery to the download mechanism, not durable disk persistence.
            model.Report(model.Session.Documents.AcknowledgeSaved(capture.Checkpoint));
        }
        catch (JSException) { model.Status = "Download failed; native save was not acknowledged."; }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { model.Session.Documents.ReleaseSaveCheckpoint(capture.Checkpoint); }
    }
    private async Task Validate()
    {
        if (_model?.Document is not { } guard) return;
        var result = await _model.Session.Documents.ValidateAsync(guard, _lifetime.Token);
        _model.Report(result);
        if (result.Value.HasValue) _validation = result.Value.Value;
    }
    internal static bool SameDocument(DocumentGuard expected, DocumentGuard? actual) => actual is not null &&
        expected.SessionId == actual.SessionId && expected.AttachmentId == actual.AttachmentId && expected.DocumentId == actual.DocumentId && expected.Revision == actual.Revision;
    private async Task RevealIssue(ModelValidationIssue issue)
    {
        var model = _model!;
        if (_validation is null || !SameDocument(_validation.Guard, model.Document) || issue.Target.SemanticElementId is not { } id) return;
        var captured = model.Session.Documents.Capture();
        if (!captured.Value.HasValue || !SameDocument(_validation.Guard, captured.Value.Value.Guard)) return;
        var document = captured.Value.Value.Document;
        var relationship = document.SemanticModel.TryGetRelationship(id, out _);
        TargetRef target = issue.Target.VisualStateId is { } visual ? new TargetRef.Visual(visual, id, relationship ? SemanticOwnerKind.Relationship : SemanticOwnerKind.Element) :
            relationship ? new TargetRef.Relationship(id) : new TargetRef.SemanticElement(id);
        // Use the immutable model's authoritative scope resolver, then verify the engine's navigation choices.
        if (document.SemanticModel.TryGetScope(id, out var scope) && scope is not null &&
            model.View is { } sourceView && sourceView.Context != new ProcessScopePresentationContext(scope.Id))
        {
            var targets = await model.Session.Navigation.GetTargetsAsync(sourceView, _lifetime.Token);
            if (!targets.Value.HasValue || !targets.Value.Value.Targets.Any(t => t.Allowed && t.View == new ProcessScopePresentationContext(scope.Id)))
            { model.Status = "Issue target has no available view."; return; }
            var moved = await model.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(scope.Id), sourceView, _lifetime.Token);
            model.Report(moved);
            if (moved.Status is not (OperationStatus.Succeeded or OperationStatus.NoChange)) return;
        }
        if (model.View is { } view)
        {
            var result = await model.Session.Viewport.ApplyAsync(new ViewportIntent.Reveal(target), view, _lifetime.Token);
            model.Report(result);
            if (result.Status is OperationStatus.Succeeded or OperationStatus.NoChange && model.View is { } current)
                model.Report(await model.Session.Selection.SetAsync(new(SelectionMode.Replace, [target], RepresentationPolicy.AllEligible), current, _lifetime.Token));
        }
    }
    private Task DocumentProperties() => _model?.Document is { } document ? _model.Inspect(new PropertyTarget.Document(), document) : Task.CompletedTask;
    private async Task ToggleProfile(ModelProfileId profile)
    {
        if (_model?.View is not { } view) return;
        var choices = _model.State.ProfileView.Value.HasValue ? _model.State.ProfileView.Value.Value.Choices : new ProfileViewRequest(ImmutableDictionary<ModelProfileId, bool>.Empty, ImmutableDictionary<ModelProfileElementViewStateKey, bool>.Empty);
        var visible = choices.Visibility.GetValueOrDefault(profile, true);
        _model.Report(await _model.Session.Presentation.SetProfileVisibilityAsync(choices with { Visibility = choices.Visibility.SetItem(profile, !visible) }, view, _lifetime.Token));
    }
    private Task InspectSelection()
    {
        var state = _model!.State;
        if (!state.Selection.Value.HasValue || _model.Document is not { } document) return Task.CompletedTask;
        var targets = state.Selection.Value.Value.Representations;
        var geometry = state.Guards.Geometry.Value.HasValue ? state.Guards.Geometry.Value.Value : null;
        return targets.Length switch { 0 => DocumentProperties(), 1 => _model.Inspect(new PropertyTarget.Native(targets[0], geometry), document), _ => _model.Inspect(new PropertyTarget.Many(targets, geometry), document) };
    }
    private async Task Parent()
    { if (_model?.View is { } view) _model.Report(await _model.Session.Navigation.NavigateAsync(new NavigationIntent.Parent(), view, _lifetime.Token)); }
    private async Task NavigateView(ChangeEventArgs args)
    {
        if (_model?.View is { } view && int.TryParse(args.Value?.ToString(), out var index) && index >= 0 && index < _navigation.Length)
            _model.Report(await _model.Session.Navigation.NavigateAsync(new NavigationIntent.OpenPresentation(_navigation[index].View), view, _lifetime.Token));
    }
    private async Task Activate(ToolDescriptor tool)
    { if (_model?.View is { } view) { var result = await _model.Session.Toolbox.ActivateAsync(new(tool.ToolId, ActionArguments.Empty), view, _lifetime.Token); _model.Report(result); if (result.Value.HasValue) _activeTool = tool.ToolId; } }
    private async Task CancelDrop() { if (_drop is { } drop) { _drop = null; await _model!.Session.Editing.CancelAsync(drop, _lifetime.Token); } }
    private async Task CancelInteraction() { if (_model!.State.Interaction.Value.HasValue) _model.Report(await _model.Session.Editing.CancelAsync(_model.State.Interaction.Value.Value, _lifetime.Token)); }
    private async Task ToggleMount() { await CancelDrop(); await _model!.Dismiss(); _model.CloseDraft(); _model.Application.Cancel(); _mounted = !_mounted; }
    private async Task RetryRuntime() { if (_model?.Document is { } document) _model.Report(await _model.Session.RetryRuntimeAsync(document, _lifetime.Token)); }
    private async Task RetryRender() { if (_model!.State.SurfaceInfo.Value.HasValue) _model.Report(await _model.Session.Presentation.RetryRenderAsync(_model.State.SurfaceInfo.Value.Value.Lease, _lifetime.Token)); }
    private async Task InvokeAction(ActionDescriptor action)
    {
        var model = _model!;
        var smart = _smartMenu;
        if (!smart || action.Effect != NativeActionEffect.Inspection) SuppressCurrentSmart();
        var outcome = await model.Invoke(action, ActionArguments.Empty);
        if (!smart && !_disposed && model.Draft is null) await FocusCanvas();
        if (smart && action.Key.ActionId == "bpmn:smart-next" && action.Key.VariantKey is { } variant &&
            outcome is ActionOutcome.Committed { Completion.Status: ActionCompletionStatus.Applied } committed)
            _successorFocus = (committed.Receipt.AttachmentId, variant);
    }
    private async Task ApplyGroup(PropertyPatchGroup group, bool validateOnly)
    {
        if (_model!.Draft?.Patch(group) is not { } patch) return;
        await _model.Apply(patch, validateOnly);
        if (!validateOnly && _model.Draft is null) await FocusCanvas();
    }
    private async Task ApplyElementForm(EditorDraft draft)
    {
        if (draft.ElementPatch() is not { } patch) return;
        if (patch.Fields.IsEmpty && patch.Type is null) { await CloseDraft(); return; }
        await _model!.Apply(patch);
        if (_model.Draft is null) await ResumeAfterDraft();
    }
    private async Task CloseDraft()
    {
        _colourDraft = null;
        _returnToColoursButton = null;
        _model!.CloseDraft();
        await ResumeAfterDraft();
    }
    private async Task ResumeAfterDraft()
    {
        await RefreshActions();
        await FocusCanvas();
    }
    private async Task DismissMenu() { SuppressCurrentSmart(); await _model!.Dismiss(); await FocusCanvas(); }
    private async Task FocusCanvas() { if (_model!.State.SurfaceInfo.Value.HasValue) await _model.Session.Viewport.FocusCanvasAsync(_model.State.SurfaceInfo.Value.Value.Lease, _lifetime.Token); }
    private Task DraftKeyDown(KeyboardEventArgs args) => args.Key == "Escape" ? CloseDraft() : Task.CompletedTask;
    private Task MenuKeyDown(KeyboardEventArgs args) => args.Key == "Escape" ? DismissMenu() : Task.CompletedTask;
    private async Task HostKeyDown(KeyboardEventArgs args)
    {
        if (args.Key != "Escape" || _model is null) return;
        if (_model.Context is not null) await DismissMenu();
        else if (_panel is not null) { ClosePanel(); await FocusCanvas(); }
        else await CancelInteraction();
    }
    private static string MenuStyle(ContextSnapshot context) => context.Anchor is { IsClipped: false } anchor ?
        FormattableString.Invariant($"left:clamp(8px,{anchor.ClientPosition.X}px,calc(100vw - 15.5rem));top:clamp(8px,{anchor.ClientPosition.Y}px,calc(100vh - 8rem))") : string.Empty;
    private static int PopupActionOrder(ActionDescriptor action) => action.Key.ActionId switch
    {
        "bpmn:properties" => -1,
        "bpmn:delete" => 1,
        _ => 0
    };
    private async Task InspectApplication()
    {
        var model = _model!;
        if (model.Context is not { } context) return;
        var captured = context.Captured;
        await model.Dismiss(); // The immutable capture deliberately outlives the menu lease.
        var names = string.Join(", ", captured.Targets.Select(TargetLabel));
        var delay = _delayApplication;
        var fail = _failApplication;
        var pending = model.Application.InspectAsync(captured, async token =>
        {
            if (delay) await Task.Delay(TimeSpan.FromSeconds(3), token);
            if (fail) throw new InvalidOperationException("Example application service failure.");
            return T("Information") + " · " + names;
        });
        var generation = model.Application.Generation;
        var result = await pending;
        if (!_disposed && generation == model.Application.Generation)
            model.Status = result ? "Application result installed; native document unchanged." : model.Application.Error ?? "Application result retired or target stale.";
    }
    private void CancelApplication() => _model!.Application.Cancel();
    private async Task SaveApplicationNote()
    { _model!.Status = await _model.Application.SaveNoteAsync() ? "Application note saved." : "Application target or policy is stale; reopen the inspector."; }
    private async Task Measure()
    {
        if (_measuring) return;
        var model = _model!;
        if (!model.State.Selection.Value.HasValue || model.State.Selection.Value.Value.Representations.IsEmpty) { model.Status = "Select a target before measuring."; return; }
        _measuring = true;
        try
        {
            var contexts = new List<double>(); var properties = new List<double>();
            for (var index = 0; index < 35; index++)
            {
                var timer = Stopwatch.StartNew();
                await model.OpenSelectionActions();
                if (model.Actions is null) return;
                if (index >= 5) contexts.Add(timer.Elapsed.TotalMilliseconds);
                await model.Dismiss();
                timer.Restart(); await InspectSelection();
                if (model.Draft is null) return;
                if (index >= 5) properties.Add(timer.Elapsed.TotalMilliseconds);
                model.CloseDraft();
            }
            contexts.Sort(); properties.Sort();
            _measurements += FormattableString.Invariant($"{_template}: warmup=5 n=30; context/Smart p95={contexts[28]:F3} ms; property inspection p95={properties[28]:F3} ms. Public host completion, not physical paint.\n");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _measuring = false; }
    }
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _leave?.TrySetResult("stay");
        if (_binding is not null) { await _binding.InvokeVoidAsync("dispose"); await _binding.DisposeAsync(); }
        _receiver?.Dispose();
        if (_workspaceModule is not null) await _workspaceModule.DisposeAsync();
        await _lifetime.CancelAsync();
        if (_artifactTask is { } artifact) await artifact;
        if (_model is { } model) await model.DisposeAsync();
        _focusedDraft = null; _focusedMenu = null;
        if (_hostModule is { } module) await module.DisposeAsync();
        _lifetime.Dispose();
        GC.SuppressFinalize(this);
    }
}
