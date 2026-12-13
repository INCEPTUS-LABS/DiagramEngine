using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Organizational.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A22UnassignedSequenceFlowSupportsBothDirectionsAndCreationGestures(bool reverse, bool explicitTool)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot(unassignedLocalTask: true));
        var sourceId = reverse ? A22ToolLocalTask : A22ViewTaskId;
        var targetId = reverse ? A22ViewTaskId : A22ToolLocalTask;
        var sourceVisual = reverse ? A22ToolLocalVisual : A22ViewTaskVisualId;
        if (reverse)
        {
            Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                sourceVisual, A22SourceAnchor(sourceVisual), ConnectorAnchorSide.Top, ConnectorAnchorRole.Source, 0))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        await fixture.SelectAsync(sourceVisual);
        await fixture.IdleAsync();
        if (explicitTool)
        {
            var tool = A22FlowTool("Sequence Flow");
            await fixture.ActivateAsync(tool.ItemId);
        }
        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        var scene = fixture.State.CurrentScene!;
        var source = explicitTool ? Center(A22ViewBody(scene, sourceId).Bounds) : A22SourcePoint(scene, sourceVisual);
        var target = Center(A22ViewBody(scene, targetId).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, source, pointerId: 601);
        if (explicitTool)
        {
            await fixture.PointerAsync(DiagramPointerKind.Up, source, pointerId: 601);
            Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        }
        await fixture.PointerAsync(DiagramPointerKind.Move, target, pointerId: 601,
            buttons: explicitTool ? 0 : 1);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.State.HistoryStatus.EntryCount);
        if (explicitTool) await fixture.PointerAsync(DiagramPointerKind.Down, target, pointerId: 601);
        await fixture.PointerAsync(DiagramPointerKind.Up, target, pointerId: 601);
        await fixture.IdleAsync();

        var after = fixture.Snapshot;
        var flow = Assert.Single(after.SemanticModel.Relationships);
        Assert.Equal(BpmnSemanticTypes.SequenceFlow, flow.TypeId);
        Assert.Equal(sourceId, flow.SourceId);
        Assert.Equal(targetId, flow.TargetId);
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(history + 1, fixture.State.HistoryStatus.EntryCount);
        Assert.Null(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Null(OrganizationalSemantics.GetOwningPoolId(after.SemanticModel, A22ToolLocalTask));
        foreach (var original in before.VisualModel.VisualStates)
        {
            var current = after.VisualModel.VisualStates.Single(visual => visual.Id == original.Id);
            Assert.Equal(original.Position, current.Position);
            Assert.Equal(original.Size, current.Size);
            Assert.Equal(original.Properties, current.Properties);
        }
        var connector = Assert.Single(after.VisualModel.VisualStates, visual => visual.SemanticElementId == flow.Id);
        Assert.NotNull(connector.SourceAnchorId);
        Assert.NotNull(connector.TargetAnchorId);
        var route = Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords());
        Assert.Equal(ConnectorRoutingOutcome.Path, route.Outcome);
        Assert.Equal(connector.Id, route.VisualStateId);
        Assert.All(route.Path.Zip(route.Path.Skip(1)), pair =>
            Assert.True(pair.First.X == pair.Second.X || pair.First.Y == pair.Second.Y));
        Assert.Contains(fixture.State.CurrentScene!.Items, item => item.Layer == Canvas2DSceneLayer.Connector &&
            item.Origin.VisualStateId == connector.Id && item.Geometry.Kind == Canvas2DSceneGeometryKind.Path && item.Style.DashPattern.IsEmpty);

        await fixture.UndoAsync();
        Assert.Empty(fixture.Snapshot.SemanticModel.Relationships);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        await fixture.RedoAsync();
        var restored = fixture.Snapshot;
        Assert.Equal(flow, Assert.Single(restored.SemanticModel.Relationships));
        Assert.Equal(after.VisualModel.VisualStates.AsEnumerable(), restored.VisualModel.VisualStates);
        Assert.Equal(route, Assert.Single(restored.VisualModel.EnumerateConnectorRoutingRecords()));
        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(restored).AsMemory());
        Assert.True(opened.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(opened.Document!.CaptureSnapshot());
        Assert.Equal(restored, reopened.Snapshot);
    }

    [Fact]
    public async Task A22UnassignedMessageFlowIsRejectedWithoutSequenceFallback()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot(unassignedLocalTask: true));
        var tool = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(tool.ItemId);
        var before = fixture.Snapshot;
        foreach (var id in new[] { A22ViewTaskId, A22ToolLocalTask })
        {
            var scene = fixture.State.CurrentScene!;
            var point = Center(A22ViewBody(scene, id).Bounds);
            await fixture.PointerAsync(DiagramPointerKind.Down, point, pointerId: 602);
            await fixture.PointerAsync(DiagramPointerKind.Up, point, pointerId: 602);
        }
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
        Assert.Equal(tool.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
    }

    [Theory]
    [InlineData(ConnectorEndpointKind.Source)]
    [InlineData(ConnectorEndpointKind.Target)]
    public async Task A22UnassignedSequenceFlowReconnectionPreservesIdentityAndHistory(ConnectorEndpointKind endpoint)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var newAnchor = new ConnectorAnchorId(A22ToolPeerVisual.Value + (endpoint == ConnectorEndpointKind.Source ? ":source" : ":target"));
        // Keep the fixture within the Unassigned workspace's existing height.
        Assert.True((await fixture.ExecuteAsync(new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            A22ToolPeerVisual, new(50d, 60d), VisualPlacementMode.Pinned))).Commit.HasValue);
        if (endpoint == ConnectorEndpointKind.Source)
            Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                A22ToolPeerVisual, newAnchor, ConnectorAnchorSide.Top, ConnectorAnchorRole.Source, 0))).Commit.HasValue);
        Assert.True((await fixture.ExecuteAsync(new CreateBpmnSequenceFlowCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("unassigned:flow"), new("unassigned:connector"), A22ViewTaskId, A22ToolLocalTask,
            A22SourceAnchor(A22ViewTaskVisualId), new(A22ToolLocalVisual.Value + ":target"), name: "Preserved"))).Commit.HasValue);
        await fixture.IdleAsync();
        var original = fixture.Snapshot;
        var flow = Assert.Single(original.SemanticModel.Relationships);
        var connector = Assert.Single(original.VisualModel.VisualStates, visual => visual.SemanticElementId == flow.Id);
        ReconnectBpmnSequenceFlowEndpointCommand Reconnect() => new(fixture.Guard.DocumentId, fixture.Guard.Revision, flow.Id, connector.Id,
            endpoint, endpoint == ConnectorEndpointKind.Source ? flow.SourceId : flow.TargetId,
            (endpoint == ConnectorEndpointKind.Source ? connector.SourceAnchorId : connector.TargetAnchorId)!, A22ToolPeerTask, newAnchor);
        var rejected = await fixture.ExecuteAsync(Reconnect());
        Assert.False(rejected.Commit.HasValue);
        Assert.Contains(rejected.Diagnostics, diagnostic => diagnostic.Code == BpmnEffectiveParticipant.SequenceCrossesParticipant);
        Assert.Same(original, fixture.Snapshot);

        var unassigned = await fixture.ExecuteAsync(new UnassignOrganizationalElementCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            A22ToolPeerTask));
        Assert.True(unassigned.Commit.HasValue, string.Join("; ", unassigned.Diagnostics.Select(diagnostic => diagnostic.Code + ": " + diagnostic.Message)));
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        Assert.True((await fixture.ExecuteAsync(Reconnect())).Commit.HasValue);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var changed = Assert.Single(after.SemanticModel.Relationships);
        Assert.Equal(flow.Id, changed.Id);
        Assert.Equal(flow.Properties, changed.Properties);
        Assert.Equal(endpoint == ConnectorEndpointKind.Source ? A22ToolPeerTask : flow.SourceId, changed.SourceId);
        Assert.Equal(endpoint == ConnectorEndpointKind.Target ? A22ToolPeerTask : flow.TargetId, changed.TargetId);
        Assert.Equal(connector.Id, Assert.Single(after.VisualModel.VisualStates, visual => visual.SemanticElementId == flow.Id).Id);
        Assert.Equal(before.VisualModel.VisualStates.Where(visual => visual.Id != connector.Id),
            after.VisualModel.VisualStates.Where(visual => visual.Id != connector.Id));
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(history + 1, fixture.State.HistoryStatus.EntryCount);
        Assert.Equal(ConnectorRoutingOutcome.Path, Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords()).Outcome);
        await fixture.UndoAsync();
        Assert.Equal(flow, Assert.Single(fixture.Snapshot.SemanticModel.Relationships));
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        await fixture.RedoAsync();
        Assert.Equal(changed, Assert.Single(fixture.Snapshot.SemanticModel.Relationships));
        Assert.Equal(after.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
    }
}
