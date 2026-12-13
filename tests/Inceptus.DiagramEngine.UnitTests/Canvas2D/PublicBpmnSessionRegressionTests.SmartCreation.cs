using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Placement;
using Inceptus.DiagramEngine.Bpmn.Toolbox;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("task")]
    [InlineData("user-task")]
    [InlineData("manual-task")]
    [InlineData("service-task")]
    [InlineData("send-task")]
    [InlineData("receive-task")]
    [InlineData("sub-process")]
    [InlineData("exclusive-gateway")]
    [InlineData("parallel-gateway")]
    [InlineData("inclusive-gateway")]
    [InlineData("event-based-gateway")]
    [InlineData("message-catch-event")]
    [InlineData("message-throw-event")]
    [InlineData("timer-catch-event")]
    [InlineData("signal-catch-event")]
    [InlineData("signal-throw-event")]
    [InlineData("end-event")]
    public async Task A24ConcreteCreationOneCommitExactUndoRedoAndPersistence(string item)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var before = fixture.Snapshot;
        var candidate = Assert.Single(BpmnSmartNextCatalog.GetCandidates(before, new("source"), before.SemanticModel.RootScopeId), candidate => candidate.ItemId.Value == "bpmn:toolbox:" + item);
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: candidate.ItemId.Value);
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        var after = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        var selected = Assert.Single(fixture.SelectionIds);
        var visual = Assert.Single(after.VisualModel.VisualStates, visual => visual.Id == selected);
        var target = Assert.Single(after.SemanticModel.Elements, element => element.Id == visual.SemanticElementId);
        Assert.Equal(candidate.ElementTypeId, target.TypeId);
        Assert.False(target.Properties.ContainsKey(BpmnSemanticProperties.Description));
        if (BpmnSemanticTypes.IsEvent(target.TypeId))
        {
            Assert.True(!target.Properties.TryGetValue(BpmnSemanticProperties.Name, out var name) ||
                string.IsNullOrEmpty(name.TextValue));
        }
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(),
            after.SemanticModel.Elements.Where(element => element.Id != target.Id));
        Assert.Equal(before.SemanticModel.RootScopeId, after.SemanticModel.GetScope(target.Id).Id);
        Assert.True(visual.Position.X > before.VisualModel.VisualStates.Single().Position.X);
        Assert.Null(OrganizationalSemantics.GetOwningPoolId(after.SemanticModel, target.Id));
        var flow = Assert.Single(after.SemanticModel.Relationships);
        Assert.Equal(BpmnSemanticTypes.SequenceFlow, flow.TypeId);
        Assert.Equal(new SemanticElementId("source"), flow.SourceId);
        Assert.Equal(target.Id, flow.TargetId);
        Assert.Equal(ConnectorRoutingOutcome.Path, Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords()).Outcome);
        Assert.Equal(selected, Assert.Single(fixture.SelectionIds));
        var exported = NativeDocumentSerializer.Export(after);
        var imported = NativeDocumentSerializer.Import(exported.AsMemory());
        Assert.True(imported.Succeeded);
        Assert.Equal(exported.ToArray(), NativeDocumentSerializer.Export(imported.Document!).ToArray());
        await fixture.UndoAsync();
        var undone = fixture.Snapshot;
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), undone.SemanticModel.Elements);
        Assert.Empty(undone.SemanticModel.Relationships);
        A23PresentationEqual(before, undone);
        Assert.DoesNotContain(selected, fixture.SelectionIds);
        await fixture.RedoAsync();
        var redone = fixture.Snapshot;
        Assert.Equal(after.SemanticModel.Elements.AsEnumerable(), redone.SemanticModel.Elements);
        Assert.Equal(after.SemanticModel.Relationships.AsEnumerable(), redone.SemanticModel.Relationships);
        A23PresentationEqual(after, redone);
    }

    [Fact]
    public async Task A24ContinuousCreationAndContextFiltering()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        foreach (var item in new[] { "task", "exclusive-gateway", "task", "end-event" })
        {
            var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:" + item);
            Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
            Assert.Single(fixture.SelectionIds);
        }
        Assert.False(await fixture.IsActionAvailableAsync("bpmn:smart-next"));
        Assert.Equal(4, fixture.Snapshot.SemanticModel.RelationshipCount);
        Assert.Equal(4, fixture.Session.CaptureState().History.EntryCount);
        var saved = fixture.Snapshot;
        var imported = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(saved).AsMemory());
        Assert.True(imported.Succeeded);
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(imported.Document!.CaptureSnapshot());
        Assert.Empty(reopened.SelectionIds);
        Assert.Equal(saved.SemanticModel.Elements.AsEnumerable(), reopened.Snapshot.SemanticModel.Elements);
        A23PresentationEqual(saved, reopened.Snapshot);
    }

    [Fact]
    public async Task A24EventGatewayUsesSemanticRulesAndRejectsInvalidDirectRequest()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(BpmnSemanticTypes.EventBasedGateway));
        await fixture.SelectAsync(new VisualStateId("v-source"));
        var candidates = BpmnSmartNextCatalog.GetCandidates(fixture.Snapshot, new("source"), fixture.Snapshot.SemanticModel.RootScopeId);
        var actions = await fixture.ActionsAsync(fixture.Target(new("v-source")));
        Assert.Equal(candidates.Select(c => c.ItemId.Value).Order(), actions.Where(a => a.Key.ActionId == "bpmn:smart-next" && a.Available).Select(a => a.Key.VariantKey).Order());
        Assert.Equal(4, candidates.Length);
        Assert.All(candidates, item => Assert.Contains(item.ElementTypeId, new[] { BpmnSemanticTypes.MessageCatchEvent,
            BpmnSemanticTypes.TimerCatchEvent, BpmnSemanticTypes.SignalCatchEvent, BpmnSemanticTypes.ReceiveTask }));
        var before = fixture.Snapshot;
        Assert.DoesNotContain(actions, a => a.Key.ActionId == "bpmn:smart-next" && a.Key.VariantKey == "bpmn:toolbox:task" && a.Available);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(new VisualStateId("v-source"), Assert.Single(fixture.SelectionIds));
        Assert.Equal(0, fixture.Session.CaptureState().History.EntryCount);
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:receive-task");
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        await fixture.SelectAsync(new VisualStateId("v-source"));
        Assert.DoesNotContain(BpmnSmartNextCatalog.GetCandidates(fixture.Snapshot, new("source"), fixture.Snapshot.SemanticModel.RootScopeId), item => item.ElementTypeId == BpmnSemanticTypes.MessageCatchEvent);
    }

    [Theory]
    [InlineData("sales-task-visual")]
    [InlineData("warehouse-task-visual")]
    [InlineData("supplier-task-visual")]
    public async Task A24PoolAndLaneInheritanceExpansionAndUndo(string id)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        await fixture.SelectAsync(new VisualStateId(id));
        var before = fixture.Snapshot;
        var original = before.VisualModel.VisualStates.Single(visual => visual.Id.Value == id);
        var pool = OrganizationalSemantics.GetOwningPoolId(before.SemanticModel, original.SemanticElementId);
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        var after = fixture.Snapshot;
        var target = after.SemanticModel.Elements.Single(element => !before.SemanticModel.Elements.Any(prior => prior.Id == element.Id));
        Assert.Equal(pool, OrganizationalSemantics.GetOwningPoolId(after.SemanticModel, target.Id));
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements.Where(element => element.Id != target.Id));
        foreach (var prior in before.VisualModel.VisualStates)
            Assert.Equal(prior.Position, after.VisualModel.VisualStates.Single(visual => visual.Id == prior.Id).Position);
        var regions = after.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        Assert.Equal(regions.Single(region => region.ContainerSemanticElementId?.Value == "sales").ContentBounds!.Value.Bottom,
            regions.Single(region => region.ContainerSemanticElementId?.Value == "warehouse").ContentBounds!.Value.Top);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
    }

    [Fact]
    public async Task A24BranchesDoNotMoveExistingNodesAndUseFreeTracks()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(BpmnSemanticTypes.ExclusiveGateway));
        for (var index = 0; index < 3; index++)
        {
            await fixture.SelectAsync(new VisualStateId("v-source"));
            var before = fixture.Snapshot;
            var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
            Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
            var after = fixture.Snapshot;
            foreach (var prior in before.VisualModel.VisualStates)
                Assert.Equal(prior.Position, after.VisualModel.VisualStates.Single(visual => visual.Id == prior.Id).Position);
            var nodes = after.VisualModel.RoutingScopes!.Value.Single().Geometry.Nodes;
            foreach (var first in nodes)
                Assert.DoesNotContain(nodes, second => first.VisualStateId != second.VisualStateId && first.LocalBounds.Intersects(second.LocalBounds));
            var source = after.VisualModel.VisualStates.Single(visual => visual.Id.Value == "v-source");
            foreach (var side in source.ConnectorAnchors.GroupBy(anchor => anchor.Side))
            {
                var remotePositions = side.OrderBy(anchor => anchor.Order).Select(anchor =>
                {
                    var connector = after.VisualModel.VisualStates.Single(visual => visual.SourceAnchorId == anchor.Id);
                    var flow = after.SemanticModel.Relationships.Single(flow => flow.Id == connector.SemanticElementId);
                    var target = after.VisualModel.VisualStates.Single(visual => visual.SemanticElementId == flow.TargetId);
                    return side.Key is ConnectorAnchorSide.Left or ConnectorAnchorSide.Right ? target.Position.Y : target.Position.X;
                }).ToArray();
                Assert.Equal(remotePositions.Order(), remotePositions);
            }
        }
    }

    [Fact]
    public async Task A24AutoPointsRetainsNodeGeometryIdentitiesAndIsIdempotent()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("branches")));
        await fixture.SelectAsync(new VisualStateId("v-split"));
        var before = fixture.Snapshot;
        Assert.True(await fixture.IsActionAvailableAsync("bpmn:auto-points"));
        var result = await fixture.InvokeAsync("bpmn:auto-points", selected: true);
        Assert.NotNull(result);
        Assert.True(result.Commit.HasValue || !result.Diagnostics.Any(diagnostic => diagnostic.Severity == Inceptus.DiagramEngine.Contracts.Diagnostics.DiagnosticSeverity.Error), string.Join(";", result.Diagnostics));
        var after = fixture.Snapshot;
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        foreach (var visual in before.VisualModel.VisualStates)
        {
            var current = after.VisualModel.VisualStates.Single(item => item.Id == visual.Id);
            Assert.Equal(visual.Position, current.Position); Assert.Equal(visual.Size, current.Size);
            Assert.Equal(visual.ConnectorAnchors.Select(anchor => anchor.Id).OrderBy(id => id.Value), current.ConnectorAnchors.Select(anchor => anchor.Id).OrderBy(id => id.Value));
            if (visual.Id.Value != "v-split") Assert.Equal(visual, current);
        }
        Assert.True(BpmnAutoPointsPlanner.Plan(after, new("v-split")).IsNoChange);
        await fixture.InvokeAsync("bpmn:auto-points", selected: true);
        Assert.Same(after, fixture.Snapshot);
        if (result.Commit.HasValue)
        {
            await fixture.UndoAsync(); A23PresentationEqual(before, fixture.Snapshot);
            await fixture.RedoAsync(); A23PresentationEqual(after, fixture.Snapshot);
        }
    }

}
