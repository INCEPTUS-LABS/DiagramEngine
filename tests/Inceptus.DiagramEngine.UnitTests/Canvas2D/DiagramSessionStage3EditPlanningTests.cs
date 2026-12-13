using System.Collections.Immutable;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionTests
{
    [Fact]
    public void Stage3ManagedMoveAndResizeRequireNativeBodyCapabilityAndKeepPlanningPure()
    {
        var inputs = Canvas2DSceneTestData.Create();
        var document = EditingSessionTestHarness.CreateDocument(inputs).CaptureSnapshot();
        using var scene = EditingSessionTestHarness.CreateScene(inputs);
        var state = new EditingSessionState(document.DocumentId, document.Revision, document.SemanticModel.RootScopeId,
            EditingSessionStatus.Ready, new(1), scene, null, inputs.Graph, inputs.Layout, inputs.Routing,
            EditorStateSnapshot.Empty, new(0, false, false), [], [], false);
        var body = scene.Items.First(Canvas2DNodeBodyMetadata.IsNodeBody);
        var visual = document.VisualModel.VisualStates.Single(v => v.Id == body.Origin.VisualStateId);
        var move = Canvas2DNativeGeometryEditPlanner.Move(document, state,
            [new(visual.Id, new(visual.Position.X + 20, visual.Position.Y + 10), VisualPlacementMode.Pinned)], Canvas2DSpatialEditPlannerCatalog.Empty);
        var command = Assert.IsType<MoveVisualStatesCommand>(Assert.IsType<NativeActionPlan.Command>(Assert.IsType<NativeActionPlanResult.Ready>(move).Plan).Value);
        Assert.Equal(visual.Id, Assert.Single(command.Moves).VisualStateId);
        var resize = Canvas2DNativeGeometryEditPlanner.Resize(document, state, visual.Id,
            new(visual.Position.X, visual.Position.Y, visual.Size.Width + 10, visual.Size.Height + 10));
        Assert.IsType<ResizeVisualStateCommand>(Assert.IsType<NativeActionPlan.Command>(Assert.IsType<NativeActionPlanResult.Ready>(resize).Plan).Value);
        Assert.IsType<NativeActionPlanResult.Rejected>(Canvas2DNativeGeometryEditPlanner.Resize(document, state, visual.Id, new(0, 0, 0, 1)));
        Assert.IsType<NativeActionPlanResult.Rejected>(Canvas2DNativeGeometryEditPlanner.Move(document, state,
            [new(visual.Id, new(-1e10, -1e10), VisualPlacementMode.Pinned)], Canvas2DSpatialEditPlannerCatalog.Empty));
        var connector = document.VisualModel.VisualStates.First(v => document.SemanticModel.TryGetRelationship(v.SemanticElementId, out _));
        Assert.IsType<NativeActionPlanResult.Rejected>(Canvas2DNativeGeometryEditPlanner.Move(document, state,
            [new(connector.Id, new(20, 20), VisualPlacementMode.Pinned)], Canvas2DSpatialEditPlannerCatalog.Empty));
        Assert.Equal(0, state.HistoryStatus.EntryCount);
        Assert.Empty(state.EditorState.Selection);
        Assert.Equal(document.Revision, command.ExpectedRevision);
    }
}
