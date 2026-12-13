using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Bpmn.Validation;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Fact]
    public async Task ReadySessionValidationIsReadOnlySelectableAndInvalidatedByMutation()
    {
        await using var harness =
            await PublicBpmnSessionFixture.CreateAsync(await Inceptus.DiagramEngine.Tests.Support.NativeBpmnTestPipeline.FreshDemoSnapshotAsync());
        var document = harness.Snapshot;
        var beforeDocument = harness.Snapshot;
        var beforeState = harness.State;
        var beforeScene = beforeState.CurrentScene;
        var beforeGraph = beforeState.ProjectedGraph;
        var beforeLayout = beforeState.LayoutResult;
        var beforeRouting = beforeState.RoutingResult;
        var beforeRenderCount = harness.Surface.Execution.Calls.Count;

        var validation = (await harness.Session.Documents.ValidateAsync(harness.Guard)).Value.Value;

        Assert.Equal(13, validation.Issues.Length);
        Assert.Contains(validation.Issues, issue =>
            issue.Code == BpmnModelValidationCodes.NodeUnreachableFromStart &&
            issue.Message ==
                "Receive Task 90 \"Await customer event\" " +
                "[Code: AWAIT_CUSTOMER_EVENT, ID: demo:bpmn:await-event-task] " +
                "is not reachable from any Start Event.");
        Assert.Contains(validation.Issues, issue =>
            issue.Code == BpmnModelValidationCodes.NodeCannotReachEnd &&
            issue.Message ==
                "Message Catch Event \"Customer message\" " +
                "[ID: demo:bpmn:message-catch-event] cannot reach any End Event.");
        Assert.Contains(validation.Issues, issue =>
            issue.Code == BpmnModelValidationCodes.NodeUnreachableFromStart &&
            issue.Message ==
                "Event-Based Gateway \"Await customer event\" " +
                "[Code: AWAIT_EVENT, ID: demo:bpmn:event-based-gateway] " +
                "is not reachable from any Start Event.");
        var afterValidation = harness.State;
        Assert.Equal(beforeDocument, harness.Snapshot);
        Assert.Equal(beforeState.DocumentRevision, afterValidation.DocumentRevision);
        Assert.Equal(beforeState.Generation, afterValidation.Generation);
        Assert.Equal(beforeState.HistoryStatus, afterValidation.HistoryStatus);
        Assert.Equal(beforeState.EditorState, afterValidation.EditorState);
        Assert.Same(beforeScene, afterValidation.CurrentScene);
        Assert.Same(beforeGraph, afterValidation.ProjectedGraph);
        Assert.Same(beforeLayout, afterValidation.LayoutResult);
        Assert.Same(beforeRouting, afterValidation.RoutingResult);
        Assert.Equal(beforeRenderCount, harness.Surface.Execution.Calls.Count);

        var targeted = validation.Issues.First(issue => issue.Target.VisualStateId is not null);
        await harness.SelectAsync(targeted.Target.VisualStateId!);
        Assert.Equal(targeted.Target.VisualStateId,
            Assert.Single(harness.State.EditorState.Selection));
        Assert.Equal(beforeState.DocumentRevision, harness.State.DocumentRevision);
        Assert.Equal(beforeState.HistoryStatus, harness.State.HistoryStatus);
        Assert.Same(validation, harness.Session.CaptureState().Validation.Value.Value);

        var movedVisual = beforeDocument.VisualModel.VisualStates.First(visual =>
            visual.Id == BpmnDemoPipeline.TaskVisualId);
        var mutation = await harness.ExecuteAsync(new MoveVisualStateCommand(
            beforeDocument.DocumentId,
            beforeDocument.Revision,
            movedVisual.Id,
            movedVisual.Position + new VectorD(2d, 1d),
            VisualPlacementMode.Pinned));
        Assert.True(mutation.Commit.HasValue);
        await harness.IdleAsync();
        Assert.False(harness.Session.CaptureState().Validation.Value.HasValue);

        var refreshed = (await harness.Session.Documents.ValidateAsync(harness.Guard)).Value.Value;
        Assert.Equal(harness.Snapshot.Revision, refreshed.Guard.Revision);
        Assert.NotEqual(validation.Guard.Revision, refreshed.Guard.Revision);
    }
}
