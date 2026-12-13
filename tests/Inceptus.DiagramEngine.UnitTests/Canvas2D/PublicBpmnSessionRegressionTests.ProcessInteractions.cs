using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Presentation;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Commands;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    private static readonly VisualStateId A22ProcessFlowVisual = new("a22:process-flow:visual");

    [Fact]
    public async Task A22SavedProcessRegionOffsetIsIncludedInInverseNodeEditingCoordinates()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var root = fixture.Snapshot.SemanticModel.RootScopeId;
        var before = fixture.Snapshot;
        var scope = before.VisualModel.RoutingScopes!.Value.Single(state => state.ScopeId == root);
        var savedNode = scope.Geometry.Nodes.Single(node => node.VisualStateId == A22ViewTaskVisualId);
        var region = scope.Geometry.Regions.Single(value => value.Id == savedNode.RegionId);
        var transform = region.LocalToScopeTransform!.Value;
        var regionOffset = new VectorD(transform.OffsetX, transform.OffsetY);
        Assert.NotEqual(new VectorD(0d, 0d), regionOffset);
        var scene = fixture.State.CurrentScene!;
        var body = A22ViewBody(scene, A22ViewTaskId);
        Assert.Equal(savedNode.LocalBounds.Translate(regionOffset), body.Bounds);
        Assert.Equal(savedNode.LocalBounds, body.MapPresentationToLocal(body.Bounds));
        Assert.Same(before, fixture.Snapshot);

        var start = Center(body.Bounds);
        var end = start + new VectorD(20d, 30d);
        await fixture.PointerAsync(DiagramPointerKind.Down, start, pointerId: 224);
        await fixture.PointerAsync(DiagramPointerKind.Move, end, pointerId: 224, buttons: 1);
        await fixture.PointerAsync(DiagramPointerKind.Up, end, pointerId: 224);
        await fixture.IdleAsync();

        var changed = fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == A22ViewTaskVisualId);
        Assert.Equal(new PointD(70d, 90d), changed.Position);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), fixture.Snapshot.SemanticModel.ProfileAssignments);
        await fixture.UndoAsync();
        Assert.Equal(new PointD(50d, 60d), fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == A22ViewTaskVisualId).Position);
        Assert.Equal(body.Bounds, A22ViewBody(fixture.State.CurrentScene!, A22ViewTaskId).Bounds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22ProcessNavigationHistoryRetainsPoolPresentationAndExactScope(bool redo)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var peer = new DocumentScopeId("a22:host:peer");
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(peer), fixture.View)).Status);
        await fixture.IdleAsync();
        if (redo) await fixture.UndoAsync();
        var document = fixture.Snapshot;
        var entries = fixture.State.HistoryStatus.EntryCount;

        if (redo) await fixture.RedoAsync(); else await fixture.UndoAsync();
        var state = fixture.State;
        var target = redo ? peer : fixture.Snapshot.SemanticModel.RootScopeId;
        Assert.Equal(new ProcessScopePresentationContext(target), state.PresentationContext);
        Assert.Equal(target, state.ActiveScopeId);
        Assert.Equal(redo ? 0 : 6, state.ProjectedGraph!.Nodes.Length);
        Assert.Equal(entries, state.HistoryStatus.EntryCount);
        Assert.Same(document, fixture.Snapshot);
    }

    [Fact]
    public async Task A22ComposedProcessRouteKeepsScopeOwnershipAndEditsBendsInLocalCoordinates()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ProcessConnectorSnapshot());
        Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId,
            fixture.Guard.Revision, A22ProcessFlowVisual, ConnectorRoutingType.Manual))).Commit.HasValue);
        await fixture.IdleAsync();
        var record = A22ProcessRoute(fixture.Snapshot);
        var bend = new PointD(240d, 190d);
        Assert.True((await fixture.ExecuteAsync(new UpdateConnectionRouteCommand(fixture.Guard.DocumentId,
            fixture.Guard.Revision, A22ProcessFlowVisual, [record.Path[0], bend, record.Path[^1]]))).Commit.HasValue);
        await fixture.IdleAsync();
        var process = fixture.Snapshot;
        await fixture.SelectAsync(A22ProcessFlowVisual);
        await fixture.IdleAsync();

        Assert.Same(process, fixture.Snapshot);
        Assert.Empty(process.VisualModel.DocumentRoutingStates);
        var scene = fixture.State.CurrentScene!;
        var connector = Assert.Single(scene.Items, item => item.Origin.VisualStateId == A22ProcessFlowVisual &&
            item.ConnectorPresentationMapping is not null && item.Layer == Canvas2DSceneLayer.Connector &&
            item.Id == Canvas2DSceneObjectIdentity.ForProjected(fixture.State.ProjectedGraph!.Edges.Single().Id, "connector"));
        Assert.Equal(A22ProcessRoute(process).Path.AsEnumerable(), connector.ConnectorPresentationMapping!.CanonicalEditablePath);
        var translation = new VectorD(0d, 0d);
        Assert.Equal(A22ProcessRoute(process).Path.Select(point => point + translation),
            Canvas2DConnectorPathMetadata.ResolveEditable(connector));
        var handle = Assert.Single(scene.Items, item => item.Origin.VisualStateId == A22ProcessFlowVisual &&
            item.Metadata.ContainsKey(Canvas2DRouteGestureMetadata.BendIndex));
        var start = Center(handle.Bounds);
        Assert.Equal(bend + translation, start);
        var end = start + new VectorD(20d, 30d);
        await fixture.PointerAsync(DiagramPointerKind.Down, start, pointerId: 223);
        await fixture.PointerAsync(DiagramPointerKind.Move, end, pointerId: 223, buttons: 1);
        await fixture.PointerAsync(DiagramPointerKind.Up, end, pointerId: 223);
        await fixture.IdleAsync();

        var changed = fixture.Snapshot;
        Assert.Equal(bend + new VectorD(20d, 30d), A22ProcessRoute(changed).Path[1]);
        Assert.Empty(changed.VisualModel.DocumentRoutingStates);
        Assert.Equal(process.SemanticModel.ScopeMemberships.AsEnumerable(), changed.SemanticModel.ScopeMemberships);
        await fixture.UndoAsync();
        Assert.Equal(bend, A22ProcessRoute(fixture.Snapshot).Path[1]);
        Assert.Equal(A22ViewContext, fixture.State.PresentationContext);
    }

    private static ConnectorRoutingRecord A22ProcessRoute(DocumentSnapshot snapshot) =>
        snapshot.VisualModel.RoutingScopes!.Value.SelectMany(scope => scope.Connectors)
            .Single(record => record.VisualStateId == A22ProcessFlowVisual);

    private static DocumentSnapshot A22ProcessConnectorSnapshot()
    {
        var source = A22ViewSnapshot();
        var next = new SemanticElementId("a22:process-flow:next");
        var flow = new SemanticElementId("a22:process-flow");
        var semantic = new SemanticModelSnapshot(source.DocumentId, source.Revision,
            source.SemanticModel.Elements.Append(BpmnSemanticFactory.CreateTask(next, "NEXT", "Next", 3)),
            [BpmnSemanticFactory.CreateSequenceFlow(flow, A22ViewTaskId, next)],
            source.SemanticModel.NestedScopes, source.SemanticModel.ScopeMemberships,
            source.SemanticModel.ModelProfiles, source.SemanticModel.ProfileAssignments.Append(
                new(Inceptus.DiagramEngine.Organizational.Profiles.OrganizationalModelProfile.Id, next, A22ViewPoolId)));
        var visuals = new VisualModelSnapshot(source.DocumentId, source.Revision,
            source.VisualModel.VisualStates.Concat([
                new VisualStateSnapshot(new VisualStateId("a22:process-flow:next:visual"), next,
                    new PointD(350d, 60d), new SizeD(120d, 80d), VisualPlacementMode.Pinned),
                new VisualStateSnapshot(A22ProcessFlowVisual, flow, default, default, VisualPlacementMode.Automatic)]));
        return new DocumentSnapshot(semantic, visuals, source.Metadata);
    }
}
