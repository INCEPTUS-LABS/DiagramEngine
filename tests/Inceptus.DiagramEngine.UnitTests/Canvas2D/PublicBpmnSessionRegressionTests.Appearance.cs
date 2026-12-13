using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Demo.Publishing;
using Inceptus.DiagramEngine.Contracts.Publishing;
using System.Text;
using System.Text.Json;
using System.Reflection;
using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(2)]
    [InlineData(9)]
    public async Task FutureAppearanceVersionIsReadOnlyAndCannotBeOverwritten(long version)
    {
        var seed = A24Snapshot();
        var metadata = new DocumentMetadataSnapshot(seed.DocumentId, seed.Revision, extensionProperties:
            [new(BpmnAppearanceSettings.VersionKey, PropertyValue.FromInteger(version)),
             new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed"))]);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(seed.SemanticModel, seed.VisualModel, metadata));
        var before = fixture.Snapshot;
        var form = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Document(), fixture.Guard)).Value.Value;
        Assert.All(form.Fields.Where(field => field.Id.StartsWith("bpmn:appearance", StringComparison.Ordinal)), field => Assert.True(field.ReadOnly));
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty
            .Add(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("white")));
        Assert.False((await fixture.Session.Properties.ApplyAsync(form.Edit!, patch)).Commit.HasValue);
        fixture.Session.Properties.Release(form.Edit!);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal("white", BpmnAppearanceSettings.Resolve(fixture.Snapshot.Metadata).Scheme);
    }

    [Fact]
    public async Task AppearanceDefaultBackgroundRemovalPreservesUnknownMetadataAndOtherScheme()
    {
        var seed = A24Snapshot();
        var key = BpmnAppearanceSettings.Key("white", "participant-header", "background");
        var mixed = BpmnAppearanceSettings.Key("mixed", "task", "text");
        var metadata = new DocumentMetadataSnapshot(seed.DocumentId, seed.Revision, extensionProperties:
            [new(key, PropertyValue.FromText("invalid")), new(mixed, PropertyValue.FromText("#445566")),
             new("bpmn:appearance.future", PropertyValue.FromText("raw")),
             new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("future"))]);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(seed.SemanticModel, seed.VisualModel, metadata));
        var form = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Document(), fixture.Guard)).Value.Value;
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty.Add(key, PropertyValue.FromText(string.Empty)));
        Assert.True((await fixture.Session.Properties.ApplyAsync(form.Edit!, patch)).Commit.HasValue);
        fixture.Session.Properties.Release(form.Edit!);
        var after = fixture.Snapshot.Metadata.ExtensionProperties;
        Assert.False(after.ContainsKey(key));
        Assert.Equal("future", after[BpmnAppearanceSettings.SchemeKey].TextValue);
        Assert.Equal("#445566", after[mixed].TextValue);
        Assert.Equal("raw", after["bpmn:appearance.future"].TextValue);
        Assert.Null(BpmnAppearanceSettings.Resolve(fixture.Snapshot.Metadata).Colours["participant-header"].Background);
        await fixture.UndoAsync();
        Assert.Equal(metadata.ExtensionProperties, fixture.Snapshot.Metadata.ExtensionProperties);
        await fixture.RedoAsync();
        Assert.Equal(after, fixture.Snapshot.Metadata.ExtensionProperties);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AppearanceReplaySupersedesSceneBeforeItsCommittedEventIsDelivered(bool redo)
    {
        var timeout = TimeSpan.FromSeconds(10);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        var session = fixture.Session;
        var engine = DiagramSessionFactory.Resolve(session);
        var native = (Document)PrivateField(typeof(EditingSession), "_document").GetValue(engine)!;
        var coordinator = native.ExecutionCoordinator;
        var pipelineField = PrivateField(typeof(EditingSession), "_pipeline");
        var productionPipeline = pipelineField.GetValue(engine);
        var activeRuns = (Dictionary<long, Task<EditingSessionOperationResult>>)PrivateField(typeof(EditingSession), "_activeRuns").GetValue(engine)!;
        var sessionLock = PrivateField(typeof(EditingSession), "_sync").GetValue(engine)!;
        var expectedRevisionField = PrivateField(typeof(EditingSession), "_expectedEventRevision");
        var dispatchField = PrivateField(coordinator.GetType(), "_dispatchScheduler");
        var originalDispatch = dispatchField.GetValue(coordinator);
        var deferred = new DeferredAppearanceDispatch();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pipeline = new ControlledEditingSessionPipeline();
        pipeline.EnqueueScene(async (artifacts, visualModel, editor, _) =>
        {
            entered.SetResult();
            await finish.Task;
            return ControlledEditingSessionPipeline.Success(artifacts, visualModel, editor);
        });

        var initial = fixture.Snapshot;
        var apply = new SetBpmnDocumentAppearanceCommand(initial.DocumentId, initial.Revision,
            [new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed"))]);
        if (redo)
        {
            Assert.True((await fixture.ExecuteAsync(apply)).Commit.HasValue);
        }
        var expectedMetadata = fixture.Snapshot.Metadata.ExtensionProperties;
        var beforeFrame = session.CaptureState().SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value;
        pipelineField.SetValue(engine, pipeline);
        try
        {
            if (redo)
            {
                Assert.True((await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value)).Commit.HasValue);
            }
            else
            {
                Assert.True((await session.Commands.ExecuteAsync(apply, fixture.Guard)).Commit.HasValue);
            }

            await entered.Task.WaitAsync(timeout);
            await coordinator.WaitForDispatchIdleAsync().WaitAsync(timeout);
            Task<EditingSessionOperationResult> obsoleteRun;
            lock (sessionLock)
            {
                obsoleteRun = Assert.Single(activeRuns).Value;
            }
            var obsoleteRevision = fixture.Snapshot.Revision;
            dispatchField.SetValue(coordinator, deferred);
            var historyGuard = session.CaptureState().Guards.History.Value.Value;
            var replay = redo ? await session.History.RedoAsync(historyGuard) : await session.History.UndoAsync(historyGuard);
            Assert.Equal(OperationStatus.Succeeded, replay.Status);
            Assert.True(replay.Commit.HasValue);
            await deferred.Scheduled.Task.WaitAsync(timeout);

            var revision = obsoleteRevision.Increment();
            Assert.Equal(revision, fixture.Snapshot.Revision);
            Assert.Equal(expectedMetadata, fixture.Snapshot.Metadata.ExtensionProperties);
            finish.SetResult();
            var obsolete = await obsoleteRun.WaitAsync(timeout);
            Assert.Equal(EditingSessionOperationStatus.Superseded, obsolete.Status);
            var pending = session.CaptureState();
            Assert.Equal(DiagramRuntimeStatus.Rebuilding, pending.Runtime);
            Assert.Empty(pending.RuntimeDiagnostics);
            Assert.Null(fixture.State.CurrentScene);
            var pendingFrame = pending.SurfaceInfo.Value.Value.LastCompletedFrame.Value;
            if (pendingFrame.HasValue)
            {
                Assert.Same(beforeFrame, pendingFrame.Value);
            }
            Assert.False(pending.Guards.Geometry.IsAvailable);
            lock (sessionLock)
            {
                Assert.Equal(revision, (DocumentRevision)expectedRevisionField.GetValue(engine)!);
            }

            var idle = session.WaitForIdleAsync(new(fixture.Guard.AttachmentId, Timeout: timeout,
                Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame)).AsTask();
            Assert.False(idle.IsCompleted);
            pipelineField.SetValue(engine, productionPipeline);
            deferred.Deliver();
            var result = await idle;
            Assert.Equal(OperationStatus.Succeeded, result.Status);
            var frame = result.Value.Value.State.SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value;
            Assert.Equal(fixture.Guard.AttachmentId, frame.Document.AttachmentId);
            Assert.Equal(fixture.Guard.DocumentId, frame.Document.DocumentId);
            Assert.Equal(revision, frame.Document.Revision);
            Assert.Equal(revision, fixture.Scene.SourceRevision);
            Assert.True(frame.Number > beforeFrame.Number);
            Assert.Equal(expectedMetadata, fixture.Snapshot.Metadata.ExtensionProperties);
        }
        finally
        {
            pipelineField.SetValue(engine, productionPipeline);
            dispatchField.SetValue(coordinator, originalDispatch);
            finish.TrySetResult();
            deferred.Deliver();
        }

        static FieldInfo PrivateField(Type owner, string name) =>
            owner.GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
    }

    private sealed class DeferredAppearanceDispatch : IDocumentDispatchScheduler
    {
        internal TaskCompletionSource<Action> Scheduled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private Action? _callback;

        public bool TrySchedule(Action callback)
        {
            _callback = callback;
            return Scheduled.TrySetResult(callback);
        }

        internal void Deliver() => Interlocked.Exchange(ref _callback, null)?.Invoke();
    }

    [Theory]
    [InlineData("StartEvent", "start-event")]
    [InlineData("Task", "task")]
    [InlineData("UserTask", "task")]
    [InlineData("ManualTask", "task")]
    [InlineData("ServiceTask", "task")]
    [InlineData("SendTask", "task")]
    [InlineData("ReceiveTask", "task")]
    [InlineData("ExclusiveGateway", "gateway")]
    [InlineData("ParallelGateway", "gateway")]
    [InlineData("InclusiveGateway", "gateway")]
    [InlineData("EventBasedGateway", "gateway")]
    [InlineData("EndEvent", "end-event")]
    [InlineData("SubProcess", null)]
    [InlineData("MessageCatchEvent", null)]
    [InlineData("TimerCatchEvent", null)]
    public async Task AppearanceFamiliesPreserveGeometryAndInteractionPaint(string type, string? family)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(new SemanticTypeId("BPMN." + type)));
        var before = fixture.Snapshot;
        var originalItems = fixture.Scene.Items;
        var edit = new SetBpmnDocumentAppearanceCommand(before.DocumentId, before.Revision,
            [new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed"))]);
        var edited = await fixture.ExecuteAsync(edit);
        Assert.True(edited.Commit.HasValue, AppearanceDiagnostics(edited.Diagnostics));
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        A23PresentationEqual(before, after);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        var scene = fixture.Scene;
        var body = Assert.Single(scene.Items, item => item.Origin.VisualStateId?.Value == "v-source" && item.Layer == Canvas2DSceneLayer.Content);
        var palette = BpmnAppearanceSettings.Preset(family is null ? "white" : "mixed", family ?? "task");
        Assert.Equal(palette.Background, body.Style.Fill);
        Assert.Equal(palette.Border, body.Style.Stroke);
        Assert.All(scene.Items.Where(item => item.Origin.VisualStateId == body.Origin.VisualStateId &&
            item.Geometry.Kind == Canvas2DSceneGeometryKind.Text), item => Assert.Equal(palette.Text, item.Style.Fill));
        foreach (var item in originalItems.Where(item => (item.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) == 0))
        {
            var actual = scene.Items.Single(candidate => candidate.Id == item.Id);
            Assert.Equal(item.Geometry, actual.Geometry);
            Assert.Equal(item.Transform, actual.Transform);
            Assert.Equal(item.HitTestPolicy, actual.HitTestPolicy);
        }
        await fixture.SelectAsync(body.Origin.VisualStateId!);
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(body.Bounds), buttons: 0);
        await fixture.IdleAsync();
        var selected = fixture.Scene;
        Assert.Equal(palette.Background, selected.Items.Single(item => item.Id == body.Id).Style.Fill);
        Assert.Contains(selected.Items, item => item.Origin.StableSourceKey == "selection:" + body.Id.Value && item.Style.Stroke == "#2563eb");
        Assert.DoesNotContain(selected.Items, item => item.Origin.VisualStateId == body.Origin.VisualStateId && item.Style.Stroke == "#f59e0b");
        await fixture.SelectAsync();
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(body.Bounds), buttons: 0);
        await fixture.IdleAsync();
        Assert.Contains(fixture.Scene.Items, item => item.Origin.StableSourceKey == "hover:" + body.Id.Value && item.Style.Stroke == "#f59e0b");
    }

    [Fact]
    public async Task AppearanceApplyNativeRoundtripExactUndoRedoAndUnknownMetadata()
    {
        var seed = A24Snapshot();
        var key = BpmnAppearanceSettings.Key("white", "task", "background");
        var metadata = new DocumentMetadataSnapshot(seed.DocumentId, seed.Revision, extensionProperties:
            [new("bpmn:appearance.future", PropertyValue.FromInteger(77)), new(key, PropertyValue.FromText("invalid"))]);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(seed.SemanticModel, seed.VisualModel, metadata));
        var before = fixture.Snapshot;
        var form = (await fixture.Session.Properties.InspectAsync(new PropertyTarget.Document(), fixture.Guard)).Value.Value;
        var patch = new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty
            .Add(key, PropertyValue.FromText("#aabbcc"))
            .Add(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed"))
            .Add(BpmnAppearanceSettings.Key("mixed", "task", "text"), PropertyValue.FromText("#112233")));
        Assert.Same(before, fixture.Snapshot);
        Assert.True((await fixture.Session.Properties.ApplyAsync(form.Edit!, patch)).Commit.HasValue);
        fixture.Session.Properties.Release(form.Edit!);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal("#AABBCC", after.Metadata.ExtensionProperties[key].TextValue);
        Assert.Equal(77, after.Metadata.ExtensionProperties["bpmn:appearance.future"].IntegerValue);
        A23PresentationEqual(before, after);
        var imported = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(after).AsMemory());
        Assert.True(imported.Succeeded);
        Assert.Equal(after.Metadata.ExtensionProperties, imported.Document!.CaptureSnapshot().Metadata.ExtensionProperties);
        await fixture.UndoAsync();
        Assert.Equal(before.Metadata.ExtensionProperties, fixture.Snapshot.Metadata.ExtensionProperties);
        await fixture.RedoAsync();
        Assert.Equal(after.Metadata.ExtensionProperties, fixture.Snapshot.Metadata.ExtensionProperties);
        var current = fixture.Snapshot;
        var noChange = await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(current.DocumentId, current.Revision,
            [new(key, PropertyValue.FromText("#AABBCC"))]));
        Assert.Equal(OperationStatus.NoChange, noChange.Status);
        Assert.Equal(current.Revision, fixture.Guard.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        var invalid = await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(current.DocumentId, current.Revision,
            [new(key, PropertyValue.FromText("red"))]));
        Assert.Equal(OperationStatus.Rejected, invalid.Status);
        Assert.Equal(current, fixture.Snapshot);
        var stale = await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(current.DocumentId, before.Revision,
            [new(key, PropertyValue.FromText("#112233"))]));
        Assert.False(stale.Commit.HasValue);
    }

    [Fact]
    public async Task AppearanceExportAndPublishedProcessContainResolvedPaintWithUnchangedExecution()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        Assert.True((await fixture.ExecuteAsync(new UpdateDocumentPublicationCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, "appearance", "Appearance", null))).Commit.HasValue);
        var captureBefore = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var builder = new BpmnPublishingService();
        var previous = await builder.GenerateAsync(captureBefore, new(), DemoPublishedShell.Create());
        Assert.True(previous.Value.HasValue, AppearanceDiagnostics(previous.Diagnostics));
        var document = fixture.Snapshot;
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            [new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed")),
             new(BpmnAppearanceSettings.Key("mixed", "task", "text"), PropertyValue.FromText("#123456"))]))).Commit.HasValue);
        await fixture.IdleAsync();
        var capture = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        var svg = await new DiagramGraphicalExporter().ExportAsync(capture, new(GraphicalFormat.Svg));
        Assert.Equal(OperationStatus.Succeeded, svg.Status);
        var svgText = Encoding.UTF8.GetString(svg.Value.Value.Bytes.AsSpan());
        Assert.Contains("#123456", svgText, StringComparison.Ordinal);
        Assert.Contains("#E7EFF8", svgText, StringComparison.Ordinal);
        var browser = new AppearanceExportRuntime();
        Assert.True((await new DiagramGraphicalExporter(browser).ExportAsync(capture, new Inceptus.DiagramEngine.Contracts.Hosting.GraphicalExportOptions(GraphicalFormat.Png))).Value.HasValue);
        Assert.Contains(browser.Frame!.Items, item => item.Fill == "#123456");
        Assert.Contains(browser.Frame.Items, item => item.Fill == "#E7EFF8" && item.Stroke == "#5D7FA5");
        var published = await builder.GenerateAsync(capture, new(), DemoPublishedShell.Create());
        Assert.True(published.Value.HasValue, AppearanceDiagnostics(published.Diagnostics));
        using var oldJson = JsonDocument.Parse(previous.Value.Value.ProcessJson.AsMemory());
        using var json = JsonDocument.Parse(published.Value.Value.ProcessJson.AsMemory());
        Assert.Equal(1, json.RootElement.GetProperty("formatVersion").GetInt32());
        foreach (var field in new[] { "tokenGraph", "runtime" })
            Assert.Equal(oldJson.RootElement.GetProperty(field).GetRawText(), json.RootElement.GetProperty(field).GetRawText());
        var text = Encoding.UTF8.GetString(published.Value.Value.ProcessJson.AsSpan());
        Assert.Contains("#123456", text, StringComparison.Ordinal);
        Assert.Contains("#E7EFF8", text, StringComparison.Ordinal);
        Assert.DoesNotContain("bpmn:appearance", text, StringComparison.Ordinal);
        var archive = AppearanceArchive(published.Value.Value.Archive);
        Assert.Contains("#123456", Encoding.UTF8.GetString(archive["process.data.js"]), StringComparison.Ordinal);
        Assert.All(capture.Data.Items, item => Assert.False((item.Origin.Categories & Canvas2DSceneOriginCategory.EditorState) != 0));
    }

    private static string AppearanceDiagnostics<T>(IEnumerable<T> diagnostics) => string.Join(";", diagnostics);
    private static Dictionary<string, byte[]> AppearanceArchive(ImmutableArray<byte> bytes)
    {
        using var stream = new MemoryStream(bytes.ToArray());
        using var zip = new System.IO.Compression.ZipArchive(stream);
        return zip.Entries.ToDictionary(e => e.FullName, e => { using var output = new MemoryStream(); using var input = e.Open(); input.CopyTo(output); return output.ToArray(); });
    }

    // Observe the actual PNG browser boundary; encoding is covered by the JavaScript/browser checks.
    private sealed class AppearanceExportRuntime : IJSRuntime, IJSObjectReference
    {
        internal Canvas2DRenderFrame? Frame { get; private set; }
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, object?[]? args) =>
            InvokeAsync<TValue>(identifier, CancellationToken.None, args);
        public ValueTask<TValue> InvokeAsync<TValue>(string identifier, CancellationToken cancellationToken, object?[]? args)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (identifier is "import" or "createGraphicalExport") return ValueTask.FromResult((TValue)(object)this);
            if (identifier == "resources") return ValueTask.FromResult(JsonSerializer.Deserialize<TValue>("{}")!);
            if (identifier == "dispose") return ValueTask.FromResult(default(TValue)!);
            Assert.Equal("png", identifier);
            Frame = Assert.IsType<Canvas2DRenderFrame>(args![0]);
            byte[] bytes = new byte[24];
            new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }.CopyTo(bytes, 0);
            return ValueTask.FromResult((TValue)(object)bytes);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
