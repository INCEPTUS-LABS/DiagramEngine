using System.Collections.Immutable;
using System.Globalization;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Routing;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private ElementReference _root, _leaveElement;
    private DotNetObjectReference<Editor>? _receiver;
    private IJSObjectReference? _workspaceModule, _binding;
    private TaskCompletionSource<string>? _leave, _focusedLeave;
    private ElementReference _settingsButton, _settingsElement;
    private GridSettingsDraft? _settingsDraft, _focusedSettings;
    private bool _restoreSettingsFocus;
    private bool HasModal => _settingsDraft is not null || _model?.Draft is not null || _leave is not null;
    private bool _dark, _collapsed, _maximized, _smart = true;
    private string _language = "en";
    private string? _expandedGroup, _panel;
    private int _selectorVersion;
    private ImmutableHashSet<ToolboxItemId> _placementItems = [];
    private ToolboxItemId? _activeTool;
    private AnchorSnapshot? _smartAnchor;
    private Inceptus.DiagramEngine.Contracts.ScopeNavigation.ScopeNavigationCatalog? _scopeActions;
    private DocumentScopeId? _smartChild;
    private ImmutableArray<(string Label, ImmutableArray<ActionDescriptor> Actions)> _successorRows = [];
    private ContextSnapshot? _quickContext;
    private bool _smartMenu => _quickContext is not null && ReferenceEquals(_quickContext, _model?.Context);
    private (string Stamp, long Selection, long Content, long Viewport, long Measurement)? _toolbarState;
    private (Guid Attachment, long Selection)? _dismissedSmart;
    private readonly HashSet<string> _availableTools = new(StringComparer.Ordinal);
    private static readonly (string Id, string Label, string Icon)[] ToolbarActions =
        [("bpmn:align-horizontal", "Align horizontally", "diagram:align-horizontal"),
         ("bpmn:align-vertical", "Align vertically", "diagram:align-vertical"),
         ("bpmn:auto-arrange", "Auto Arrange", "diagram:auto-arrange")];
    private static readonly Dictionary<string, string> SampleNames = new(StringComparer.Ordinal)
    { ["pool"] = "Pool", ["order"] = "Order process", ["vertical"] = "Vertical sequence flow", ["diagonal"] = "Diagonal message flow", ["message"] = "Message flow" };
    private static string DemoVersion => "2.0 Demo";
    private string T(string label) => WorkspaceText.Get(label, _language);
    private static string SupportedLanguage(string? language) => language is "pl" or "de" or "fr" or "es" ? language : "en";
    private string ZoomLabel => _model?.State.Viewport.Value is { HasValue: true } viewport ?
        viewport.Value.Viewport.Zoom.ToString("P0", CultureInfo.GetCultureInfo(_language)) : "100%";
    private string ValidationLabel => _validation is { } validation && SameDocument(validation.Guard, _model?.Document)
        ? validation.Issues.Length == 0 ? T("Valid") : $"{T("Validation")}: {validation.Issues.Length}" : "";
    private string StatusText => T(_model!.Status is "Succeeded" or "NoChange" ? "Ready" : _model.Status);
    private bool IsDirty => !ReadOnly && _model?.State.NativeSave.Status == NativeSaveStatus.Dirty;
    private string SelectionInformation => _model?.State.Selection.Value is { HasValue: true } selection && !selection.Value.Owners.IsEmpty
        ? string.Join(", ", selection.Value.Owners.Select(TargetLabel)) : T("No selection");
    private string TargetLabel(TargetRef target)
    {
        if (_model!.Session.Documents.Capture().Value is not { HasValue: true } capture) return T("No selection");
        var semantic = capture.Value.Document.SemanticModel;
        var id = target switch
        {
            TargetRef.Visual visual => visual.OwnerId,
            TargetRef.SemanticElement element => element.Id,
            TargetRef.Relationship link => link.Id,
            TargetRef.SpatialRegion region => region.Id,
            _ => null
        };
        if (id is null) return ScopeLabel;
        if (semantic.TryGetElement(id, out var item) && item is not null) return Caption(item.TypeId, item.Properties);
        if (semantic.TryGetRelationship(id, out var relation) && relation is not null) return Caption(relation.TypeId, relation.Properties);
        return T("No selection");
        string Caption(SemanticTypeId type, PropertyMap fields) =>
            fields.TryGetValue(BpmnSemanticProperties.Name, out var name) && name.Kind == PropertyValueKind.Text && name.TextValue.Length > 0
                ? name.TextValue : type.Value;
    }
    private string ScopeLabel => _navigation.FirstOrDefault(t => t.View == _model?.View?.Context) is { } active ? NavigationLabel(active) : T("Main Process");
    private string NavigationLabel(NavigationTarget target) => target.View is ProcessScopePresentationContext scope &&
        _model!.Session.Documents.Capture().Value is { HasValue: true } capture &&
        scope.ScopeId == capture.Value.Document.SemanticModel.RootScopeId ? T("Main Process") : target.Label;
    private string PanelTitle => _panel switch
    {
        "tips" => "Tips & Guides",
        "maintenance" => "Demo maintenance",
        "simulation" => "Simulation examples",
        "information" => "Information",
        "publish" => "Publish",
        _ => "Validation"
    };
    private void ClosePanel() => _panel = null;
    private async Task OpenPanel(string name) { _panel = name; await _model!.Dismiss(); }

    private sealed class GridSettingsDraft(ViewGuard view, GridSettings grid)
    {
        internal ViewGuard View { get; } = view;
        internal bool ShowGrid { get; set; } = grid.ShowGrid;
        internal bool SnapToGrid { get; set; } = grid.SnapToGrid;
        internal string Distance { get; set; } = grid.PointDistance.ToString("R", CultureInfo.InvariantCulture);
        internal bool Applying { get; set; }
        internal bool ApplyFailed { get; set; }
        internal double? PointDistance => double.TryParse(Distance, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
            double.IsFinite(value) && value > 0 ? value : null;
    }

    private async Task OpenSettings()
    {
        if (HasModal || _model is not { } model) return;
        await CancelDrop();
        await CancelInteraction();
        if (_disposed || HasModal) return;
        var state = model.State;
        if (state.Guards.View.Value is not { HasValue: true } view) return;
        _settingsDraft = new(view.Value, state.Preferences.Grid);
        ClosePanel();
        await model.Dismiss();
    }

    private async Task ApplySettings(GridSettingsDraft draft)
    {
        if (!ReferenceEquals(_settingsDraft, draft) || draft.Applying || draft.PointDistance is not { } distance) return;
        var model = _model!;
        draft.Applying = true;
        try
        {
            var grid = new GridSettings { ShowGrid = draft.ShowGrid, SnapToGrid = draft.SnapToGrid, PointDistance = distance };
            var result = await model.Session.Presentation.SetPreferencesAsync(new(grid), draft.View, _lifetime.Token);
            model.Report(result);
            draft.ApplyFailed = result.Status is not (OperationStatus.Succeeded or OperationStatus.NoChange);
        }
        finally { draft.Applying = false; }
        if (!draft.ApplyFailed && ReferenceEquals(_settingsDraft, draft)) await CloseSettings();
    }

    private async Task CloseSettings()
    {
        if (_settingsDraft is not { Applying: false }) return;
        _settingsDraft = null;
        _focusedSettings = null;
        _restoreSettingsFocus = true;
        await RefreshActions();
    }

    private async Task InspectAndShow() { await InspectApplication(); if (!_disposed) _panel = "information"; }
    private async Task ValidateAndShow() { await OpenPanel("validation"); await Validate(); }
    private async Task Navigate(NavigationTarget target)
    {
        if (_model?.View is { } view && target.Allowed)
            _model.Report(await _model.Session.Navigation.NavigateAsync(new NavigationIntent.OpenPresentation(target.View), view, _lifetime.Token));
    }
    private Task SavePreferences() => _workspaceModule is null ? Task.CompletedTask :
        _workspaceModule.InvokeVoidAsync("writePreferences", _dark ? "dark" : "light", _language).AsTask();
    private Task SetTestZoom(ChangeEventArgs args) => args.Value?.ToString() switch
    {
        "50%" => _model!.Viewport(new ViewportIntent.ZoomTo(0.5)),
        "100%" => _model!.Viewport(new ViewportIntent.ActualSize()),
        "200%" => _model!.Viewport(new ViewportIntent.ZoomTo(2)),
        _ => Task.CompletedTask
    };
    private async Task ToggleTheme() { _dark = !_dark; await SavePreferences(); }
    private async Task ChangeLanguage(ChangeEventArgs args) { _language = SupportedLanguage(args.Value?.ToString()); await SavePreferences(); }
    private void SelectMode(ChangeEventArgs args)
    {
        if (Enum.TryParse<DemoWorkspaceMode>(args.Value?.ToString(), out var next) && next != Mode)
            Navigation.NavigateTo(next switch { DemoWorkspaceMode.Editable => "editor", DemoWorkspaceMode.ReadOnly => "viewer", _ => "simulation" });
    }
    private void ChangeSample(ChangeEventArgs args)
    {
        if (args.Value?.ToString() is { } name && SampleNames.ContainsKey(name))
            Navigation.NavigateTo((Mode == DemoWorkspaceMode.Simulation ? "simulation" : "viewer") + "?sample=" + name);
    }
    private void AnswerLeave(string choice) => _leave?.TrySetResult(choice);
    private void LeaveKey(KeyboardEventArgs args) { if (args.Key == "Escape") AnswerLeave("stay"); }
    private async Task<bool> MayLeave(CancellationToken cancellation)
    {
        if (!IsDirty) return true;
        var guard = _model!.Document!;
        _leave?.TrySetResult("stay");
        var prompt = _leave = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await InvokeAsync(StateHasChanged);
        try
        {
            var choice = await prompt.Task.WaitAsync(cancellation);
            if (_disposed || !SameDocument(guard, _model.Document)) return false;
            if (choice == "save") { await Save(); return !IsDirty && SameDocument(guard, _model.Document); }
            return choice == "discard";
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return false; }
        finally { if (ReferenceEquals(_leave, prompt)) { _leave = null; _selectorVersion++; if (!_disposed) await InvokeAsync(StateHasChanged); } }
    }
    private async Task BeforeNavigation(LocationChangingContext context)
    { if (!await MayLeave(context.CancellationToken)) context.PreventNavigation(); }
    private async Task NewDiagram()
    { if (await MayLeave(_lifetime.Token)) await _model!.Create("bpmn:empty"); }

    private static string GroupLabel(string group) => group.Split(':')[^1] switch
    { "events" => "Events", "gateways" => "Gateways", "tasks" => "Tasks", "activities" => "Activities", "flow-elements" => "BPMN", "flow" or "flows" => "Flows", var name => name };
    private static string GroupIcon(string group) => group.Split(':')[^1] switch
    { "events" => "bpmn:start-event", "gateways" => "bpmn:exclusive-gateway", "flow" or "flows" or "connections" => "diagram:flow", _ => "bpmn:task" };
    private static string? ToolIcon(ToolDescriptor tool) => tool.SymbolKey ?? tool.ToolId.Value;
    private static string TypeLabel(SemanticTypeId type) =>
        type == BpmnSemanticTypes.SequenceFlow ? "Sequence Flow" : type == BpmnSemanticTypes.MessageFlow ? "Message Flow" :
        type == BpmnSemanticTypes.Participant ? "Participant" :
        type == Inceptus.DiagramEngine.Organizational.Semantics.OrganizationalSemanticTypes.Pool ? "Pool" :
        BpmnElementTypeSwitching.GetDisplayName(type);
    private string _lastPlacement = "";
    private bool CanPlace(ToolDescriptor tool) => !ReadOnly && tool.Available && _placementItems.Contains(tool.ToolId);
    private string PlacementStamp => _model?.View is { } view && _model.State.SurfaceInfo.Value is { HasValue: true } info ?
        FormattableString.Invariant($"{view.Document.AttachmentId:N}/{view.Document.Revision.Value}/{view.Generation}/{info.Value.Lease.Generation}") : "";
    [JSInvokable]
    public async Task ToolboxPointer(string kind, string toolId, string guard, double x, double y)
    {
        if (_disposed || _model is not { } model) return;
        if (kind is "leave" or "cancel" || guard.Length == 0 || guard != PlacementStamp || !double.IsFinite(x) || !double.IsFinite(y))
        { await CancelDrop(); return; }
        if (kind is not ("preview" or "drop") || model.View is not { } view ||
            _tools.FirstOrDefault(t => t.ToolId.Value == toolId && CanPlace(t)) is not { } tool) return;
        if (_drop is null)
        {
            _lastPlacement = "";
            var result = await model.Session.Toolbox.BeginExternalDropAsync(new(tool.ToolId, ActionArguments.Empty), view, _lifetime.Token);
            model.Report(result);
            if (!result.Value.HasValue) return;
            _drop = result.Value.Value;
        }
        if (guard != PlacementStamp || model.State.SurfaceInfo.Value is not { HasValue: true } surface)
        { await CancelDrop(); return; }
        var point = new ClientPointRequest(surface.Value.Lease, new(x, y));
        if (kind == "preview")
        {
            var preview = await model.Session.Toolbox.PreviewExternalDropAsync(_drop, point, _lifetime.Token);
            model.Report(preview);
            if (preview.Value.HasValue && preview.Value.Value.Bounds is { } bounds)
                _lastPlacement = FormattableString.Invariant($"Preview client ({x:F2}, {y:F2}); scene centre ({bounds.X + bounds.Width / 2:F2}, {bounds.Y + bounds.Height / 2:F2}); valid={preview.Value.Value.IsValid}.");
        }
        else
        {
            var token = _drop;
            _drop = null;
            var committed = await model.Session.Toolbox.CommitExternalDropAsync(token, point, _lifetime.Token);
            model.Report(committed);
            if (committed.Value.HasValue)
                _lastPlacement += FormattableString.Invariant($" Drop client ({x:F2}, {y:F2}); revision {committed.Value.Value.BeforeRevision.Value} → {committed.Value.Value.AfterRevision.Value}.");
            else await model.Session.Editing.CancelAsync(token, _lifetime.Token);
        }
        if (!_disposed) await InvokeAsync(StateHasChanged);
    }
    private void SuppressCurrentSmart()
    {
        if (_model?.State.Guards.Selection.Value is { HasValue: true } selected)
            _dismissedSmart = (selected.Value.View.Document.AttachmentId, selected.Value.Generation);
    }
    private async Task ToggleSmart()
    {
        _smart = !_smart;
        if (!_smart && _smartMenu) await _model!.Dismiss();
        _dismissedSmart = null;
        await RefreshActions();
    }
    private async Task RefreshActions()
    {
        if (_disposed || ReadOnly || _model is not { } model || model.State.Guards.Selection.Value is not { HasValue: true } selected ||
            model.State.Guards.Geometry.Value is not { HasValue: true } geometry) { _availableTools.Clear(); _toolbarState = null; return; }
        var selection = selected.Value;
        var g = geometry.Value;
        var key = (PlacementStamp, selection.Generation, g.ContentGeneration, g.ViewportGeneration, g.MeasurementGeneration);
        if (_toolbarState != key)
        {
            _toolbarState = key;
            _availableTools.Clear();
            await QueryToolbar(selection, g, null);
        }
        var identity = (selection.View.Document.AttachmentId, selection.Generation);
        if (!_smart || _measuring || _panel is not null || _dismissedSmart == identity || selection.Targets.Length != 1 ||
            model.Context is not null || HasModal || model.State.Interaction.IsAvailable) return;
        if (selection.Targets[0] is not TargetRef.Visual visual || selection.View.Context is not ProcessScopePresentationContext process ||
            model.Session.Documents.Capture().Value is not { HasValue: true } capture || !SameDocument(selection.View.Document, capture.Value.Guard)) return;
        var document = capture.Value.Document;
        var connector = visual.OwnerKind == SemanticOwnerKind.Relationship;
        var part = model.State.Selection.Value.Value.ActualPart;
        if (!connector && !BpmnSmartNextCatalog.SupportsElementActions(document, visual.OwnerId)) return;
        var anchor = await model.Session.Viewport.GetAnchorAsync(SmartAnchor(visual, part), selection.View, _lifetime.Token);
        if (!anchor.Value.HasValue || anchor.Value.Value.IsClipped) return;
        var context = await model.OpenSelectionActions(selection, anchor.Value.Value.Geometry);
        if (context is null || !context.Targets.SequenceEqual(selection.Targets) || model.Actions is not { } catalog ||
            !SameDocument(selection.View.Document, context.Captured.Document)) return;
        _smartAnchor = anchor.Value.Value;
        _quickContext = context;
        _smartChild = null;
        if (!connector && document.SemanticModel.TryGetElement(visual.OwnerId, out var owner) &&
            _scopeActions!.TryGetRegistration(owner!.TypeId, out var navigation) &&
            navigation.Contribution.TryResolveTargetScope(document, owner, out var child)) _smartChild = child;
        // The BPMN catalogue supplies the ordered concrete item families. Only issued actions can run.
        var candidates = connector ? [] : BpmnSmartNextCatalog.GetCandidates(document, visual.OwnerId, process.ScopeId);
        _successorRows = SuccessorRows(candidates, catalog);
    }
    internal static AnchorRequest SmartAnchor(TargetRef.Visual visual, PresentationPartRef? part) =>
        visual.OwnerKind != SemanticOwnerKind.Relationship ? new(visual, AnchorPreference.Body) :
        part is null ? new(visual, AnchorPreference.RouteMidpoint) : new(visual, AnchorPreference.ActualHit, part);
    internal static ImmutableArray<(string Label, ImmutableArray<ActionDescriptor> Actions)> SuccessorRows(
        ImmutableArray<Inceptus.DiagramEngine.Contracts.Toolbox.ToolboxItemDefinition> candidates, ActionCatalog catalog) =>
        [.. candidates.Join(catalog.Actions.Where(a => a.Key.ActionId == "bpmn:smart-next" && a.Visible && a.Available),
                item => item.ItemId.Value, a => a.Key.VariantKey, (item, action) => (item.GroupId, Action: action))
            .GroupBy(pair => pair.GroupId).Select(group => (GroupLabel(group.Key.Value), group.Select(pair => pair.Action).ToImmutableArray()))];
    private async Task OpenSmartChild(DocumentScopeId scope, ViewGuard view)
    {
        if (!_smartMenu || _smartChild != scope || _quickContext is not { } context) return;
        var model = _model!;
        var checkedContext = await model.Session.Contexts.ValidateAsync(context.Token, ContextUse.SelectionDependentApplicationAction, _lifetime.Token);
        if (!ReferenceEquals(model.Context, context)) return;
        await model.Dismiss();
        if (!checkedContext.Value.HasValue) { model.Report(checkedContext); return; }
        model.Report(await model.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(scope), view, _lifetime.Token));
    }
    private async Task RunToolbarAction(string id)
    {
        if (_model?.State.Guards.Selection.Value is { HasValue: true } selection && _model.State.Guards.Geometry.Value is { HasValue: true } geometry)
            await QueryToolbar(selection.Value, geometry.Value, id);
    }
    private async Task QueryToolbar(SelectionGuard selection, GeometryGuard geometry, string? invoke)
    {
        var model = _model!;
        var view = selection.View;
        foreach (var background in new[] { false, true })
        {
            var ids = ToolbarActions.Where(item => (item.Id == "bpmn:auto-arrange") == background && (invoke is null || item.Id == invoke)).Select(item => item.Id).ToImmutableArray();
            if (ids.IsEmpty || !background && selection.Targets.IsEmpty) continue;
            var resolved = await model.Session.Contexts.ResolveAsync(new ContextRequest.Exact(background ? [new TargetRef.Background(view)] : selection.Targets,
                view.Document, ContextUse.NativeActions, view, selection, geometry), _lifetime.Token);
            if (!resolved.Value.HasValue) continue;
            var token = resolved.Value.Value.Token;
            try
            {
                var catalog = await model.Session.Actions.GetAsync(token, new(ActionIds: ids), _lifetime.Token);
                if (!catalog.Value.HasValue) continue;
                foreach (var action in catalog.Value.Value.Actions.Where(a => a.Available && a.Visible && ids.Contains(a.Key.ActionId)))
                    if (invoke is null) _availableTools.Add(action.Key.ActionId);
                    else if (action.Token is { } actionToken) model.Report(await model.Session.Actions.InvokeAsync(actionToken, ActionArguments.Empty, _lifetime.Token));
            }
            finally { await model.Session.Contexts.ReleaseAsync(token); }
        }
    }
}
