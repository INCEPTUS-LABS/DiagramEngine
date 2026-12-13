using System.Collections.Immutable;
using System.Reflection;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.UnitTests.Runtime.Documents;
using Inceptus.DiagramEngine.Blazor.Composition;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.UnitTests.Blazor;

public sealed class EditorStage5Tests
{
    [Theory]
    [InlineData("diagram:smart-edit")]
    [InlineData("diagram:align-horizontal")]
    [InlineData("diagram:zoom-in")]
    [InlineData("diagram:properties")]
    public void SharedArtworkIsDecorativeFixedSvg(string key)
    {
        Assert.True(Inceptus.DiagramEngine.Blazor.DiagramEditorIcons.TryGetSvg(key, out var svg));
        var root = System.Xml.Linq.XElement.Parse(svg);
        Assert.Equal("svg", root.Name.LocalName);
        Assert.Equal("true", root.Attribute("aria-hidden")?.Value);
        Assert.Contains("currentColor", svg, StringComparison.Ordinal);
        Assert.False(Inceptus.DiagramEngine.Blazor.DiagramEditorIcons.TryGetSvg(key + "<unknown>", out var missing));
        Assert.Empty(missing);
    }

    [Theory]
    [InlineData(DemoWorkspaceMode.Editable)]
    [InlineData(DemoWorkspaceMode.ReadOnly)]
    [InlineData(DemoWorkspaceMode.Simulation)]
    public async Task OnlyEditableCompositionProvidesPointerPlacementSources(DemoWorkspaceMode mode)
    {
        using var services = new ServiceCollection().AddLogging().AddDiagramEngine(new()).AddDiagramCanvas()
            .AddSingleton<IDiagramSessionFactory, PreparedFactory>()
            .AddSingleton<NavigationManager, TestNavigation>()
            .AddSingleton<IJSRuntime, NoBrowser>().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, NullLoggerFactory.Instance);
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var rendered = await renderer.RenderComponentAsync<Editor>(ParameterView.FromDictionary(
                new Dictionary<string, object?> { [nameof(Editor.Mode)] = mode }));
            return rendered.ToHtmlString();
        });
        Assert.Contains("Workspace mode", html, StringComparison.Ordinal);
        Assert.DoesNotContain("draggable=\"true\"", html, StringComparison.Ordinal);
        Assert.Equal(mode == DemoWorkspaceMode.Editable, html.Contains("data-placement=\"bpmn:toolbox:start-event\"", StringComparison.Ordinal));
        Assert.Equal(mode == DemoWorkspaceMode.Simulation, html.Contains("Simulation examples", StringComparison.Ordinal));
    }
    private sealed class TestNavigation : NavigationManager
    {
        public TestNavigation() => Initialize("https://example.test/", "https://example.test/editor");
    }
    private sealed class PreparedFactory : IDiagramSessionFactory
    {
        public async ValueTask<Operation<IDiagramSession>> CreateAsync(DiagramSessionOptions options, CancellationToken cancellationToken = default)
        {
            var created = await new DiagramSessionFactory().CreateAsync(options, cancellationToken);
            var session = created.Value.Value;
            await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(new Canvas2D.DiagramSessionStage4Tests.Surface(), cancellationToken);
            await session.Documents.CreateAsync(new("sample:12", ActionArguments.Empty, new()),
                new DocumentInstallationExpectation.Empty(session.CaptureState().Guards.Session.Value.Value), cancellationToken);
            await session.WaitForIdleAsync(new(session.CaptureState().Guards.Document.Value.Value.AttachmentId,
                Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame), cancellationToken);
            return created;
        }
    }
    private sealed class NoBrowser : IJSRuntime
    {
        public ValueTask<T> InvokeAsync<T>(string identifier, object?[]? args) => throw new InvalidOperationException("Static markup does not use browser resources.");
        public ValueTask<T> InvokeAsync<T>(string identifier, CancellationToken cancellationToken, object?[]? args) => InvokeAsync<T>(identifier, args);
    }
    private static TargetRef.Visual Target(EditorModel model)
    {
        var visual = model.Session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates.OrderBy(v => v.Position.X).ThenBy(v => v.Position.Y).First();
        return new(visual.Id, visual.SemanticElementId, SemanticOwnerKind.Element);
    }
    private static string Name(EditorModel model) => model.Session.Documents.Capture().Value.Value.Document.SemanticModel.Elements.Single(e => e.Id == Target(model).OwnerId).Properties[BpmnSemanticProperties.Name].TextValue;
    private static async Task<EditorModel> Create(NativeAccessMode access = NativeAccessMode.Editable)
    {
        var session = (await new DiagramSessionFactory().CreateAsync(new(access, CanvasSurfaceTemplates.Contributions(), new()))).Value.Value;
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(new Canvas2D.DiagramSessionStage4Tests.Surface());
        var model = new EditorModel(session);
        await model.Create("sample:12");
        Assert.True(model.Document is not null, model.Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.WaitForIdleAsync(new(model.Document!.AttachmentId, Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame))).Status);
        return model;
    }
    private static async Task<ContextSnapshot> Context(EditorModel model) =>
        (await model.Session.Contexts.ResolveAsync(new ContextRequest.Exact([Target(model)], model.Document!))).Value.Value;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SmartPropertiesCloseReissuesActionsForTheSelectedElement(bool apply)
    {
        await using var model = await Create();
        await using var editor = new Editor();
        // Drive the host's handlers with a real managed session and the existing fake surface.
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(Editor).GetField("_model", members)!.SetValue(editor, model);
        typeof(Editor).GetField("_scopeActions", members)!.SetValue(editor, CanvasSurfaceTemplates.Contributions().Navigation);
        Task HostAction(string name, params object[] arguments) =>
            (Task)typeof(Editor).GetMethod(name, members)!.Invoke(editor, arguments)!;

        var target = Target(model);
        await model.Session.Selection.SetAsync(new(SelectionMode.Replace, [target]), model.View!);
        var idle = new IdleRequest(model.Document!.AttachmentId, Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame);
        await model.Session.WaitForIdleAsync(idle);
        await HostAction("RefreshActions");
        var previous = Assert.IsType<ContextSnapshot>(model.Context);
        var properties = model.Actions!.Actions.Single(a => a.Key.ActionId == "bpmn:properties");
        await HostAction("InvokeAction", properties);
        var draft = Assert.IsType<EditorDraft>(model.Draft);
        Assert.Null(model.Context);
        Assert.False((await model.Session.Contexts.ValidateAsync(previous.Token, ContextUse.InspectSemantic)).Value.HasValue);

        if (apply)
        {
            draft.Values["name"] = "Reviewed task";
            await HostAction("ApplyElementForm", draft);
            await model.Session.WaitForIdleAsync(idle);
            await HostAction("RefreshActions");
            Assert.Equal("Reviewed task", Name(model));
        }
        else await HostAction("CloseDraft");

        Assert.Null(model.Draft);
        var restored = Assert.IsType<ContextSnapshot>(model.Context);
        Assert.NotEqual(previous.Token, restored.Token);
        Assert.Equal(model.Document, restored.Captured.Document);
        Assert.Equal(target, Assert.Single(restored.Targets));
        Assert.Contains(model.Actions!.Actions, action => action.Key.ActionId == "bpmn:smart-next" && action.Token is not null);
        Assert.Equal(apply ? 1 : 0, model.State.History.EntryCount);

        await HostAction("DismissMenu");
        await HostAction("RefreshActions");
        Assert.Null(model.Context);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NativeProcessCreationNavigatesThroughTheSamePublicSession(bool deferDelivery)
    {
        await using var model = await Create();
        var deferred = new DeferredDispatch();
        if (deferDelivery)
        {
            // Reuse the Runtime scheduling seam without adding production instrumentation.
            var engine = DiagramSessionFactory.Resolve(model.Session);
            var document = (Document)typeof(EditingSession).GetField("_document", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(engine)!;
            var coordinator = typeof(Document).GetField("_executionCoordinator", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(document)!;
            coordinator.GetType().GetField("_dispatchScheduler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.SetValue(coordinator, deferred);
        }
        await model.OpenBackgroundActions();
        var action = model.Actions!.Actions.Single(a => a.Key.ActionId == "bpmn:background-action/add-process");
        var invocation = model.Session.Actions.InvokeAsync(action.Token!, ActionArguments.Empty).AsTask();
        if (deferDelivery)
        {
            var deliver = await deferred.Scheduled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            try
            {
                Assert.False(invocation.IsCompleted);
                Assert.Single(model.Session.Documents.Capture().Value.Value.Document.SemanticModel.NestedScopes);
                Assert.Equal(1, model.State.History.EntryCount);
            }
            finally { deliver(); }
        }
        var result = await invocation.WaitAsync(TimeSpan.FromSeconds(5));
        var outcome = Assert.IsType<ActionOutcome.Committed>(result.Value.Value);
        Assert.True(outcome.Completion!.Status == ActionCompletionStatus.Applied,
            outcome.Completion.Status + ": " + string.Join("; ", outcome.Completion.Diagnostics.Select(d => d.Code + " " + d.Message)));
        var scope = Assert.Single(model.Session.Documents.Capture().Value.Value.Document.SemanticModel.NestedScopes);
        Assert.Equal(new Inceptus.DiagramEngine.Contracts.Presentation.ProcessScopePresentationContext(scope.Id), model.View!.Context);
        Assert.Equal(2, model.State.History.EntryCount);
    }
    private sealed class DeferredDispatch : IDocumentDispatchScheduler
    {
        internal TaskCompletionSource<Action> Scheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool TrySchedule(Action callback) => Scheduled.TrySetResult(callback);
    }

    [Fact]
    public async Task SelectionSmartMenuBindsIssuedGeometryWithoutInventingAnActualHit()
    {
        await using var model = await Create();
        await model.Session.Selection.SetAsync(new(SelectionMode.Replace, [Target(model)]), model.View!);
        await model.Session.WaitForIdleAsync(new(model.Document!.AttachmentId, Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame));
        await model.OpenSelectionActions();
        Assert.Null(model.Context!.ActualPart);
        Assert.NotNull(model.Context.Captured.Geometry);
        Assert.Contains(model.Actions!.Actions, action => action.Key.ActionId == "bpmn:smart-next" && action.Available && action.Token is not null);
        var document = model.Session.Documents.Capture().Value.Value.Document;
        var target = Target(model);
        var candidates = Inceptus.DiagramEngine.Bpmn.Commands.BpmnSmartNextCatalog.GetCandidates(document, target.OwnerId, document.SemanticModel.GetScope(target.OwnerId).Id);
        var rows = Editor.SuccessorRows(candidates, model.Actions);
        Assert.Equal(["Events", "Activities", "Gateways"], rows.Select(r => r.Label));
        Assert.Equal(candidates.Select(c => c.ItemId.Value), rows.SelectMany(r => r.Actions).Select(a => a.Key.VariantKey));
        Assert.All(rows.SelectMany(r => r.Actions), a => Assert.Contains(model.Actions.Actions, original => ReferenceEquals(original, a)));
        Assert.Equal(AnchorPreference.Body, Editor.SmartAnchor(target, null).Preference);
        var next = rows.SelectMany(r => r.Actions).Single(a => a.Key.VariantKey == "bpmn:toolbox:task");
        Assert.IsType<ActionOutcome.Committed>(await model.Invoke(next, ActionArguments.Empty));
        await model.Session.WaitForIdleAsync(new(model.Document!.AttachmentId, Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame));
        var updated = model.Session.Documents.Capture().Value.Value.Document;
        var edge = updated.VisualModel.VisualStates.Single(v => updated.SemanticModel.TryGetRelationship(v.SemanticElementId, out _));
        var connector = new TargetRef.Visual(edge.Id, edge.SemanticElementId, SemanticOwnerKind.Relationship);
        var request = Editor.SmartAnchor(connector, null);
        Assert.Equal(AnchorPreference.RouteMidpoint, request.Preference);
        Assert.True((await model.Session.Viewport.GetAnchorAsync(request, model.View!)).Value.HasValue);
    }

    [Fact]
    public async Task RepresentativeGatewaySmartEndEventRespectsRoutingAndHistory()
    {
        await using var model = await Create();
        await model.Create("sample:representative");
        await model.Session.WaitForIdleAsync(new(model.Document!.AttachmentId, Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame));
        var document = model.Session.Documents.Capture().Value.Value.Document;
        var gateway = document.SemanticModel.Elements.Single(e => e.Properties.TryGetValue(BpmnSemanticProperties.Code, out var code) && code.TextValue == "GATE1");
        var visual = document.VisualModel.VisualStates.Single(v => v.SemanticElementId == gateway.Id);
        var target = new TargetRef.Visual(visual.Id, gateway.Id, SemanticOwnerKind.Element);
        var originalFlows = document.SemanticModel.Relationships.Where(r => r.SourceId == gateway.Id || r.TargetId == gateway.Id)
            .Select(r => document.VisualModel.VisualStates.Single(v => v.SemanticElementId == r.Id)).ToArray();
        Assert.NotEmpty(originalFlows);
        await model.Session.Selection.SetAsync(new(SelectionMode.Replace, [target]), model.View!);
        await model.Session.WaitForIdleAsync(new(model.Document!.AttachmentId, Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame));
        await model.OpenSelectionActions();
        var next = model.Actions!.Actions.Single(a => a.Key.VariantKey == "bpmn:toolbox:end-event");
        var outcome = await model.Invoke(next, ActionArguments.Empty);
        Assert.True(outcome is ActionOutcome.Committed { Completion.Status: ActionCompletionStatus.Applied }, model.Status);
        var updated = model.Session.Documents.Capture().Value.Value.Document;
        var created = updated.SemanticModel.Elements.Single(e => !document.SemanticModel.TryGetElement(e.Id, out _));
        Assert.Equal(BpmnSemanticTypes.EndEvent, created.TypeId);
        var flow = updated.SemanticModel.Relationships.Single(r => !document.SemanticModel.TryGetRelationship(r.Id, out _));
        Assert.Equal(gateway.Id, flow.SourceId);
        Assert.Equal(created.Id, flow.TargetId);
        var newConnector = updated.VisualModel.VisualStates.Single(v => v.SemanticElementId == flow.Id);
        Assert.NotNull(newConnector.SourceAnchorId);
        Assert.NotNull(newConnector.TargetAnchorId);
        foreach (var original in originalFlows)
        {
            var preserved = updated.VisualModel.VisualStates.Single(v => v.Id == original.Id);
            Assert.Null(preserved.SourceAnchorId);
            Assert.Null(preserved.TargetAnchorId);
        }
        Assert.Equal(1, model.State.History.EntryCount);
        var autoPoints = Inceptus.DiagramEngine.Bpmn.Arrangement.BpmnAutoPointsPlanner.Plan(updated, visual.Id);
        Assert.All(autoPoints.ChangedVisualStateIds, id => Assert.Equal(visual.Id, id));
        await model.History(undo: true);
        Assert.StartsWith("Succeeded", model.Status, StringComparison.Ordinal);
        var restored = model.Session.Documents.Capture().Value.Value.Document;
        Assert.Equal(document.SemanticModel.Relationships.Select(r => (r.Id, r.SourceId, r.TargetId)),
            restored.SemanticModel.Relationships.Select(r => (r.Id, r.SourceId, r.TargetId)));
        Assert.Equal(document.SemanticModel.Elements.Select(e => e.Id), restored.SemanticModel.Elements.Select(e => e.Id));
    }

    [Fact]
    public async Task MenuDismissalPreservesIndependentPropertyDraftAndItsExactTarget()
    {
        await using var model = await Create();
        await model.OpenContext(await Context(model));
        var properties = model.Actions!.Actions.Single(a => a.Key.ActionId == "bpmn:properties");
        await model.Invoke(properties, ActionArguments.Empty);
        Assert.Null(model.Context);
        var draft = Assert.IsType<EditorDraft>(model.Draft);
        var original = Name(model);
        draft.Values["name"] = "Edited outside engine";
        var patch = draft.Patch(draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "name"));
        await model.Apply(patch!, validateOnly: true);
        Assert.Equal(original, Name(model));
        await model.Apply(patch!);
        Assert.True(model.Draft is null, model.Status);
        Assert.Equal("Edited outside engine", Name(model));
        Assert.Equal(1, model.State.History.EntryCount);
    }

    [Fact]
    public async Task LabelActionRequestsOnlyTheCapturedNameAndPropertiesDefersTypeUntilApply()
    {
        await using var model = await Create();
        var target = Target(model);
        var opened = new TaskCompletionSource<EditorDraft>(TaskCreationOptions.RunContinuationsAsynchronously);
        model.Changed = () =>
        {
            if (model.Draft is { } draft) opened.TrySetResult(draft);
            return Task.CompletedTask;
        };
        model.Start();
        await model.OpenContext(await Context(model));
        await model.Invoke(model.Actions!.Actions.Single(a => a.Key.ActionId == "bpmn:edit-label"), ActionArguments.Empty);
        var label = await opened.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(label.IsLabelEdit);
        Assert.Equal(target, Assert.IsType<PropertyTarget.Native>(label.Sheet.Target).Target);
        Assert.Equal(Name(model), label.Values["name"]);
        label.Values["name"] = "New label";
        await model.Apply(label.ElementPatch()!);
        Assert.Equal("New label", Name(model));
        await model.Inspect(new PropertyTarget.Native(target), model.Document!);
        var properties = model.Draft!;
        Assert.False(properties.IsLabelEdit);
        var original = properties.SelectedType;
        Assert.NotNull(original);
        properties.SelectedType = properties.Sheet.AllowedTypes.First(t => t.Value != original).Value;
        properties.Values["name"] = "Conflicting changes";
        Assert.Null(properties.ElementPatch());
        Assert.NotNull(properties.Error);
        properties.Values["name"] = "New label";
        Assert.Equal(properties.SelectedType, properties.ElementPatch()!.Type!.Value);
        model.CloseDraft();
        Assert.Equal(1, model.State.History.EntryCount);
        await model.Inspect(new PropertyTarget.Native(target), model.Document!);
        Assert.Equal(original, model.Draft!.SelectedType);
    }

    [Fact]
    public async Task InvalidAppearanceShowsNativeReasonAndRetainsDraftWithoutAnEdit()
    {
        await using var model = await Create();
        var guard = model.Document!;
        await model.Inspect(new PropertyTarget.Document(), guard);
        var draft = model.Draft!;
        var field = draft.Sheet.Fields.First(f => f.Id.StartsWith("bpmn:appearance.white.", StringComparison.Ordinal));
        draft.Values[field.Id] = "bogus";
        await model.Apply(draft.Patch(draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "appearance"))!, validateOnly: true);
        Assert.Contains("BPMN.APPEARANCE.INVALID", model.Status, StringComparison.Ordinal);
        Assert.Same(draft, model.Draft);
        Assert.Equal(guard, model.Document);
        Assert.Equal(0, model.State.History.EntryCount);
    }

    [Fact]
    public async Task SettingsDraftCancelsAndAppliesGridPreferencesWithoutDocumentChanges()
    {
        await using var model = await Create();
        await using var editor = new Editor();
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        typeof(Editor).GetField("_model", members)!.SetValue(editor, model);
        var field = typeof(Editor).GetField("_settingsDraft", members)!;
        Task HostAction(string name, params object[] arguments) =>
            (Task)typeof(Editor).GetMethod(name, members)!.Invoke(editor, arguments)!;

        var before = model.State.Preferences.Grid;
        var document = NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document);
        async Task<object> Open(string distance)
        {
            await HostAction("OpenSettings");
            var draft = field.GetValue(editor)!;
            var type = draft.GetType();
            type.GetProperty("ShowGrid", members)!.SetValue(draft, false);
            type.GetProperty("SnapToGrid", members)!.SetValue(draft, false);
            type.GetProperty("Distance", members)!.SetValue(draft, distance);
            return draft;
        }

        await HostAction("ApplySettings", await Open("0"));
        Assert.NotNull(field.GetValue(editor));
        Assert.Equal(before, model.State.Preferences.Grid);
        await HostAction("CloseSettings");
        await Open("37.5");
        await HostAction("CloseSettings");
        Assert.Null(field.GetValue(editor));
        Assert.Equal(before, model.State.Preferences.Grid);

        await HostAction("ApplySettings", await Open("37.5"));
        Assert.Null(field.GetValue(editor));
        Assert.Equal(before with { ShowGrid = false, SnapToGrid = false, PointDistance = 37.5 }, model.State.Preferences.Grid);
        Assert.Equal(document.ToArray(), NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document).ToArray());
        Assert.Equal(0, model.State.History.EntryCount);

        var stale = await Open("60");
        await model.Create("sample:12");
        await HostAction("ApplySettings", stale);
        Assert.Same(stale, field.GetValue(editor));
        Assert.True((bool)stale.GetType().GetProperty("ApplyFailed", members)!.GetValue(stale)!);
        Assert.Equal(37.5, model.State.Preferences.Grid.PointDistance);
    }

    [Fact]
    public async Task EditColoursValidatesAnIsolatedDraftAndUsesOneDocumentPropertiesCommit()
    {
        await using var model = await Create();
        await using var editor = new Editor();
        const BindingFlags members = BindingFlags.Instance | BindingFlags.NonPublic;
        var profiles = CanvasSurfaceTemplates.Contributions().Profiles.Definitions;
        typeof(Editor).GetField("_model", members)!.SetValue(editor, model);
        typeof(Editor).GetField("_profiles", members)!.SetValue(editor, profiles);
        object? HostAction(string name, params object[] arguments) =>
            typeof(Editor).GetMethod(name, members)!.Invoke(editor, arguments);

        var guard = model.Document!;
        await model.Inspect(new PropertyTarget.Document(), guard);
        var parent = model.Draft!;
        HostAction("PrepareDocumentForm", parent);
        var mixedBackground = BpmnAppearanceSettings.Key(BpmnAppearanceSettings.Mixed, "start-event", "background");
        var whiteBackground = BpmnAppearanceSettings.Key(BpmnAppearanceSettings.White, "start-event", "background");
        var scheme = BpmnAppearanceSettings.SchemeKey;

        object Open()
        {
            HostAction("OpenColours", parent);
            return typeof(Editor).GetField("_colourDraft", members)!.GetValue(editor)!;
        }
        static Dictionary<string, string> Colours(object draft) =>
            (Dictionary<string, string>)draft.GetType().GetProperty("Values", members)!.GetValue(draft)!;

        var child = Open();
        Colours(child)[whiteBackground] = "#112233";
        HostAction("CloseColours", child);
        Assert.Empty(parent.Values[whiteBackground]);

        child = Open();
        var values = Colours(child);
        values[scheme] = BpmnAppearanceSettings.Mixed;
        values[mixedBackground] = "invalid";
        await (Task)HostAction("UseColours", child)!;
        Assert.Contains("BPMN.APPEARANCE.INVALID",
            (string)child.GetType().GetProperty("Error", members)!.GetValue(child)!, StringComparison.Ordinal);
        Assert.Equal(BpmnAppearanceSettings.White, parent.Values[scheme]);
        Assert.Equal(guard, model.Document);

        values[mixedBackground] = "#112233";
        await (Task)HostAction("UseColours", child)!;
        Assert.Equal(BpmnAppearanceSettings.Mixed, parent.Values[scheme]);
        Assert.Equal("#112233", parent.Values[mixedBackground]);
        Assert.Equal(guard, model.Document);
        Assert.Equal(0, model.State.History.EntryCount);

        var profile = profiles[0].Id;
        var availability = (Dictionary<Inceptus.DiagramEngine.Contracts.Primitives.ModelProfileId, bool>)
            typeof(Editor).GetField("_availability", members)!.GetValue(editor)!;
        availability[profile] = true;
        await (Task)HostAction("ApplyDocumentForm")!;
        Assert.Null(model.Draft);
        var document = model.Session.Documents.Capture().Value.Value.Document;
        Assert.Equal("#112233", BpmnAppearanceSettings.Resolve(document.Metadata).Colours["start-event"].Background);
        Assert.True(document.SemanticModel.ModelProfiles.IsAvailable(profile));
        Assert.Equal(1, model.State.History.EntryCount);
        await model.History(undo: true);
        var restored = model.Session.Documents.Capture().Value.Value.Document;
        Assert.Equal(BpmnAppearanceSettings.White, BpmnAppearanceSettings.Resolve(restored.Metadata).Scheme);
        Assert.False(restored.SemanticModel.ModelProfiles.IsAvailable(profile));
    }

    [Fact]
    public async Task PropertyDraftRejectsInvalidNumbersAndKeepsIndependentPatchGroups()
    {
        await using var model = await Create();
        await model.Inspect(new PropertyTarget.Native(Target(model), model.State.Guards.Geometry.Value.Value), model.Document!);
        var draft = model.Draft!;
        draft.Values["element-number"] = "not an integer";
        Assert.Null(draft.Patch(draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "element-number")));
        Assert.NotNull(draft.Error);
        draft.Values["name"] = "Only this patch";
        var patch = draft.Patch(draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "name"));
        Assert.Null(draft.Error);
        Assert.Equal("name", Assert.Single(patch!.Fields).Key);
        await model.Apply(patch);
        Assert.Equal("Only this patch", Name(model));
        Assert.Equal(1, model.State.History.EntryCount);
    }

    [Fact]
    public async Task StaleDraftRetainsTextAndCannotOverwriteNewerNativeEdit()
    {
        await using var model = await Create();
        await model.Inspect(new PropertyTarget.Native(Target(model)), model.Document!);
        var draft = model.Draft!;
        draft.Values["name"] = "Stale draft";
        var patch = draft.Patch(draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "name"));
        var intervening = await model.Session.Editing.ApplyAsync(new EditIntent.SetLabelText(Target(model), "Newer edit"), new EditGuard.Document(model.Document!));
        Assert.True(intervening.Status == OperationStatus.Succeeded, string.Join(";", intervening.Diagnostics.Select(d => d.Code + ":" + d.Message)));
        await model.Apply(patch!);
        Assert.Same(draft, model.Draft);
        Assert.Equal("Stale draft", draft.Values["name"]);
        Assert.StartsWith("Stale", model.Status, StringComparison.Ordinal);
        Assert.Equal("Newer edit", Name(model));
    }

    [Theory]
    [InlineData(NativeAccessMode.Editable)]
    [InlineData(NativeAccessMode.ReadOnly)]
    public async Task ApplicationInspectionOutlivesMenuAndNeverChangesNativeBytes(NativeAccessMode access)
    {
        await using var model = await Create(access);
        var before = NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document);
        var context = await Context(model);
        await model.OpenContext(context);
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = model.Application.InspectAsync(context.Captured, _ => pending.Task);
        await model.Dismiss();
        pending.SetResult("Original target result");
        Assert.True(await operation);
        Assert.Equal("Original target result", model.Application.Result);
        model.Application.Note = "Application-only configuration note";
        Assert.True(await model.Application.SaveNoteAsync());
        Assert.Equal(before.ToArray(), NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document).ToArray());
        Assert.Equal(0, model.State.History.EntryCount);
    }

    [Theory]
    [InlineData("policy")]
    [InlineData("dismiss")]
    [InlineData("replace")]
    [InlineData("dispose")]
    public async Task LateApplicationResultCannotInstallAfterRetirement(string reason)
    {
        await using var model = await Create();
        var context = await Context(model);
        var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var operation = model.Application.InspectAsync(context.Captured, _ => pending.Task); // Deliberately ignores cancellation.
        Assert.True(model.Application.IsPending);
        switch (reason)
        {
            case "policy": model.Application.ChangePolicy(); break;
            case "dismiss": model.Application.Cancel(); break;
            case "dispose": model.Application.Dispose(); break;
            case "replace":
                var prepared = (await new NativeDocumentService().PrepareAsync(model.Session.Documents.Capture().Value.Value.Document, new())).Value.Value;
                await model.Session.Documents.ReplaceAsync(prepared, new(model.ExpectedInstallation, new()));
                break;
        }
        pending.SetResult("Retired result");
        Assert.False(await operation);
        Assert.Null(model.Application.Result);
        Assert.False(model.Application.IsPending);
    }

    [Fact]
    public async Task ApplicationFailureIsIsolatedAndRetiredFailureCannotReplaceNewerResult()
    {
        await using var model = await Create();
        var context = await Context(model);
        var before = NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document);
        Assert.False(await model.Application.InspectAsync(context.Captured, _ => Task.FromException<string>(new IOException("external failure"))));
        Assert.NotNull(model.Application.Error);
        var old = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var retired = model.Application.InspectAsync(context.Captured, _ => old.Task);
        Assert.True(await model.Application.InspectAsync(context.Captured, _ => Task.FromResult("Current result")));
        old.SetException(new IOException("late external failure"));
        Assert.False(await retired);
        Assert.Null(model.Application.Error);
        Assert.Equal("Current result", model.Application.Result);
        Assert.Equal(before.ToArray(), NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document).ToArray());
    }

    [Fact]
    public async Task ReadOnlyDraftHasNoNativeWriteTokenAndSettingsAreTransient()
    {
        await using var model = await Create(NativeAccessMode.ReadOnly);
        await model.Inspect(new PropertyTarget.Native(Target(model)), model.Document!);
        Assert.Null(model.Draft!.Sheet.Edit);
        Assert.Equal(BpmnSemanticTypes.Task, model.Draft.OriginalType);
        Assert.Empty(model.Draft.Sheet.AllowedTypes);
        var before = NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document);
        var result = await model.Session.Presentation.SetPreferencesAsync(new(new() { ShowGrid = false, SnapToGrid = false, PointDistance = 25 }), model.View!);
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        await model.Inspect(new PropertyTarget.Document(), model.Document!);
        var fields = model.Draft!.Sheet.Fields;
        Assert.Equal(fields.Length, fields.Select(field => field.Label).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(fields, field => field.Label == "white task background");
        Assert.Contains(fields, field => field.Label == "mixed task background");
        Assert.Equal(before.ToArray(), NativeDocumentSerializer.Export(model.Session.Documents.Capture().Value.Value.Document).ToArray());
    }

    [Fact]
    public async Task RepeatedHostDisposalTerminatesObservationAndReleasesOwnedDraftsMenusAndWork()
    {
        for (var index = 0; index < 20; index++)
        {
            var model = await Create();
            model.Start();
            await model.OpenContext(await Context(model));
            await model.Inspect(new PropertyTarget.Native(Target(model)), model.Document!);
            var draft = model.Draft!.Sheet.Edit!;
            var context = model.Context!.Token;
            var pending = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            var work = model.Application.InspectAsync(model.Context.Captured, _ => pending.Task);
            await model.DisposeAsync();
            Assert.False(await work.WaitAsync(TimeSpan.FromSeconds(5)));
            pending.SetResult("Retired after disposal");
            Assert.False(model.IsWatching);
            Assert.False(model.Application.IsPending);
            Assert.Null(model.Context);
            Assert.Null(model.Actions);
            Assert.Null(model.Draft);
            Assert.Equal(DiagramLifecycle.Disposed, model.State.Lifecycle);
            Assert.False((await model.Session.Contexts.ValidateAsync(context, ContextUse.InspectSemantic)).Value.HasValue);
            Assert.False((await model.Session.Properties.ApplyAsync(draft, new(ImmutableDictionary<string, PropertyValue>.Empty))).Value.HasValue);
        }
    }
}
