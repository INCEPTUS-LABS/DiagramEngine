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
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22ComposedNodeAnchorEditingUsesNormalCommandsAndRetainsGeometry(bool participant)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ViewSnapshot());
        var visualId = participant ? A22ViewParticipantVisualId : A22ViewTaskVisualId;
        var semanticId = participant ? A22ViewParticipantId : A22ViewTaskId;
        await fixture.SelectAsync(visualId);
        await fixture.IdleAsync();
        var before = fixture.Snapshot;
        var original = before.VisualModel.VisualStates.Single(visual => visual.Id == visualId);
        var scene = fixture.State.CurrentScene!;
        var bounds = A22ViewBody(scene, semanticId).Bounds;
        var invoked = await fixture.InvokeAtAsync(new PointD(bounds.Right, bounds.Top + bounds.Height * 0.25d),
            "diagram:add-anchor", ConnectorAnchorRole.Source.ToString());
        Assert.True(invoked.Commit.HasValue);
        await fixture.IdleAsync();

        var changed = fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == visualId);
        Assert.Single(changed.ConnectorAnchors);
        Assert.Equal(original.Position, changed.Position);
        Assert.Equal(original.Size, changed.Size);
        Assert.Equal(original.Properties, changed.Properties);
        Assert.Equal(A22ViewContext, fixture.State.PresentationContext);
        await fixture.UndoAsync();
        Assert.Equal(original, fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == visualId));
    }
}
