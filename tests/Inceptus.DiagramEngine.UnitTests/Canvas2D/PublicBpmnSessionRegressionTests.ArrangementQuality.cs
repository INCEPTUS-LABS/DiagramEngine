using Inceptus.DiagramEngine.Contracts.EditorState;
using System.Diagnostics;
using System.Reflection;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Commands;
using Inceptus.DiagramEngine.Runtime.Documents;
using Inceptus.DiagramEngine.Runtime.History;
using Microsoft.Extensions.DependencyInjection;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("routing", 0)]
    [InlineData("throw", 0)]
    [InlineData("invariant", 0)]
    [InlineData("routing", 25)]
    [InlineData("throw", 25)]
    [InlineData("invariant", 25)]
    public async Task A23AutoArrangePreparationFailuresAreAtomic(string fault, double distance)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("branches")));
        var original = fixture.Snapshot;
        var registration = BpmnPluginRegistration.N100;
        var policy = new ElementConnectorAnchorPolicyRegistry(registration.ConnectorAnchorPolicies);
        var document = DocumentFactory.Create(original, policy).Document!;
        var before = document.CaptureSnapshot();
        var history = new HistoryManager(document);
        var preparer = new A23FaultPreparer(fault);
        var processor = new CommandProcessor(registration.CommandHandlers, registration.CommandValidators, null,
            registration.HistoryPolicies, policy, preparer);
        var result = await history.ExecuteAsync(processor, new BpmnAutoArrangeCommand(BpmnAutoArrangePlanner.Plan(original,
            [original.SemanticModel.RootScopeId], distance == 0 ? null : new Inceptus.DiagramEngine.Contracts.EditorState.GridSettings { PointDistance = distance })));
        Assert.False(result.IsCommitted);
        Assert.Same(before, document.CaptureSnapshot());
        Assert.Equal(0, history.CaptureStatus().EntryCount);
        Assert.Equal(1, preparer.Count);
    }

    [Fact]
    public async Task A23AutoArrangePlanningCancellationAndFocusedReplayPreserveLaterProperties()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("branches")));
        var before = fixture.Snapshot;
        Assert.Throws<OperationCanceledException>(() => BpmnAutoArrangePlanner.Plan(before, [before.SemanticModel.RootScopeId], new CancellationToken(true)));
        Assert.Same(before, fixture.Snapshot);
        var command = new BpmnAutoArrangeCommand(BpmnAutoArrangePlanner.Plan(before, [before.SemanticModel.RootScopeId]));
        Assert.True((await fixture.ExecuteAsync(command)).Commit.HasValue);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var policy = BpmnPluginRegistration.N100.HistoryPolicies.Single(policy => policy.TypeId == command.TypeId).Policy;
        var history = policy.Prepare(command, before, after);
        Assert.True((await fixture.ExecuteAsync(new UpdateSemanticElementNameCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            new("a"), BpmnSemanticProperties.Name, "Later unrelated name"))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.True((await fixture.ExecuteAsync(history.UndoFactory!.Create(fixture.Guard.DocumentId, fixture.Guard.Revision))).Commit.HasValue);
        await fixture.IdleAsync();
        Assert.Equal("Later unrelated name", fixture.Snapshot.SemanticModel.Elements.Single(element => element.Id.Value == "a").Properties[BpmnSemanticProperties.Name].TextValue);
        Assert.Equal(before.VisualModel.VisualStates.Select(state => state.Position), fixture.Snapshot.VisualModel.VisualStates.Select(state => state.Position));
        Assert.True((await fixture.ExecuteAsync(history.RedoFactory!.Create(fixture.Guard.DocumentId, fixture.Guard.Revision))).Commit.HasValue);
        Assert.Equal("Later unrelated name", fixture.Snapshot.SemanticModel.Elements.Single(element => element.Id.Value == "a").Properties[BpmnSemanticProperties.Name].TextValue);
        Assert.Equal(after.VisualModel.VisualStates.Select(state => state.Position), fixture.Snapshot.VisualModel.VisualStates.Select(state => state.Position));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public async Task A23AutoArrangeCrossingSweepRemovesCanonicalCrossingAndIsPermutationStable(double distance)
    {
        var original = A23Snapshot([("start", "a"), ("start", "b"), ("a", "d"), ("b", "c"), ("c", "end"), ("d", "end")]);
        var positions = new Dictionary<string, PointD>
        {
            ["start"] = new(40, 130),
            ["a"] = new(200, 40),
            ["b"] = new(200, 220),
            ["c"] = new(400, 40),
            ["d"] = new(400, 220),
            ["end"] = new(600, 130)
        };
        var visual = new VisualModelSnapshot(original.DocumentId, original.Revision, original.VisualModel.VisualStates.Select(state =>
            positions.TryGetValue(state.SemanticElementId.Value, out var point) ? new VisualStateSnapshot(state.Id, state.SemanticElementId, point,
                state.Size, state.PlacementMode, state.Route, state.Properties, state.ConnectorAnchors, state.SourceAnchorId, state.TargetAnchorId) : state));
        var grid = distance == 0 ? null : new GridSettings { PointDistance = distance };
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(new(original.SemanticModel, visual, original.Metadata), grid);
        var before = fixture.Snapshot;
        Assert.True(Crossed(before));
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange"))!.Commit.HasValue);
        var after = fixture.Snapshot;
        Assert.False(Crossed(after));
        Assert.True(BpmnAutoArrangePlanner.Plan(after, [after.SemanticModel.RootScopeId], grid).IsNoChange);
        var reversed = new DocumentSnapshot(after.SemanticModel, new VisualModelSnapshot(after.DocumentId, after.Revision,
            after.VisualModel.VisualStates.Reverse(), after.VisualModel.ProfileElementPresentations, after.VisualModel.RoutingScopes,
            after.VisualModel.DocumentRoutingStates), after.Metadata);
        Assert.True(BpmnAutoArrangePlanner.Plan(reversed, [after.SemanticModel.RootScopeId], grid).IsNoChange);
        static bool Crossed(DocumentSnapshot snapshot) => (A23Bounds(snapshot, "a").Y - A23Bounds(snapshot, "b").Y) *
            (A23Bounds(snapshot, "d").Y - A23Bounds(snapshot, "c").Y) < 0;
    }

    [Theory]
    [InlineData(0)]
    [InlineData(25)]
    public async Task A23AutoArrangeLargerDiagramCommitsOnceWithoutPerNodePreparation(double distance)
    {
        var edges = Enumerable.Range(0, 59).Select(index => ($"node-{index:D3}", $"node-{index + 1:D3}")).ToArray();
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(edges));
        var processor = (CommandProcessor)typeof(EditingSession).GetField("_commandProcessor", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(DiagramSessionFactory.Resolve(fixture.Session))!;
        var inner = (IConnectorRoutingStatePreparer)typeof(CommandProcessor).GetField("_routingStatePreparer", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(processor)!;
        var counter = new A23CountingPreparer(inner);
        var configuration = BpmnPluginRegistration.N100;
        var anchors = new ElementConnectorAnchorPolicyRegistry(configuration.ConnectorAnchorPolicies);
        var measured = new CommandProcessor(configuration.CommandHandlers, configuration.CommandValidators, null,
            configuration.HistoryPolicies, anchors, counter);
        var before = fixture.Snapshot;
        var detached = DocumentFactory.Create(before, anchors).Document!;
        var history = new HistoryManager(detached);
        var timer = Stopwatch.StartNew();
        var grid = distance == 0 ? null : new Inceptus.DiagramEngine.Contracts.EditorState.GridSettings { PointDistance = distance };
        var plan = BpmnAutoArrangePlanner.Plan(before, [before.SemanticModel.RootScopeId], grid);
        var result = await history.ExecuteAsync(measured, new BpmnAutoArrangeCommand(plan));
        timer.Stop();
        Assert.True(result.IsCommitted, string.Join("; ", result.Diagnostics.Select(diagnostic => diagnostic.Message)));
        Assert.Equal(1, counter.Count);
        Assert.Equal(1, history.CaptureStatus().EntryCount);
        Assert.Equal(before.Revision.Increment(), detached.Revision);
        Assert.True(BpmnAutoArrangePlanner.Plan(detached.CaptureSnapshot(), [before.SemanticModel.RootScopeId], grid).IsNoChange);
        Console.WriteLine($"A23 larger diagnostic: 60 nodes, 59 connectors, {timer.Elapsed.TotalMilliseconds:F1} ms, one routing preparation, one commit.");
    }

    private sealed class A23CountingPreparer(IConnectorRoutingStatePreparer inner) : IConnectorRoutingStatePreparer
    {
        internal int Count { get; private set; }
        public ValueTask<ConnectorRoutingStatePreparationResult> PrepareAsync(ConnectorRoutingStatePreparationRequest request, CancellationToken cancellationToken)
        { Count++; return inner.PrepareAsync(request, cancellationToken); }
    }

    private sealed class A23FaultPreparer(string fault) : IConnectorRoutingStatePreparer
    {
        internal int Count { get; private set; }
        public ValueTask<ConnectorRoutingStatePreparationResult> PrepareAsync(ConnectorRoutingStatePreparationRequest request, CancellationToken cancellationToken)
        {
            Count++;
            if (fault == "throw") throw new InvalidOperationException("Injected routing preparation exception.");
            return ValueTask.FromResult(fault == "routing" ? ConnectorRoutingStatePreparationResult.Failure(
                [new Diagnostic("test:a23:route-failure", DiagnosticSeverity.Error, "Injected routing preparation failure.")]) :
                ConnectorRoutingStatePreparationResult.Success([]));
        }
    }
}
