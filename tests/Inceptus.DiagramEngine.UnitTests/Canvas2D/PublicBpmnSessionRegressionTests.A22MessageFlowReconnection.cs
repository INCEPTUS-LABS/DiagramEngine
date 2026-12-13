using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData(ConnectorEndpointKind.Source)]
    [InlineData(ConnectorEndpointKind.Target)]
    public async Task A22MessageFlowPointerReconnectionUsesCurrentViewAndPreservesOpenPreviewAndHistory(ConnectorEndpointKind endpoint)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var participantTarget = new SemanticElementId("a22:host:peer-participant");
        var participantTargetVisual = new VisualStateId("a22:host:peer-participant-visual");
        var participantTargetAnchor = new ConnectorAnchorId("a22:reconnect:participant-target");
        Assert.True((await fixture.ExecuteAsync(new AddConnectorAnchorCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            participantTargetVisual, participantTargetAnchor, ConnectorAnchorSide.Top, ConnectorAnchorRole.Target, 0))).Commit.HasValue);
        var relationship = new SemanticElementId("a22:reconnect:flow");
        var visual = new VisualStateId("a22:reconnect:flow-visual");
        var created = await fixture.ExecuteAsync(new CreateBpmnMessageFlowCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            relationship, visual, A22ViewTaskId, A22ToolPeerTask, A22SourceAnchor(A22ViewTaskVisualId),
            new ConnectorAnchorId(A22ToolPeerVisual.Value + ":target")));
        Assert.True(created.Commit.HasValue, string.Join("; ", created.Diagnostics.Select(item => item.Message)));
        await fixture.IdleAsync();
        await fixture.SelectAsync(visual);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        var scene = fixture.State.CurrentScene!;
        var endpointRole = endpoint == ConnectorEndpointKind.Source
            ? Canvas2DConnectorEndpointMetadata.StartEndpointRole : Canvas2DConnectorEndpointMetadata.EndEndpointRole;
        var endpointHandle = Assert.Single(scene.Items, item =>
            item.Metadata.TryGetValue(Canvas2DConnectorEndpointMetadata.HandleRole, out var role) && role.TextValue == endpointRole);
        await fixture.PointerAsync(DiagramPointerKind.Down, Center(endpointHandle.Bounds), pointerId: 340);
        var gesture = Assert.IsType<EditorGestureSnapshot>(fixture.State.EditorState.ActiveGesture);
        Assert.Equal(Canvas2DConnectorEndpointReconnectionGestureMetadata.Kind, gesture.Kind);
        var candidateAnchor = endpoint == ConnectorEndpointKind.Source ? A22SourceAnchor(A22ViewParticipantVisualId) : participantTargetAnchor;
        var candidate = Assert.Single(fixture.State.CurrentScene!.Items, item =>
            item.Metadata.TryGetValue(Canvas2DConnectorAnchorMetadata.AnchorId, out var id) && id.TextValue == candidateAnchor.Value);
        var destination = Center(candidate.Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Move, destination, pointerId: 340, buttons: 1);
        Assert.Same(before, fixture.Snapshot);
        var previews = fixture.State.CurrentScene!.Items.Where(item => item.Origin.StableSourceKey?.StartsWith(
            "connector-endpoint-reconnection-preview:", StringComparison.Ordinal) == true).ToArray();
        Assert.Contains(previews, item => item.Style.DashPattern.SequenceEqual([6d, 4d]));
        var decoration = Assert.Single(previews, item => item.Origin.StableSourceKey!.EndsWith(
            endpoint == ConnectorEndpointKind.Source ? ":source-decoration" : ":target-decoration", StringComparison.Ordinal));
        if (endpoint == ConnectorEndpointKind.Source)
            Assert.Equal(Canvas2DSceneGeometryKind.Ellipse, decoration.Geometry.Kind);
        else
        {
            Assert.True(decoration.Geometry.IsClosed);
            Assert.Equal("#ffffff", decoration.Style.Fill);
        }
        await fixture.PointerAsync(DiagramPointerKind.Up, destination, pointerId: 340);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var flow = Assert.Single(after.SemanticModel.Relationships);
        Assert.Equal(endpoint == ConnectorEndpointKind.Source ? A22ViewParticipantId : A22ViewTaskId, flow.SourceId);
        Assert.Equal(endpoint == ConnectorEndpointKind.Target ? participantTarget : A22ToolPeerTask, flow.TargetId);
        Assert.Equal(history + 1, fixture.State.HistoryStatus.EntryCount);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Equal(before.VisualModel.VisualStates.Where(item => item.Id != visual), after.VisualModel.VisualStates.Where(item => item.Id != visual));
        await fixture.UndoAsync();
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
        Assert.Equal(before.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
        await fixture.RedoAsync();
        Assert.Equal(after.SemanticModel.Relationships.AsEnumerable(), fixture.Snapshot.SemanticModel.Relationships);
        Assert.Equal(after.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates);
    }
}
