using Inceptus.DiagramEngine.Bpmn.Arrangement;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Routing;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("company", "supplier")]
    [InlineData("supplier", "supplier2")]
    [InlineData("sales-task", "supplier-task")]
    public async Task A23AutoArrangeMessageEndpointsRetainIdentityAndDoNotDriveRanks(string source, string target)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22PoolSnapshot());
        var initial = fixture.Snapshot;
        var expected = BpmnAutoArrangePlanner.Plan(initial, [initial.SemanticModel.RootScopeId]).Positions;
        var activation = await fixture.Session.Toolbox.ActivateAsync(new(new("bpmn:toolbox:message-flow"), ActionArguments.Empty), fixture.View);
        Assert.Equal(OperationStatus.Succeeded, activation.Status);
        foreach (var endpoint in new[] { source, target })
        {
            var body = Assert.Single(fixture.Scene.Items, item => item.Origin.SemanticElementId?.Value == endpoint && Canvas2DNodeBodyMetadata.IsNodeBody(item));
            var point = endpoint is "supplier" or "supplier2" ? new PointD(body.Bounds.Right - 10, body.Bounds.Bottom - 10) : Center(body.Bounds);
            await fixture.ClickAsync(point);
        }
        var before = fixture.Snapshot;
        var flow = Assert.Single(before.SemanticModel.Relationships);
        Assert.Equal(BpmnSemanticTypes.MessageFlow, flow.TypeId);
        var connector = before.VisualModel.VisualStates.Single(visual => visual.SemanticElementId == flow.Id);
        Assert.True((await fixture.InvokeAsync("bpmn:auto-arrange")).Commit.HasValue);
        var after = fixture.Snapshot;
        foreach (var (id, position) in expected)
            Assert.Equal(position, after.VisualModel.VisualStates.Single(visual => visual.Id == id).Position);
        Assert.Equal(connector, after.VisualModel.VisualStates.Single(visual => visual.Id == connector.Id));
        Assert.Equal(ConnectorRoutingOutcome.Path, Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords()).Outcome);
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), after.SemanticModel.Elements);
        Assert.Equal(before.SemanticModel.ProfileAssignments.AsEnumerable(), after.SemanticModel.ProfileAssignments);
        Assert.True(BpmnAutoArrangePlanner.Plan(after, [after.SemanticModel.RootScopeId]).IsNoChange);
        await fixture.UndoAsync();
        A23PresentationEqual(before, fixture.Snapshot);
    }
    private static PointD Center(RectD bounds) => new(bounds.X + bounds.Width / 2, bounds.Y + bounds.Height / 2);
}
