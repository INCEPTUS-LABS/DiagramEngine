using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Bpmn.Visuals;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(.5, true, false)]
    [InlineData(1, true, true)]
    [InlineData(2, true, false)]
    [InlineData(1, false, true)]
    public async Task GridMovePreviewCommitHistoryAndNativeOpenUseSameGeometry(double zoom, bool snap, bool show)
    {
        var grid = new GridSettings { SnapToGrid = snap, ShowGrid = show };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), grid);

        await fixture.SetViewportAsync(zoom, new(53, -17));
        var before = fixture.Snapshot;
        var original = before.VisualModel.VisualStates.Single();
        var scene = fixture.State.CurrentScene!;
        var start = Center(Body(scene, original.Id).Bounds);
        var destination = start + new VectorD(33, 27);
        var expectedCenter = snap ? new PointD(220, 320) : new PointD(213, 317);

        await fixture.PointerAsync(DiagramPointerKind.Down, start, pointerId: 771);
        for (var i = 0; i < 4; i++)
            await fixture.PointerAsync(DiagramPointerKind.Move, destination, pointerId: 771);
        var gesture = fixture.State.EditorState.ActiveGesture!;
        Assert.NotNull(gesture);
        Assert.Equal(expectedCenter - start, gesture.Current - gesture.Origin);
        Assert.Same(before, fixture.Snapshot);
        await fixture.PointerAsync(DiagramPointerKind.Up, destination, pointerId: 771);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        Assert.Equal(expectedCenter - new VectorD(60, 40), after.VisualModel.VisualStates.Single().Position);
        Assert.Equal(1, fixture.State.HistoryStatus.EntryCount);
        await fixture.UndoAsync();
        Assert.Equal(original.Position, fixture.Snapshot.VisualModel.VisualStates.Single().Position);
        await fixture.RedoAsync();
        Assert.Equal(after.VisualModel.VisualStates.Single().Position, fixture.Snapshot.VisualModel.VisualStates.Single().Position);
        var bytes = NativeDocumentSerializer.Export(fixture.Snapshot);
        var imported = NativeDocumentSerializer.Import(bytes.AsMemory());
        Assert.True(imported.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(imported.Document!.CaptureSnapshot(), grid);
        Assert.Equal(after.VisualModel.VisualStates.Single().Position, reopened.Snapshot.VisualModel.VisualStates.Single().Position);
        Assert.Equal(grid, reopened.Session.CaptureState().Preferences.Grid);
    }

    [Fact]
    public async Task GridPreferencesReuseNativeSceneAndContentWithoutDocumentHistory()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), new());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var state = fixture.State;
        var snapshot = fixture.Snapshot;
        var bytes = NativeDocumentSerializer.Export(snapshot);
        var execution = fixture.Surface.Execution;
        var uploads = execution.Calls.Count(call => call == "render");
        foreach (var grid in new[] { new GridSettings { PointDistance = 13 }, new GridSettings { ShowGrid = false }, new GridSettings { SnapToGrid = false } })
        {
            Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetPreferencesAsync(new(grid), fixture.View)).Status);
            await fixture.IdleAsync();
            Assert.Same(state.CurrentScene, fixture.State.CurrentScene);
            Assert.Equal(state.Generation, fixture.State.Generation);
            Assert.Equal(state.HistoryStatus, fixture.State.HistoryStatus);
            Assert.Same(snapshot, fixture.Snapshot);
            Assert.Equal(bytes.ToArray(), NativeDocumentSerializer.Export(snapshot).ToArray());
            Assert.Equal(uploads, execution.Calls.Count(call => call == "render"));
        }
    }

    [Fact]
    public async Task GridGroupTranslationPreservesOffsetsAndCancellationDoesNotCommit()
    {
        var grid = new GridSettings();

        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), grid);

        await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        await fixture.ClickAsync(new(507, 303));
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var ids = before.VisualModel.VisualStates.Select(v => v.Id).ToArray();
        await fixture.SelectAsync(ids);
        var history = fixture.State.HistoryStatus;

        var start = new PointD(180, 290);
        var destination = start + new VectorD(31, 23);
        foreach (var cancel in new[] { true, false })
        {
            await fixture.PointerAsync(DiagramPointerKind.Down, start, pointerId: 772);
            await fixture.PointerAsync(DiagramPointerKind.Move, destination, pointerId: 772);
            if (cancel)
            {
                await fixture.CancelToolAsync();
                Assert.Same(before, fixture.Snapshot);
                Assert.Equal(history, fixture.State.HistoryStatus);
                continue;
            }
            await fixture.PointerAsync(DiagramPointerKind.Up, destination, pointerId: 772);
            await fixture.IdleAsync();
        }
        var after = fixture.Snapshot;
        var deltas = ids.Select(id => after.VisualModel.VisualStates.Single(v => v.Id == id).Position -
            before.VisualModel.VisualStates.Single(v => v.Id == id).Position).ToArray();
        Assert.All(deltas, delta => Assert.Equal(new VectorD(40, 30), delta));
        Assert.Equal(history.EntryCount + 1, fixture.State.HistoryStatus.EntryCount);
    }

    [Theory]
    [InlineData("bpmn:toolbox:task", true)]
    [InlineData("bpmn:toolbox:start-event", true)]
    [InlineData("bpmn:toolbox:exclusive-gateway", true)]
    [InlineData("bpmn:toolbox:sub-process", true)]
    [InlineData("bpmn:toolbox:task", false)]
    [InlineData("bpmn:toolbox:start-event", false)]
    [InlineData("bpmn:toolbox:exclusive-gateway", false)]
    [InlineData("bpmn:toolbox:sub-process", false)]
    public async Task GridPlacementPreviewEqualsCommittedCenterAtZoom(string tool, bool snap)
    {

        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), new GridSettings { SnapToGrid = snap });

        await fixture.SetViewportAsync(.75, new(-21, 33));
        await fixture.ActivateAsync(new(tool));

        await fixture.PointerAsync(DiagramPointerKind.Move, new(507, 303), buttons: 0);
        var preview = Assert.Single(fixture.State.EditorState.TemporaryFeedback).PlacementPreview!;
        Assert.True(preview.IsAllowed);
        Assert.Equal(snap ? new PointD(500, 300) : new PointD(507, 303), Center(preview.Bounds));
        await fixture.ClickAsync(new(507, 303));
        await fixture.IdleAsync();
        var visual = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id != new VisualStateId("v-source"));
        Assert.Equal(preview.Bounds.TopLeft, visual.Position);
        Assert.Equal(preview.Bounds.Size, visual.Size);
    }

    [Fact]
    public void GridEligibilityDefersBoundaryEventsAndOrganizationalTypes()
    {
        Assert.True(BpmnGridPolicy.Supports(BpmnSemanticTypes.Task));
        Assert.False(BpmnGridPolicy.Supports(BpmnSemanticTypes.TimerBoundaryEvent));
        Assert.False(BpmnGridPolicy.Supports(new("organizational:pool")));
    }

    [Theory]
    [InlineData(ConnectorRoutingType.Automatic)]
    [InlineData(ConnectorRoutingType.Straight)]
    [InlineData(ConnectorRoutingType.Manual)]
    public async Task GridMoveRetainsRoutingModeManualBendsUnrelatedRoutesAndPriority(ConnectorRoutingType mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), new GridSettings { PointDistance = 37 });

        await fixture.SelectAsync(new VisualStateId("v-source"));
        for (var i = 0; i < 3; i++) Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task"))!.Commit.HasValue);


        var connector = fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords().First().VisualStateId;
        if (mode != ConnectorRoutingType.Automatic)
        {
            Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, connector, mode))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        if (mode == ConnectorRoutingType.Manual)
        {
            var route = fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords().Single(r => r.VisualStateId == connector).Path;
            Assert.True((await fixture.ExecuteAsync(new UpdateConnectionRouteCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, connector, [route[0], new(293, 397), new(317, 397), route[^1]]))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        var before = fixture.Snapshot;
        var source = before.VisualModel.VisualStates.Single(v => v.Id == new VisualStateId("v-source"));
        var routes = before.VisualModel.EnumerateConnectorRoutingRecords().ToArray();
        var unrelatedIds = before.SemanticModel.Relationships.Where(r => r.SourceId != source.SemanticElementId && r.TargetId != source.SemanticElementId)
            .Select(r => before.VisualModel.VisualStates.Single(v => v.SemanticElementId == r.Id).Id).ToHashSet();
        await fixture.SelectAsync(source.Id);
        var scene = fixture.State.CurrentScene!;
        var start = Center(Body(scene, source.Id).Bounds);
        var destination = start + new VectorD(0, 87);

        await fixture.PointerAsync(DiagramPointerKind.Down, start, pointerId: 773);
        await fixture.PointerAsync(DiagramPointerKind.Move, destination, pointerId: 773);
        await fixture.PointerAsync(DiagramPointerKind.Up, destination, pointerId: 773);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var current = after.VisualModel.EnumerateConnectorRoutingRecords().ToArray();
        // The existing router moves changed records behind survivors. Snapping must
        // produce exactly the same route contents and priority as a free drag to this point.
        await using var reference = await PublicBpmnSessionFixture.CreateAsync(before);
        var referenceEnd = GridGeometry.Snap(destination, new() { PointDistance = 37 });
        await reference.PointerAsync(DiagramPointerKind.Down, start, pointerId: 774);
        await reference.PointerAsync(DiagramPointerKind.Move, referenceEnd, pointerId: 774);
        await reference.PointerAsync(DiagramPointerKind.Up, referenceEnd, pointerId: 774);
        await reference.IdleAsync();
        Assert.Equal(reference.Snapshot.VisualModel.EnumerateConnectorRoutingRecords(), current);
        foreach (var record in routes.Where(r => unrelatedIds.Contains(r.VisualStateId)))
            Assert.Equal(record, current.Single(r => r.VisualStateId == record.VisualStateId));
        Assert.Equal(mode, current.Single(r => r.VisualStateId == connector).RoutingType);
        if (mode == ConnectorRoutingType.Manual)
            Assert.Equal(routes.Single(r => r.VisualStateId == connector).ManualDefinition!.Value.AsEnumerable(),
                current.Single(r => r.VisualStateId == connector).ManualDefinition!.Value);
        await fixture.UndoAsync();
        await reference.UndoAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        foreach (var record in routes)
            Assert.Equal(record, fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords()
                .Single(candidate => candidate.VisualStateId == record.VisualStateId));
        A23PresentationEqual(reference.Snapshot, fixture.Snapshot);
        await fixture.RedoAsync();
        await reference.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
        A23PresentationEqual(reference.Snapshot, fixture.Snapshot);
    }

}
