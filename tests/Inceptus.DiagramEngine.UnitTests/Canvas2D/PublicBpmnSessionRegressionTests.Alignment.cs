using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(true, true, .5)]
    [InlineData(false, true, 2)]
    [InlineData(true, false, 1)]
    [InlineData(false, false, 1)]
    public async Task AlignmentUsesFirstClickedCenterAndOneHistoryOperation(bool horizontal, bool snap, double zoom)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")),
            new GridSettings { SnapToGrid = snap, ShowGrid = false, PointDistance = 37 });
        await fixture.SetViewportAsync(zoom, new(-83, 27));
        var ids = new[] { new VisualStateId("v-b"), new("v-a"), new("v-start") };
        for (var index = 0; index < ids.Length; index++)
        {
            var scene = fixture.Scene;
            await fixture.ClickAsync(Center(Body(scene, ids[index]).Bounds), control: index > 0);
        }
        Assert.Equal(ids, fixture.SelectionIds);
        Assert.NotEqual(ids[0], DiagramSessionFactory.Resolve(fixture.Session).CaptureState().EditorState.Selection[0]);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        var reference = before.VisualModel.VisualStates.Single(v => v.Id == ids[0]);
        Assert.True(await fixture.IsActionAvailableAsync(AlignId(horizontal)));
        Assert.True((await fixture.InvokeAsync(AlignId(horizontal), selected: true))!.Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(reference, after.VisualModel.VisualStates.Single(v => v.Id == reference.Id));
        foreach (var id in ids.Skip(1))
        {
            var old = before.VisualModel.VisualStates.Single(v => v.Id == id);
            var moved = after.VisualModel.VisualStates.Single(v => v.Id == id);
            if (horizontal)
            {
                Assert.Equal(reference.Position.Y + reference.Size.Height / 2, moved.Position.Y + moved.Size.Height / 2);
                Assert.Equal(old.Position.X, moved.Position.X);
            }
            else
            {
                Assert.Equal(reference.Position.X + reference.Size.Width / 2, moved.Position.X + moved.Size.Width / 2);
                Assert.Equal(old.Position.Y, moved.Position.Y);
            }
        }
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        Assert.Equal(ids, fixture.SelectionIds);
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(horizontal)));
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(horizontal)));
        Assert.Same(after, fixture.Snapshot);
        await using var movement = await PublicBpmnSessionFixture.CreateAsync(before);
        var moves = ids.Skip(1).Select(id => new VisualStateMove(id,
            after.VisualModel.VisualStates.Single(v => v.Id == id).Position, VisualPlacementMode.Pinned));
        Assert.True((await movement.ExecuteAsync(new MoveVisualStatesCommand(before.DocumentId, before.Revision, moves))).Commit.HasValue);
        await movement.IdleAsync();
        A23PresentationEqual(after, movement.Snapshot);
        await fixture.UndoAsync();
        await movement.UndoAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        // Ordinary movement restores geometry through its existing routing authority;
        // affected routing records follow that authority's survivor ordering on Undo.
        A23PresentationEqual(movement.Snapshot, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
        var bytes = NativeDocumentSerializer.Export(after);
        var imported = NativeDocumentSerializer.Import(bytes.AsMemory());
        Assert.True(imported.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(imported.Document!.CaptureSnapshot());
        A23PresentationEqual(after, reopened.Snapshot);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AlignmentUsesCurrentFirstSelectionAfterRemovalAndReselection(bool horizontal)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        var b = new VisualStateId("v-b");
        var a = new VisualStateId("v-a");
        var start = new VisualStateId("v-start");
        await fixture.SelectAsync(b);
        await fixture.SelectAsync(b, start);
        await fixture.SelectAsync(a, b, start);
        await fixture.SelectAsync(a, start);
        await fixture.SelectAsync(a, b, start);
        Assert.Equal(new[] { start, a, b }, fixture.SelectionIds);
        var reference = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == start);
        Assert.True((await fixture.InvokeAsync(AlignId(horizontal), selected: true))!.Commit.HasValue);
        Assert.Equal(reference, fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == start));
        await fixture.SelectAsync();
        Assert.Empty(fixture.SelectionIds);
        await fixture.SelectAsync(b);
        await fixture.SelectAsync(a, b);
        Assert.Equal(new[] { b, a }, fixture.SelectionIds);
    }

    [Theory]
    [InlineData("single")]
    [InlineData("connector")]
    [InlineData("boundary")]
    [InlineData("horizontal-outside-lane")]
    public async Task AlignmentRejectsUnavailableSelectionsWithoutMutation(string reason)
    {
        var snapshot = reason == "horizontal-outside-lane" ? A22PoolSnapshot() : A23Snapshot(A23Edges("linear"));
        if (reason == "boundary")
            snapshot = new DocumentSnapshot(snapshot.SemanticModel,
                new VisualModelSnapshot(snapshot.DocumentId, snapshot.Revision, snapshot.VisualModel.VisualStates.Select(v =>
                    v.Id.Value == "v-start" ? new VisualStateSnapshot(v.Id, v.SemanticElementId, new(0, 0), v.Size,
                        v.PlacementMode, v.Route, v.Properties, v.ConnectorAnchors, v.SourceAnchorId, v.TargetAnchorId) : v)), snapshot.Metadata);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(snapshot);
        var ids = reason switch
        {
            "single" => new[] { new VisualStateId("v-a") },
            "connector" => [new("v-a"), new("v-flow-0")],
            "horizontal-outside-lane" => [new("sales-task-visual"), new("warehouse-task-visual")],
            _ => [new("v-start"), new("v-a")]
        };
        await fixture.SelectAsync(ids[0]);
        await fixture.SelectAsync(ids);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(true)));
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(true)));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }

    [Theory]
    [InlineData("sales-task-visual", true, .75)]
    [InlineData("supplier-task-visual", true, 2)]
    [InlineData("sales-task-visual", false, 2)]
    [InlineData("supplier-task-visual", false, .75)]
    public async Task AlignmentAcrossPoolsAndLanesUsesEachLocalMappingAndKeepsReferenceFixed(string referenceId, bool snap, double zoom)
    {
        var initial = AlignmentPoolSnapshot();
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(initial, new GridSettings { PointDistance = 37, SnapToGrid = snap, ShowGrid = false });
        await fixture.SetViewportAsync(zoom, new(-33, 57));
        var ids = new[] { new VisualStateId(referenceId) }.Concat(new[]
            { new VisualStateId("sales-task-visual"), new("warehouse-task-visual"), new("supplier-task-visual") }
            .Where(id => id.Value != referenceId)).ToArray();
        await fixture.SelectAsync(ids[0]);
        await fixture.SelectAsync(ids);
        var before = fixture.Snapshot;
        var state = fixture.Session.CaptureState();
        var nativeScene = fixture.Scene;
        var bounds = ids.ToDictionary(id => id, id => Body(nativeScene, id).Bounds);
        var regions = ids.ToDictionary(id => id, id => nativeScene.GetVisualRegion(id)!);
        Assert.Equal(3, regions.Values.Select(region => region.Id).Distinct().Count());
        Assert.NotEqual(regions[new("sales-task-visual")].LocalToSceneTransform.OffsetY,
            regions[new("supplier-task-visual")].LocalToSceneTransform.OffsetY);
        Assert.True(await fixture.IsActionAvailableAsync(AlignId(false)));
        Assert.True((await fixture.InvokeAsync(AlignId(false), selected: true))!.Commit.HasValue);
        var after = fixture.Snapshot;
        var scene = fixture.Scene;
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(state.History.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(bounds[ids[0]], Body(scene, ids[0]).Bounds);
        foreach (var id in ids)
        {
            var current = Body(scene, id).Bounds;
            var oldVisual = before.VisualModel.VisualStates.Single(v => v.Id == id);
            var newVisual = after.VisualModel.VisualStates.Single(v => v.Id == id);
            Assert.Equal(Center(bounds[ids[0]]).X, Center(current).X);
            Assert.Equal(bounds[id].Y, current.Y);
            Assert.Equal(oldVisual.Position.Y, newVisual.Position.Y);
            Assert.Equal(oldVisual.Size, newVisual.Size);
            Assert.Equal(regions[id], scene.GetVisualRegion(id));
            Assert.True(regions[id].Bounds.Contains(current));
            Assert.Equal(regions[id].MapSceneToLocal(current).TopLeft, newVisual.Position);
        }
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(before.VisualModel.ProfileElementPresentations.AsEnumerable(), after.VisualModel.ProfileElementPresentations);
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(false)));
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(false)));
        Assert.Same(after, fixture.Snapshot);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
        var imported = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(after).AsMemory());
        Assert.True(imported.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(imported.Document!.CaptureSnapshot());
        A23PresentationEqual(after, reopened.Snapshot);
    }

    [Fact]
    public async Task AlignmentAcrossPoolsRejectsOutOfBoundsTargetAtomically()
    {
        var initial = AlignmentPoolSnapshot();
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(initial);
        var source = new VisualStateId("supplier-task-visual");
        // A center at the standalone Pool's left edge is left of the legal center
        // of the wider task in Warehouse. The other standalone Pool can
        // accept the position, but no part of the mixed selection may commit.
        Assert.True((await fixture.ExecuteAsync(new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            source, new(0, 15), VisualPlacementMode.Pinned))).Commit.HasValue);
        await fixture.IdleAsync();
        await fixture.SelectAsync(source);
        await fixture.SelectAsync(source, new("supplier2-task-visual"));
        await fixture.SelectAsync(source, new("supplier2-task-visual"), new("warehouse-task-visual"));
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(false)));
        Assert.False(await fixture.IsActionAvailableAsync(AlignId(false)));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }

    private static DocumentSnapshot AlignmentPoolSnapshot()
    {
        var initial = A22PoolSnapshot();
        var visuals = initial.VisualModel.VisualStates.Select(v => new VisualStateSnapshot(v.Id, v.SemanticElementId,
            v.Id.Value switch
            {
                "sales-task-visual" => new(80, 35),
                "warehouse-task-visual" => new(231, 65),
                "supplier-task-visual" => new(177, 15),
                _ => v.Position
            }, v.Id.Value == "warehouse-task-visual" ? new(140, 90) : v.Size, v.PlacementMode));
        return new(initial.SemanticModel, new VisualModelSnapshot(initial.DocumentId, initial.Revision, visuals,
            initial.VisualModel.ProfileElementPresentations), initial.Metadata);
    }

    [Theory]
    [InlineData(false, ConnectorRoutingType.Automatic)]
    [InlineData(false, ConnectorRoutingType.Straight)]
    [InlineData(false, ConnectorRoutingType.Manual)]
    [InlineData(true, ConnectorRoutingType.Automatic)]
    [InlineData(true, ConnectorRoutingType.Straight)]
    [InlineData(true, ConnectorRoutingType.Manual)]
    public async Task AlignmentAcrossPoolsAndLanesUsesExistingFlowRouting(bool message, ConnectorRoutingType mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var target = new VisualStateId(message ? "supplier-task-visual" : "warehouse-task-visual");
        var source = new VisualStateId("sales-task-visual");
        var visual = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == target);
        Assert.True((await fixture.ExecuteAsync(new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            target, visual.Position + new VectorD(137, 0)))).Commit.HasValue);
        await fixture.IdleAsync();
        var tool = await fixture.Session.Toolbox.ActivateAsync(new(new(message ? "bpmn:toolbox:message-flow" : "bpmn:toolbox:sequence-flow"), ActionArguments.Empty), fixture.View);
        Assert.Equal(OperationStatus.Succeeded, tool.Status);
        foreach (var id in new[] { source, target }) await fixture.ClickAsync(Center(Body(fixture.Scene, id).Bounds));
        var connector = Assert.Single(fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords()).VisualStateId;
        await fixture.Session.Editing.CancelAsync(tool.Value.Value);
        if (mode != ConnectorRoutingType.Automatic)
        {
            Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId,
                fixture.Guard.Revision, connector, mode))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        await fixture.SelectAsync(source);
        await fixture.SelectAsync(source, target);
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        Assert.True((await fixture.InvokeAsync(AlignId(false), selected: true))!.Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.Equal(history.EntryCount + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        var record = Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords());
        Assert.Equal(mode, record.RoutingType);
        Assert.Equal(ConnectorRoutingOutcome.Path, record.Outcome);
        Assert.Equal(Assert.Single(before.VisualModel.EnumerateConnectorRoutingRecords()).ManualDefinition, record.ManualDefinition);
        await using var movement = await PublicBpmnSessionFixture.CreateAsync(before);
        Assert.True((await movement.ExecuteAsync(new MoveVisualStatesCommand(before.DocumentId, before.Revision,
            [new(target, after.VisualModel.VisualStates.Single(v => v.Id == target).Position, VisualPlacementMode.Pinned)]))).Commit.HasValue);
        await movement.IdleAsync();
        A23PresentationEqual(after, movement.Snapshot);
        await fixture.UndoAsync();
        await movement.UndoAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        A23PresentationEqual(movement.Snapshot, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
    }


    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AlignmentUsesDisplayedCoordinatesInsideLane(bool horizontal)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var source = new VisualStateId("sales-task-visual");
        await fixture.SelectAsync(source);
        Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task"))!.Commit.HasValue);
        var added = fixture.SelectionIds.Single();
        var visual = fixture.Snapshot.VisualModel.VisualStates.Single(v => v.Id == added);
        Assert.True((await fixture.ExecuteAsync(new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            added, visual.Position + new VectorD(0, 30)))).Commit.HasValue);
        await fixture.IdleAsync();
        await fixture.SelectAsync(source);
        await fixture.SelectAsync(source, added);
        var before = fixture.Snapshot;
        var referenceBounds = Body(fixture.Scene, source).Bounds;
        Assert.NotEqual(default, fixture.Scene.GetVisualRegion(source)!.LocalToSceneTransform.OffsetY);
        Assert.True((await fixture.InvokeAsync(AlignId(horizontal), selected: true))!.Commit.HasValue);
        var scene = fixture.Scene;
        Assert.Equal(referenceBounds, Body(scene, source).Bounds);
        var moved = Body(scene, added).Bounds;
        Assert.Equal(horizontal ? Center(referenceBounds).Y : Center(referenceBounds).X, horizontal ? Center(moved).Y : Center(moved).X);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), fixture.Snapshot.SemanticModel.ProfileAssignments);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
    }

    [Theory]
    [InlineData(ConnectorRoutingType.Automatic)]
    [InlineData(ConnectorRoutingType.Straight)]
    [InlineData(ConnectorRoutingType.Manual)]
    public async Task AlignmentRetainsConnectorModesAndUnrelatedRoutes(ConnectorRoutingType mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("components")));
        var connector = new VisualStateId("v-flow-0");
        if (mode != ConnectorRoutingType.Automatic)
        {
            Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, connector, mode))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        await fixture.SelectAsync(new VisualStateId("v-end1"));
        await fixture.SelectAsync(new VisualStateId("v-end1"), new("v-a"));
        var before = fixture.Snapshot;
        Assert.True((await fixture.InvokeAsync(AlignId(true), selected: true))!.Commit.HasValue);
        var after = fixture.Snapshot;
        var oldRecord = before.VisualModel.EnumerateConnectorRoutingRecords().Single(r => r.VisualStateId == connector);
        var current = after.VisualModel.EnumerateConnectorRoutingRecords().ToArray();
        Assert.Equal(mode, current.Single(r => r.VisualStateId == connector).RoutingType);
        Assert.Equal(oldRecord.ManualDefinition, current.Single(r => r.VisualStateId == connector).ManualDefinition);
        foreach (var record in before.VisualModel.EnumerateConnectorRoutingRecords().Where(r => r.VisualStateId.Value is not ("v-flow-0" or "v-flow-1")))
            Assert.Equal(record, current.Single(r => r.VisualStateId == record.VisualStateId));
        await using var movement = await PublicBpmnSessionFixture.CreateAsync(before);
        Assert.True((await movement.ExecuteAsync(new MoveVisualStatesCommand(before.DocumentId, before.Revision,
            [new(new("v-a"), after.VisualModel.VisualStates.Single(v => v.Id.Value == "v-a").Position, VisualPlacementMode.Pinned)]))).Commit.HasValue);
        await movement.IdleAsync();
        A23PresentationEqual(after, movement.Snapshot);
        await fixture.UndoAsync();
        await movement.UndoAsync();
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        A23PresentationEqual(movement.Snapshot, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
    }

    private static string AlignId(bool horizontal) => horizontal ? "bpmn:align-horizontal" : "bpmn:align-vertical";
    private static Canvas2DSceneItem Body(Canvas2DScene scene, VisualStateId id) => Assert.Single(scene.Items,
        item => item.Origin.VisualStateId == id && Canvas2DNodeBodyMetadata.IsNodeBody(item));
}
