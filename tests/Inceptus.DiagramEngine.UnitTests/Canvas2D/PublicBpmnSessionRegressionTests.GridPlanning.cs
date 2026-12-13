using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Tests.Support;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Bpmn.Visuals;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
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
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(40)]
    public async Task GridStage2DemoMixedEventAndTaskPoolsAreIdempotentAfterSmartCreate(double distance)
    {
        var initial = await Inceptus.DiagramEngine.Demo.Demo.BpmnPoolDemoStartupDocumentProvider.GetInitialDocumentAsync();
        var grid = new GridSettings { PointDistance = distance };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(initial.CaptureSnapshot(), grid);

        await fixture.SelectAsync(new VisualStateId("demo:pools:visual:prepare"));
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));

        var after = fixture.Snapshot;
        AssertGridStage2Centers(after, grid);
        var next = BpmnAutoArrangePlanner.Plan(after, [after.SemanticModel.RootScopeId], grid);
        Assert.True(next.IsNoChange, string.Join("; ", next.Positions.Select(pair => pair.Key.Value + ": " +
            after.VisualModel.VisualStates.Single(visual => visual.Id == pair.Key).Position + " -> " + pair.Value)));
        for (var repeat = 0; repeat < 3; repeat++)
        {
            await fixture.InvokeAsync("bpmn:auto-arrange");
            Assert.Same(after, fixture.Snapshot);
        }
    }

    [Theory]
    [InlineData(25)]
    [InlineData(40)]
    public async Task GridStage2ActiveSubProcessUsesItsOwnCoordinatesAndPreservesParent(double distance)
    {
        var initial = A24Snapshot(BpmnSemanticTypes.SubProcess);
        var nested = new DocumentScopeId("grid:nested");
        var child = new SemanticElementSnapshot(new("child"), BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("Child"))]);
        var semantic = new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            initial.SemanticModel.Elements.Append(child), [], [new(nested, initial.SemanticModel.RootScopeId, new("source"))], [new(child.Id, nested)]);
        var visual = new VisualModelSnapshot(initial.DocumentId, initial.Revision, initial.VisualModel.VisualStates.Append(
            new(new("v-child"), child.Id, new(120, 250), new(120, 80), VisualPlacementMode.Pinned)));
        var grid = new GridSettings { PointDistance = distance };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(semantic, visual, initial.Metadata), grid);

        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Navigation.NavigateAsync(new NavigationIntent.OpenScope(nested), fixture.View)).Status);
        await fixture.SelectAsync(new VisualStateId("v-child"));

        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var created = fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == fixture.State.EditorState.Selection.Single());
        Assert.Equal(nested, fixture.Snapshot.SemanticModel.GetScope(created.SemanticElementId).Id);
        AssertGridStage2Centers(fixture.Snapshot, grid, [created.Id]);
        result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var after = fixture.Snapshot;
        AssertGridStage2Centers(after, grid, [created.Id, new("v-child")]);
        Assert.Equal(before.VisualModel.RoutingScopes!.Value.Single(scope => scope.ScopeId == before.SemanticModel.RootScopeId),
            after.VisualModel.RoutingScopes!.Value.Single(scope => scope.ScopeId == before.SemanticModel.RootScopeId));
        Assert.Equal(before.VisualModel.VisualStates.Single(visual => visual.Id.Value == "v-source"),
            after.VisualModel.VisualStates.Single(visual => visual.Id.Value == "v-source"));
        await fixture.UndoAsync();
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
    }

    [Theory]
    [InlineData(ConnectorRoutingType.Automatic)]
    [InlineData(ConnectorRoutingType.Straight)]
    [InlineData(ConnectorRoutingType.Manual)]
    public async Task GridStage2SmartCreateRetainsUnrelatedRoutesAndManualBends(ConnectorRoutingType mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), new GridSettings { PointDistance = 25 });

        await fixture.SelectAsync(new VisualStateId("v-source"));
        for (var index = 0; index < 2; index++) Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task")).Commit.HasValue);

        var first = fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords().First();
        if (mode != ConnectorRoutingType.Automatic)
            Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, first.VisualStateId, mode))).Commit.HasValue);
        await fixture.IdleAsync();
        if (mode == ConnectorRoutingType.Manual)
        {
            var route = fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords().Single(record => record.VisualStateId == first.VisualStateId);
            Assert.True((await fixture.ExecuteAsync(new UpdateConnectionRouteCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
                first.VisualStateId, [route.Path[0], new(281, 357), new(317, 357), route.Path[^1]]))).Commit.HasValue);
            await fixture.IdleAsync();
        }
        var before = fixture.Snapshot;
        var retained = before.VisualModel.EnumerateConnectorRoutingRecords().Single(record => record.VisualStateId == first.VisualStateId);
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var after = fixture.Snapshot;
        Assert.Equal(retained, after.VisualModel.EnumerateConnectorRoutingRecords().Single(record => record.VisualStateId == first.VisualStateId));
        await fixture.UndoAsync(); A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync(); A23PresentationEqual(after, fixture.Snapshot);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GridStage2SmartChecksCollisionAfterSnappingAndBoundsItsSearch(bool blocked)
    {
        var initial = A24Snapshot();
        var obstacle = new SemanticElementSnapshot(new("obstacle"), BpmnSemanticTypes.Task,
            [new(BpmnSemanticProperties.Name, Inceptus.DiagramEngine.Contracts.Properties.PropertyValue.FromText("Obstacle"))]);
        var snapshot = new DocumentSnapshot(new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            initial.SemanticModel.Elements.Append(obstacle)), new VisualModelSnapshot(initial.DocumentId, initial.Revision,
            initial.VisualModel.VisualStates.Append(new(new("v-obstacle"), obstacle.Id,
                blocked ? new(320, 0) : new(450, 260), blocked ? new(500, 10000) : new(120, 80), VisualPlacementMode.Pinned))), initial.Metadata);
        var grid = new GridSettings { PointDistance = 25 };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(snapshot, grid);

        await fixture.SelectAsync(new VisualStateId("v-source"));

        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        if (blocked)
        {
            Assert.False(result.Commit.HasValue);
            Assert.Same(before, fixture.Snapshot);
            Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
        }
        else
        {
            Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
            var created = fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == fixture.State.EditorState.Selection.Single());
            Assert.Equal(new PointD(340, 110), created.Position);
            AssertGridStage2NoOverlaps(fixture.Snapshot);
        }
    }

    [Fact]
    public async Task GridStage2PlansRetainCapturedSettingsWhenPreferencesChangeBeforeCommit()
    {
        var initial = A24Snapshot();
        var composition = await NativeBpmnTestPipeline.CreateAsync(initial);
        var grid = new GridSettings { PointDistance = 25 };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(initial, grid);

        var before = fixture.Snapshot;
        var captured = grid;
        var smart = await new BpmnSmartCreatePlanner(composition.Configuration.CommandHandlers, composition.Configuration.CommandValidators)
            .PlanAsync(before, new("v-source"), new("bpmn:toolbox:task"), composition.DocumentCreationIdentityProvider, captured);
        grid = new() { SnapToGrid = false, PointDistance = 40 };
        Assert.Equal(OperationStatus.Succeeded, (await fixture.Session.Presentation.SetPreferencesAsync(new(grid), fixture.View)).Status);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
        Assert.True((await fixture.ExecuteAsync(smart)).Commit.HasValue);
        await fixture.IdleAsync();
        AssertGridStage2Centers(fixture.Snapshot, captured, [smart.CreatedVisualStateId]);
        var arrange = BpmnAutoArrangePlanner.Plan(fixture.Snapshot, [before.SemanticModel.RootScopeId], captured);
        grid = new() { PointDistance = 10 };
        Assert.True((await fixture.ExecuteAsync(new BpmnAutoArrangeCommand(arrange))).Commit.HasValue);
        await fixture.IdleAsync();
        AssertGridStage2Centers(fixture.Snapshot, captured, [.. fixture.Snapshot.VisualModel.VisualStates
            .Where(visual => fixture.Snapshot.SemanticModel.TryGetElement(visual.SemanticElementId, out _)).Select(visual => visual.Id)]);
    }

    [Theory]
    [InlineData("BPMN.ExclusiveGateway")]
    [InlineData("BPMN.ParallelGateway")]
    [InlineData("BPMN.InclusiveGateway")]
    public async Task GridStage2GatewayTypesPreserveBranchesAndMerge(string type)
    {
        var initial = A23Snapshot(A23Edges("branches"));
        var semantic = new SemanticModelSnapshot(initial.DocumentId, initial.Revision,
            initial.SemanticModel.Elements.Select(element => element.Id.Value is "split" or "merge"
                ? new SemanticElementSnapshot(element.Id, new(type), element.Properties) : element), initial.SemanticModel.Relationships);
        var grid = new GridSettings { PointDistance = 40 };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(semantic, initial.VisualModel, initial.Metadata), grid);

        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var after = fixture.Snapshot;
        Assert.Equal(semantic.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(semantic.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        AssertGridStage2Centers(after, grid);
        AssertGridStage2NoOverlaps(after);
        var branches = new[] { A23Bounds(after, "a"), A23Bounds(after, "b"), A23Bounds(after, "c") }.OrderBy(bounds => bounds.Top).ToArray();
        Assert.Equal(branches[0].X + branches[0].Width / 2, branches[1].X + branches[1].Width / 2);
        for (var index = 1; index < branches.Length; index++) Assert.True(branches[index].Top - branches[index - 1].Bottom >= 60);
    }

    [Theory]
    [InlineData(10, true, .5)]
    [InlineData(20, false, 1)]
    [InlineData(25, true, 2)]
    [InlineData(40, false, .75)]
    [InlineData(500, false, 1)]
    [InlineData(1e-300, false, 1)]
    public async Task GridStage2SmartCreateUsesDisplayedCenterAndAtomicHistory(double distance, bool show, double zoom)
    {
        var grid = new GridSettings { PointDistance = distance, ShowGrid = show };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), grid);

        await fixture.SetViewportAsync(zoom, new(43, -17));
        await fixture.SelectAsync(new VisualStateId("v-source"));

        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var after = fixture.Snapshot;
        var created = after.SemanticModel.Elements.Single(element => !before.SemanticModel.Elements.Contains(element));
        var body = after.VisualModel.VisualStates.Single(visual => visual.SemanticElementId == created.Id);
        AssertGridStage2Centers(after, grid);
        Assert.True(body.Position.X >= 320);
        if (distance == 20) Assert.Equal(new PointD(320, 260), body.Position); // Y=290 midpoint -> 300.
        Assert.Equal(history + 1, fixture.State.HistoryStatus.EntryCount);
        Assert.Equal(before.Revision.Increment(), after.Revision);
        var flow = Assert.Single(after.SemanticModel.Relationships);
        Assert.Equal(new SemanticElementId("source"), flow.SourceId);
        Assert.Equal(created.Id, flow.TargetId);
        Assert.Equal(body.Id, Assert.Single(fixture.State.EditorState.Selection));
        Assert.Contains(await fixture.ActionsAsync(fixture.Target(body.Id)), action => action.Key.ActionId == "bpmn:smart-next");
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync();
        A23PresentationEqual(after, fixture.Snapshot);
        var reopened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(after).AsMemory());
        Assert.True(reopened.Succeeded);
        A23PresentationEqual(after, reopened.Document!.CaptureSnapshot());
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    [InlineData(25)]
    [InlineData(40)]
    [InlineData(500)]
    public async Task GridStage2SmartBranchesChooseDeterministicFreeTracks(double distance)
    {
        async Task<PointD[]> Create()
        {
            var grid = new GridSettings { PointDistance = distance };
            await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(BpmnSemanticTypes.ExclusiveGateway), grid);

            var positions = new List<PointD>();
            for (var index = 0; index < 3; index++)
            {
                await fixture.SelectAsync(new VisualStateId("v-source"));
                var before = fixture.Snapshot;
                var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
                Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
                var after = fixture.Snapshot;
                foreach (var prior in before.VisualModel.VisualStates)
                    Assert.Equal(prior.Position, after.VisualModel.VisualStates.Single(item => item.Id == prior.Id).Position);
                AssertGridStage2Centers(after, grid);
                AssertGridStage2NoOverlaps(after);
                positions.Add(after.VisualModel.VisualStates.Single(item => item.Id ==
                    fixture.State.EditorState.Selection.Single()).Position);
            }
            return [.. positions];
        }
        Assert.Equal(await Create(), await Create());
    }

    [Theory]
    [InlineData("sales-task-visual", 20)]
    [InlineData("warehouse-task-visual", 25)]
    [InlineData("supplier-task-visual", 40)]
    public async Task GridStage2SmartCreateInheritsPoolAndLaneWithNonzeroFrame(string source, double distance)
    {
        var grid = new GridSettings { PointDistance = distance, ShowGrid = false };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot(), grid);

        await fixture.SelectAsync(new VisualStateId(source));

        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var after = fixture.Snapshot;
        var created = after.SemanticModel.Elements.Single(element => !before.SemanticModel.Elements.Contains(element));
        var original = before.VisualModel.VisualStates.Single(visual => visual.Id.Value == source);
        Assert.Equal(OrganizationalSemantics.GetOwningPoolId(before.SemanticModel, original.SemanticElementId),
            OrganizationalSemantics.GetOwningPoolId(after.SemanticModel, created.Id));
        AssertGridStage2Centers(after, grid, [after.VisualModel.VisualStates.Single(visual => visual.SemanticElementId == created.Id).Id]);
        await fixture.UndoAsync(); A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync(); A23PresentationEqual(after, fixture.Snapshot);
    }

    public static IEnumerable<object[]> GridStage2Arrangements()
    {
        string[] topologies = ["linear", "branches", "no-merge", "cycle", "components", "multiple-events"];
        double[] distances = [10, 20, 25, 40];
        return from topology in topologies from distance in distances select new object[] { topology, distance };
    }

    [Theory]
    [MemberData(nameof(GridStage2Arrangements))]
    [InlineData("linear", .1)]
    [InlineData("linear", 13.3)]
    [InlineData("linear", 1e-300)]
    [InlineData("linear", 500)]
    public async Task GridStage2AutoArrangePlansSpacingTopologyHistoryAndNoDrift(string topology, double distance)
    {
        var grid = new GridSettings { PointDistance = distance, ShowGrid = false };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges(topology)), grid);

        await fixture.SetViewportAsync(.75, new(-27, 53));

        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics));
        var after = fixture.Snapshot;
        AssertGridStage2Centers(after, grid);
        AssertGridStage2NoOverlaps(after);
        foreach (var (source, target) in A23Edges(topology).Where(edge => edge != ("c", "a")))
            Assert.True(A23Bounds(after, target).Left - A23Bounds(after, source).Right >= 80);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.Relationships.AsEnumerable(), after.SemanticModel.Relationships);
        Assert.Equal(1, fixture.State.HistoryStatus.EntryCount);
        Assert.All(after.VisualModel.EnumerateConnectorRoutingRecords(), record => Assert.Equal(ConnectorRoutingOutcome.Path, record.Outcome));
        Assert.True(BpmnAutoArrangePlanner.Plan(after, [after.SemanticModel.RootScopeId], grid).IsNoChange);
        await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.Same(after, fixture.Snapshot);
        await fixture.UndoAsync(); A23PresentationEqual(before, fixture.Snapshot);
        await fixture.RedoAsync(); A23PresentationEqual(after, fixture.Snapshot);
        var opened = NativeDocumentSerializer.Import(NativeDocumentSerializer.Export(after).AsMemory());
        Assert.True(opened.Succeeded);
        A23PresentationEqual(after, opened.Document!.CaptureSnapshot());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GridStage2SnapDisabledPreservesExactPriorPlanning(bool show)
    {
        var grid = new GridSettings { SnapToGrid = false, ShowGrid = show, PointDistance = 500 };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), grid);

        await fixture.SelectAsync(new VisualStateId("v-source"));
        Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task")).Commit.HasValue);

        Assert.Equal(new PointD(320, 250), fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id ==
            fixture.State.EditorState.Selection.Single()).Position);
        var before = fixture.Snapshot;
        var legacy = BpmnAutoArrangePlanner.Plan(before, [before.SemanticModel.RootScopeId]);
        var disabled = BpmnAutoArrangePlanner.Plan(before, [before.SemanticModel.RootScopeId], grid);
        Assert.Equal(legacy.Positions.OrderBy(pair => pair.Key.Value), disabled.Positions.OrderBy(pair => pair.Key.Value));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GridStage2UnrepresentableGridFailsWithoutPartialMutation(bool smart)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot(), new GridSettings { PointDistance = 1e100 });

        await fixture.SelectAsync(new VisualStateId("v-source"));

        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus;
        var result = smart ? await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task") : await fixture.InvokeAsync("bpmn:auto-arrange");
        Assert.False(result.Commit.HasValue);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.State.HistoryStatus);
        Assert.NotEmpty(result.Diagnostics);
    }

    private static void AssertGridStage2NoOverlaps(DocumentSnapshot document)
    {
        foreach (var scope in document.VisualModel.RoutingScopes ?? [])
            foreach (var node in scope.Geometry.Nodes)
                Assert.DoesNotContain(scope.Geometry.Nodes, other => other.VisualStateId != node.VisualStateId &&
                    other.RegionId == node.RegionId && node.LocalBounds.Intersects(other.LocalBounds));
    }
}
