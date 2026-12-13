using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task A24VisibleSubProcessCreatesInParentWithoutTouchingChild()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        await fixture.SelectAsync(new VisualStateId("v-source"));
        Assert.True((await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:sub-process"))!.Commit.HasValue);
        var before = fixture.Snapshot;
        var result = await fixture.InvokeAsync("bpmn:smart-next", selected: true, variant: "bpmn:toolbox:task");
        Assert.True(result.Commit.HasValue, string.Join(";", result.Diagnostics));
        var selected = fixture.SelectionIds.Single();
        var target = fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == selected);
        Assert.Equal(before.SemanticModel.RootScopeId, fixture.Snapshot.SemanticModel.GetScope(target.SemanticElementId).Id);
        Assert.Equal(before.SemanticModel.NestedScopes.AsEnumerable(), fixture.Snapshot.SemanticModel.NestedScopes);
    }

    [Theory]
    [InlineData(ConnectorRoutingType.Automatic)]
    [InlineData(ConnectorRoutingType.Straight)]
    [InlineData(ConnectorRoutingType.Manual)]
    public async Task A24AutoPointsPreservesModesAndDoesNotWorsenQuality(ConnectorRoutingType mode)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        foreach (var record in fixture.Snapshot.VisualModel.EnumerateConnectorRoutingRecords().ToArray())
            if (record.RoutingType != mode)
            {
                Assert.True((await fixture.ExecuteAsync(new SetConnectorRoutingTypeCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, record.VisualStateId, mode))).Commit.HasValue);
                await fixture.IdleAsync();
            }
        await fixture.SelectAsync(new VisualStateId("v-a"));
        var before = fixture.Snapshot;
        var ids = before.VisualModel.EnumerateConnectorRoutingRecords().Select(record => record.VisualStateId).ToHashSet();
        Assert.Equal(mode != ConnectorRoutingType.Manual, await fixture.IsActionAvailableAsync("bpmn:auto-points"));
        if (mode != ConnectorRoutingType.Manual) await fixture.InvokeAsync("bpmn:auto-points", selected: true);
        var after = fixture.Snapshot;
        Assert.All(after.VisualModel.EnumerateConnectorRoutingRecords(), record => Assert.Equal(mode, record.RoutingType));
        Assert.True(Quality(after).CompareTo(Quality(before)) <= 0);
        if (mode == ConnectorRoutingType.Manual) Assert.Same(before, after);
        (int Crossings, int Bends, double Length) Quality(Inceptus.DiagramEngine.Contracts.Documents.DocumentSnapshot snapshot)
        {
            var routes = snapshot.VisualModel.EnumerateConnectorRoutingRecords().ToArray();
            var scores = routes.Where(record => ids.Contains(record.VisualStateId)).Select(record => ConnectorPathQuality.Score(record.Path,
                routes.Where(other => other.VisualStateId != record.VisualStateId).Select(other => other.Path))).ToArray();
            return (scores.Sum(score => score.Crossings), scores.Sum(score => score.Bends), scores.Sum(score => score.Length));
        }
    }
}
