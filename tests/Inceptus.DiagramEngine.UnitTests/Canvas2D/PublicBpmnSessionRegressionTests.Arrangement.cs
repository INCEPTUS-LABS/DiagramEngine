using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Organizational.Profiles;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("linear")]
    [InlineData("branches")]
    [InlineData("no-merge")]
    [InlineData("cycle")]
    [InlineData("components")]
    [InlineData("multiple-events")]
    public async Task A23AutoArrangeTopologyHistoryPersistenceAndIdempotence(string topology)
    {
        var edges = A23Edges(topology);
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(edges));
        var before = fixture.Snapshot;
        var count = fixture.Session.CaptureState().History.EntryCount;
        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.NotNull(result);
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var after = fixture.Snapshot;
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(count + 1, fixture.Session.CaptureState().History.EntryCount);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        var nodes = after.VisualModel.RoutingScopes!.Value.Single().Geometry.Nodes;
        foreach (var node in nodes)
            foreach (var other in nodes.Where(other => StringComparer.Ordinal.Compare(node.VisualStateId.Value, other.VisualStateId.Value) < 0))
                Assert.False(node.LocalBounds.Intersects(other.LocalBounds));
        foreach (var (source, target) in edges.Where(edge => edge != ("c", "a")))
            Assert.True(A23Bounds(after, source).Left < A23Bounds(after, target).Left, source + " -> " + target);
        Assert.All(after.VisualModel.EnumerateConnectorRoutingRecords(), record => Assert.Equal(ConnectorRoutingOutcome.Path, record.Outcome));
        var plan = BpmnAutoArrangePlanner.Plan(after, [after.SemanticModel.RootScopeId]);
        Assert.True(plan.IsNoChange, string.Join(",", plan.ChangedVisualStateIds));
        await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.Same(after, fixture.Snapshot);
        Assert.Equal(count + 1, fixture.Session.CaptureState().History.EntryCount);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
        var bytes = NativeDocumentSerializer.Export(after);
        var opened = NativeDocumentSerializer.Import(bytes.AsMemory());
        Assert.True(opened.Succeeded);
        Assert.Equal(bytes.ToArray(), NativeDocumentSerializer.Export(opened.Document!).ToArray());
        await using var reopened = await PublicBpmnSessionFixture.CreateAsync(opened.Document!.CaptureSnapshot());
        A23PresentationEqual(after, reopened.Snapshot);
    }

    [Theory]
    [InlineData(ConnectorRoutingType.Automatic, 0)]
    [InlineData(ConnectorRoutingType.Straight, 0)]
    [InlineData(ConnectorRoutingType.Manual, 0)]
    [InlineData(ConnectorRoutingType.Automatic, 25)]
    [InlineData(ConnectorRoutingType.Straight, 25)]
    [InlineData(ConnectorRoutingType.Manual, 25)]
    public async Task A23AutoArrangePreservesModesLabelsAndManualDefinitions(ConnectorRoutingType mode, double distance)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")),
            distance == 0 ? null : new() { PointDistance = distance });
        var connector = fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords().First();
        if (mode != ConnectorRoutingType.Automatic)
            Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                connector.VisualStateId, mode))).Commit.HasValue);
        var placement = new ConnectorLabelPlacement(.4, new VectorD(11, 17));
        Assert.True((await fixture.ExecuteAsync(new MoveLabelCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, connector.VisualStateId, placement))).Commit.HasValue);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.True(result!.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var after = fixture.Snapshot;
        var oldRecord = before.VisualModel.EnumerateConnectorRoutingRecords().Single(record => record.VisualStateId == connector.VisualStateId);
        var newRecord = after.VisualModel.EnumerateConnectorRoutingRecords().Single(record => record.VisualStateId == connector.VisualStateId);
        Assert.Equal(mode, newRecord.RoutingType);
        Assert.Equal(oldRecord.ManualDefinition, newRecord.ManualDefinition);
        Assert.Equal(before.VisualModel.VisualStates.Single(visual => visual.Id == connector.VisualStateId).Properties,
            after.VisualModel.VisualStates.Single(visual => visual.Id == connector.VisualStateId).Properties);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
    }

    [Fact]
    public async Task A23AutoArrangeStalePlanFailsWithoutRevisionOrHistory()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        var plan = BpmnAutoArrangePlanner.Plan(fixture.Snapshot, [fixture.Snapshot.SemanticModel.RootScopeId]);
        Assert.True((await fixture.ExecuteAsync(new UpdateSemanticElementNameCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, new("a"), BpmnSemanticProperties.Name, "Later name"))).Commit.HasValue);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var history = fixture.Session.CaptureState().History;
        Assert.False((await fixture.ExecuteAsync(new BpmnAutoArrangeCommand(plan))).Commit.HasValue);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.Session.CaptureState().History);
    }

    private static (string Source, string Target)[] A23Edges(string topology) => topology switch
    {
        "branches" => [("start", "split"), ("split", "a"), ("split", "b"), ("split", "c"), ("a", "merge"), ("b", "merge"), ("c", "merge"), ("merge", "end")],
        "no-merge" => [("start", "split"), ("split", "a"), ("split", "b"), ("split", "c"), ("a", "d"), ("b", "d"), ("c", "d"), ("d", "end")],
        "cycle" => [("start", "a"), ("a", "b"), ("b", "c"), ("c", "a"), ("c", "end")],
        "components" => [("start1", "a"), ("a", "end1"), ("start2", "b"), ("b", "end2"), ("start3", "c"), ("c", "end3")],
        "multiple-events" => [("start1", "a"), ("start2", "a"), ("a", "end1"), ("a", "end2")],
        _ => [("start", "a"), ("a", "b"), ("b", "end")],
    };

    private static DocumentSnapshot A23Snapshot((string Source, string Target)[] edges)
    {
        var id = new DocumentId("a23:arrange");
        var revision = DocumentRevision.Zero;
        var names = edges.SelectMany(edge => new[] { edge.Source, edge.Target }).Distinct().ToArray();
        var elements = names.Select(name => new SemanticElementSnapshot(new(name), name.StartsWith("start", StringComparison.Ordinal)
            ? BpmnSemanticTypes.StartEvent : name.StartsWith("end", StringComparison.Ordinal) ? BpmnSemanticTypes.EndEvent :
            name is "split" or "merge" ? BpmnSemanticTypes.ExclusiveGateway : BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText(name))])).ToArray();
        var relationships = edges.Select((edge, index) => new SemanticRelationshipSnapshot(new("flow-" + index),
            BpmnSemanticTypes.SequenceFlow, new(edge.Source), new(edge.Target))).ToArray();
        var nodes = elements.Select((element, index) => new VisualStateSnapshot(new("v-" + element.Id.Value), element.Id,
            new PointD(50 + ((names.Length - index) % 4) * 180, 50 + index * 140),
            BpmnSemanticTypes.IsEvent(element.TypeId) ? new SizeD(36, 36) : element.TypeId == BpmnSemanticTypes.ExclusiveGateway ? new SizeD(50, 50) : new SizeD(120 + index * 2, 80),
            VisualPlacementMode.Pinned, connectorAnchors:
                relationships.Where(flow => flow.SourceId == element.Id).Select((flow, order) =>
                    new ConnectorAnchor(new(flow.Id.Value + "-s"), ConnectorAnchorSide.Right, ConnectorAnchorRole.Source, order))
                .Concat(relationships.Where(flow => flow.TargetId == element.Id).Select((flow, order) =>
                    new ConnectorAnchor(new(flow.Id.Value + "-t"), ConnectorAnchorSide.Left, ConnectorAnchorRole.Target, order)))));
        var connectors = relationships.Select(flow => new VisualStateSnapshot(new("v-" + flow.Id.Value), flow.Id, default, default,
            VisualPlacementMode.Automatic, sourceAnchorId: new(flow.Id.Value + "-s"), targetAnchorId: new(flow.Id.Value + "-t")));
        return new(new SemanticModelSnapshot(id, revision, elements, relationships), new VisualModelSnapshot(id, revision, nodes.Concat(connectors)),
            new DocumentMetadataSnapshot(id, revision));
    }

    private static RectD A23Bounds(DocumentSnapshot snapshot, string id) => snapshot.VisualModel.RoutingScopes!.Value
        .SelectMany(scope => scope.Geometry.Nodes).Single(node => node.VisualStateId.Value == "v-" + id).LocalBounds;

    private static void A23PresentationEqual(DocumentSnapshot expected, DocumentSnapshot actual)
    {
        Assert.Equal(expected.VisualModel.VisualStates.AsEnumerable(), actual.VisualModel.VisualStates);
        foreach (var scope in expected.VisualModel.RoutingScopes!.Value)
        {
            var other = actual.VisualModel.RoutingScopes!.Value.Single(item => item.ScopeId == scope.ScopeId);
            Assert.Equal(scope.Geometry, other.Geometry);
            Assert.Equal(scope.Connectors.Select(record => record.VisualStateId), other.Connectors.Select(record => record.VisualStateId));
            foreach (var record in scope.Connectors)
                Assert.Equal(record, other.Connectors.Single(candidate => candidate.VisualStateId == record.VisualStateId));
        }
        Assert.Equal(expected.VisualModel.RoutingScopes!.Value.AsEnumerable(), actual.VisualModel.RoutingScopes!.Value);
        Assert.Equal(expected.VisualModel.DocumentRoutingStates.AsEnumerable(), actual.VisualModel.DocumentRoutingStates);
    }
    [Fact]
    public async Task A23AutoArrangePoolExpansionPreservesLaneAndBlockOrder()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.True(result!.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var after = fixture.Snapshot;
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.Equal(before.VisualModel.ProfileElementPresentations.AsEnumerable(), after.VisualModel.ProfileElementPresentations);
        var old = before.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        var current = after.VisualModel.RoutingScopes!.Value.Single().Geometry.Regions;
        Assert.Equal(old.OrderBy(region => region.ContentBounds!.Value.Top).Select(region => region.Id),
            current.OrderBy(region => region.ContentBounds!.Value.Top).Select(region => region.Id));
        Assert.Equal(current.Single(region => region.ContainerSemanticElementId?.Value == "sales").ContentBounds!.Value.Bottom,
            current.Single(region => region.ContainerSemanticElementId?.Value == "warehouse").ContentBounds!.Value.Top);
        Assert.Equal(old.Select(region => region.ExpandedHeight), current.Select(region => region.ExpandedHeight));
        await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.Same(after, fixture.Snapshot);
    }

    private static DocumentSnapshot A22PoolSnapshot(SemanticTypeId? sourceType = null)
    {
        var id = new DocumentId("a22:pool-diagram");
        var revision = DocumentRevision.Zero;
        var company = new SemanticElementSnapshot(new("company"), BpmnSemanticTypes.Participant,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText("Company A"))], containmentKind: SemanticElementContainmentKind.Document);
        string[] names = ["sales", "warehouse", "supplier", "supplier2"];
        var pools = names.Select(name =>
            new SemanticElementSnapshot(new(name), OrganizationalSemanticTypes.Pool,
                new[] { new KeyValuePair<string, PropertyValue>(OrganizationalSemanticProperties.Name, PropertyValue.FromText(name)) }
                    .Concat(name is "sales" or "warehouse" ? [new(OrganizationalSemanticProperties.ParticipantId, PropertyValue.FromText("company"))] : []))).ToArray();
        var tasks = pools.Select(pool => new SemanticElementSnapshot(new(pool.Id.Value + "-task"),
            pool.Id.Value == "sales" ? sourceType ?? BpmnSemanticTypes.Task : BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, PropertyValue.FromText(pool.Id.Value + " task"))])).ToArray();
        var semantic = new SemanticModelSnapshot(id, revision, pools.Concat(tasks).Prepend(company),
            modelProfiles: new ModelProfileStateSnapshot([OrganizationalModelProfile.Id]),
            profileAssignments: tasks.Select(task => new ModelProfileElementAssignmentSnapshot(OrganizationalModelProfile.Id,
                task.Id, new(task.Id.Value.Replace("-task", "", StringComparison.Ordinal)))));
        var visual = new VisualModelSnapshot(id, revision, tasks.Select(task => new VisualStateSnapshot(new(task.Id.Value + "-visual"),
            task.Id, new(80, 35), new(120, 80), VisualPlacementMode.Pinned)),
            pools.Select((pool, index) => new ModelProfileElementPresentationSnapshot(OrganizationalModelProfile.Id, pool.Id, index)));
        return new(semantic, visual, new DocumentMetadataSnapshot(id, revision));
    }
}
