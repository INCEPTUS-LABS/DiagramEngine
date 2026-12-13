using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task PlacementRejectsOverlapWithoutStartingNodeGestureThenCommitsOnce()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        var existing = new VisualStateId("v-source");
        await fixture.SelectAsync(existing);
        var before = fixture.Snapshot;
        var body = fixture.Scene.Items.Single(i => i.Origin.VisualStateId == existing &&
            Inceptus.DiagramEngine.Canvas2D.Interaction.Canvas2DNodeBodyMetadata.IsNodeBody(i));
        await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        Assert.Same(before, fixture.Snapshot);
        await fixture.PointerAsync(DiagramPointerKind.Move, Center(body.Bounds), buttons: 0);
        Assert.Contains(fixture.State.EditorState.TemporaryFeedback, f => f.PlacementPreview is { IsAllowed: false });
        await fixture.ClickAsync(Center(body.Bounds));
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(existing, Assert.Single(fixture.SelectionIds));
        Assert.False(fixture.Session.CaptureState().Interaction.Value.HasValue);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        await fixture.ClickAsync(new(500, 300));
        var after = fixture.Snapshot;
        var created = Assert.Single(after.VisualModel.VisualStates.Where(v => v.Id != existing));
        Assert.Equal(new PointD(440, 260), created.Position);
        Assert.Equal(VisualPlacementMode.Pinned, created.PlacementMode);
        Assert.Equal(created.Id, Assert.Single(fixture.SelectionIds));
        Assert.False(fixture.Session.CaptureState().Interaction.Value.HasValue);
        Assert.Equal("default", fixture.Surface.Cursor);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        await fixture.ClickAsync(new(760, 700));
        Assert.Same(after, fixture.Snapshot);
        await fixture.UndoAsync();
        Assert.Equal(before.SemanticModel.Elements.AsEnumerable(), fixture.Snapshot.SemanticModel.Elements.AsEnumerable());
        await fixture.RedoAsync();
        Assert.Equal(after.VisualModel.VisualStates.AsEnumerable(), fixture.Snapshot.VisualModel.VisualStates.AsEnumerable());
    }

    [Fact]
    public async Task ContextRequestAndExplicitCancellationAllowReplacementToolToCreateOnlyItsOwnType()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A24Snapshot());
        var before = fixture.Snapshot;
        await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        var tool = fixture.Session.CaptureState().Interaction.Value.Value;
        await fixture.PointerAsync(DiagramPointerKind.ContextMenu, new(500, 300), buttons: 0);
        Assert.Same(before, fixture.Snapshot);
        Assert.Same(tool, fixture.Session.CaptureState().Interaction.Value.Value);
        await fixture.CancelToolAsync();
        Assert.False(fixture.Session.CaptureState().Interaction.Value.HasValue);
        Assert.Equal("default", fixture.Surface.Cursor);
        await fixture.ActivateAsync(new("bpmn:toolbox:exclusive-gateway"));
        await fixture.ClickAsync(new(500, 300));
        var after = fixture.Snapshot;
        var gateway = Assert.Single(after.SemanticModel.Elements.Where(e => !before.SemanticModel.Elements.Any(old => old.Id == e.Id)));
        Assert.Equal(BpmnSemanticTypes.ExclusiveGateway, gateway.TypeId);
        var visual = Assert.Single(after.VisualModel.VisualStates, v => v.SemanticElementId == gateway.Id);
        Assert.Equal(new PointD(476, 276), visual.Position);
        Assert.Empty(visual.ConnectorAnchors);
        Assert.Equal(visual.Id, Assert.Single(fixture.SelectionIds));
        Assert.False(fixture.Session.CaptureState().Interaction.Value.HasValue);
        await fixture.ActivateAsync(new("bpmn:toolbox:task"));
        await fixture.CancelToolAsync();
        Assert.Equal("default", fixture.Surface.Cursor);
        Assert.Same(after, fixture.Snapshot);
    }
}
