using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using System.Collections.Concurrent;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("source-task", ConnectorAnchorRole.Source, false)]
    [InlineData("target-task", ConnectorAnchorRole.Target, false)]
    [InlineData("start", ConnectorAnchorRole.Source, false)]
    [InlineData("end", ConnectorAnchorRole.Target, false)]
    [InlineData("source-task", ConnectorAnchorRole.Source, true)]
    [InlineData("target-task", ConnectorAnchorRole.Target, true)]
    [InlineData("start", ConnectorAnchorRole.Source, true)]
    [InlineData("end", ConnectorAnchorRole.Target, true)]
    public async Task NodeAnchorContextActionOnStandaloneBpmnNodeSurvivesLeaveAndCommitsOnce(
        string nodeName,
        ConnectorAnchorRole role,
        bool withPublication) =>
        await AssertNodeAnchorContextActionAsync(CreateStandaloneAnchorContextSnapshot(withPublication),
            new VisualStateId($"test:anchor-context:visual:{nodeName}"), nodeName, role);

    [Theory]
    [InlineData("task", ConnectorAnchorRole.Source)]
    [InlineData("task", ConnectorAnchorRole.Target)]
    [InlineData("start", ConnectorAnchorRole.Source)]
    [InlineData("end", ConnectorAnchorRole.Target)]
    public async Task NodeAnchorContextActionOnConnectedConsumerFixtureSurvivesLeaveAndCommitsOnce(
        string nodeName,
        ConnectorAnchorRole role) =>
        await AssertNodeAnchorContextActionAsync(CreateConnectedAnchorContextSnapshot(),
            new VisualStateId($"consumer:fixture:visual:{nodeName}"), nodeName, role);

    private static async Task AssertNodeAnchorContextActionAsync(
        DocumentSnapshot snapshot, VisualStateId target, string nodeName, ConnectorAnchorRole role)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(snapshot);
        await using var other = await PublicBpmnSessionFixture.CreateAsync(snapshot);
        var otherBefore = other.Snapshot;
        var otherState = other.Session.CaptureState();
        Assert.NotEqual(fixture.Session.CaptureState().SessionId, other.Session.CaptureState().SessionId);
        await using var notifications = fixture.Session.WatchAsync(new()).GetAsyncEnumerator();
        Assert.True(await notifications.MoveNextAsync());
        Assert.Equal(DiagramNotificationKind.Initial, notifications.Current.Kind);
        var body = fixture.Scene.Items.Single(item => item.Origin.VisualStateId == target && Canvas2DNodeBodyMetadata.IsNodeBody(item));
        await fixture.ClickAsync(Center(body.Bounds));
        body = fixture.Scene.Items.Single(item => item.Origin.VisualStateId == target && Canvas2DNodeBodyMetadata.IsNodeBody(item));
        var edgePoint = new PointD(body.Bounds.Left + body.Bounds.Width * .5, body.Bounds.Top);
        await fixture.PointerAsync(DiagramPointerKind.Move, edgePoint, buttons: 0);
        await fixture.IdleAsync();
        var state = fixture.Session.CaptureState();
        var css = fixture.Scene.ViewportTransform.TransformPoint(edgePoint);
        var origin = fixture.Surface.Measurement.Origin;
        var context = (await fixture.Session.Contexts.ResolveAsync(new ContextRequest.Pointer(
            new(state.SurfaceInfo.Value.Value.Lease, new(css.X + origin.X, css.Y + origin.Y)),
            state.Guards.Geometry.Value.Value))).Value.Value;
        var catalog = (await fixture.Session.Actions.GetAsync(context.Token, new())).Value.Value;
        var action = Assert.Single(catalog.Actions, item => item.Key.ActionId == "diagram:add-anchor" && item.Key.VariantKey == role.ToString());
        Assert.True(action.Available);
        Assert.NotNull(action.Token);
        if (nodeName is "start" or "end")
            Assert.DoesNotContain(catalog.Actions, item => item.Key.ActionId == "diagram:add-anchor" && item.Key.VariantKey ==
                (role == ConnectorAnchorRole.Source ? ConnectorAnchorRole.Target : ConnectorAnchorRole.Source).ToString() && item.Available);
        var before = fixture.Snapshot;
        var beforeVisual = before.VisualModel.VisualStates.Single(visual => visual.Id == target);
        Assert.DoesNotContain(beforeVisual.ConnectorAnchors, anchor => anchor.Side == ConnectorAnchorSide.Top);
        await fixture.SurfacePointerAsync(DiagramPointerKind.Leave, default, buttons: 0);
        await fixture.IdleAsync();
        Assert.Null(fixture.State.EditorState.HoveredObjectId);
        Assert.Same(before, fixture.Snapshot);
        var result = await fixture.Session.Actions.InvokeAsync(action.Token, ActionArguments.Empty);
        Assert.True(result.Commit.HasValue, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        await fixture.Session.Contexts.ReleaseAsync(context.Token);
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        var afterVisual = after.VisualModel.VisualStates.Single(visual => visual.Id == target);
        var anchor = Assert.Single(afterVisual.ConnectorAnchors, candidate => !beforeVisual.ConnectorAnchors.Any(original => original.Id == candidate.Id));
        Assert.Equal(beforeVisual.ConnectorAnchors.Length + 1, afterVisual.ConnectorAnchors.Length);
        Assert.True(beforeVisual.ConnectorAnchors.SequenceEqual(afterVisual.ConnectorAnchors.Where(candidate => candidate.Id != anchor.Id)));
        Assert.Equal(role, anchor.Role);
        Assert.Equal(ConnectorAnchorSide.Top, anchor.Side);
        Assert.Equal(0, anchor.Order);
        Assert.Equal(before.Revision.Increment(), after.Revision);
        Assert.Equal(before.Publication, after.Publication);
        Assert.Equal(1, fixture.Session.CaptureState().History.EntryCount);
        Assert.True(before.SemanticModel.Elements.SequenceEqual(after.SemanticModel.Elements));
        Assert.True(before.SemanticModel.Relationships.SequenceEqual(after.SemanticModel.Relationships));
        Assert.Equal(beforeVisual.Position, afterVisual.Position);
        Assert.Equal(beforeVisual.Size, afterVisual.Size);
        Assert.Equal(before.VisualModel.VisualStates.Where(visual => visual.Id != target), after.VisualModel.VisualStates.Where(visual => visual.Id != target));
        await CommitObservedAsync();
        await fixture.UndoAsync();
        Assert.Equal(before.Publication, fixture.Snapshot.Publication);
        Assert.True(beforeVisual.ConnectorAnchors.SequenceEqual(fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == target).ConnectorAnchors));
        await CommitObservedAsync();
        await fixture.RedoAsync();
        Assert.Equal(before.Publication, fixture.Snapshot.Publication);
        Assert.True(afterVisual.ConnectorAnchors.SequenceEqual(fixture.Snapshot.VisualModel.VisualStates.Single(visual => visual.Id == target).ConnectorAnchors));
        await CommitObservedAsync();
        Assert.Same(otherBefore, other.Snapshot);
        Assert.Equal(otherState.History, other.Session.CaptureState().History);
        Assert.Equal(otherState.Selection, other.Session.CaptureState().Selection);
        Assert.Equal(otherState.StateVersion, other.Session.CaptureState().StateVersion);

        async Task CommitObservedAsync()
        {
            while (await notifications.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10)))
            {
                Assert.NotEqual(DiagramNotificationKind.ObservationOverflow, notifications.Current.Kind);
                if (notifications.Current.Kind != DiagramNotificationKind.DocumentCommitted) continue;
                var notified = notifications.Current.State.Guards.Document.Value.Value;
                Assert.Equal(fixture.Guard.AttachmentId, notified.AttachmentId);
                Assert.Equal(fixture.Guard.DocumentId, notified.DocumentId);
                Assert.Equal(fixture.Guard.Revision, notified.Revision);
                Assert.True(notifications.Current.Commit.HasValue);
                return;
            }
            Assert.Fail("Missing committed notification.");
        }
    }

    private static DocumentSnapshot CreateStandaloneAnchorContextSnapshot(bool withPublication)
    {
        var id = new DocumentId("test:anchor-context:document");
        var revision = new DocumentRevision(7);
        var nodes = new[]
        {
            (Name: "source-task", Type: "BPMN.Task", X: 100d, Y: 100d, Width: 120d, Height: 80d),
            (Name: "target-task", Type: "BPMN.Task", X: 380d, Y: 100d, Width: 120d, Height: 80d),
            (Name: "start", Type: "BPMN.StartEvent", X: 100d, Y: 300d, Width: 40d, Height: 40d),
            (Name: "end", Type: "BPMN.EndEvent", X: 380d, Y: 300d, Width: 40d, Height: 40d),
        };
        return new DocumentSnapshot(
            new SemanticModelSnapshot(id, revision, nodes.Select(node =>
                new SemanticElementSnapshot(new SemanticElementId($"test:anchor-context:{node.Name}"),
                    new SemanticTypeId(node.Type),
                    [new("BPMN.Name", PropertyValue.FromText(node.Name))]))),
            new VisualModelSnapshot(id, revision, nodes.Select(node =>
                new VisualStateSnapshot(new VisualStateId($"test:anchor-context:visual:{node.Name}"),
                    new SemanticElementId($"test:anchor-context:{node.Name}"),
                    new PointD(node.X, node.Y), new SizeD(node.Width, node.Height),
                    VisualPlacementMode.Pinned))),
            new DocumentMetadataSnapshot(id, revision),
            withPublication ? new DocumentPublicationSnapshot("anchor-context", "Anchor context",
                "Publication metadata must survive a visual-only anchor edit.") : null);
    }

    // Preserve the reported consumer's authored identities and anchors. Fresh construction
    // prepares complete saved routes through the session's supported preparation boundary.
    private static DocumentSnapshot CreateConnectedAnchorContextSnapshot()
    {
        var documentId = new DocumentId("consumer:fixture:document");
        var revision = new DocumentRevision(7);
        var startId = new SemanticElementId("consumer:fixture:start");
        var taskId = new SemanticElementId("consumer:fixture:task");
        var endId = new SemanticElementId("consumer:fixture:end");
        var firstFlowId = new SemanticElementId("consumer:fixture:start-to-task");
        var secondFlowId = new SemanticElementId("consumer:fixture:task-to-end");
        var startSource = new ConnectorAnchorId("consumer:fixture:start:source");
        var taskTarget = new ConnectorAnchorId("consumer:fixture:task:target");
        var taskSource = new ConnectorAnchorId("consumer:fixture:task:source");
        var endTarget = new ConnectorAnchorId("consumer:fixture:end:target");
        return new DocumentSnapshot(
            new SemanticModelSnapshot(documentId, revision,
            [
                new SemanticElementSnapshot(startId, new SemanticTypeId("BPMN.StartEvent"),
                    [new("BPMN.Name", PropertyValue.FromText("Request received"))]),
                new SemanticElementSnapshot(taskId, new SemanticTypeId("BPMN.Task"),
                    [new("BPMN.Name", PropertyValue.FromText("Review request"))]),
                new SemanticElementSnapshot(endId, new SemanticTypeId("BPMN.EndEvent"),
                    [new("BPMN.Name", PropertyValue.FromText("Request completed"))]),
            ],
            [
                new SemanticRelationshipSnapshot(firstFlowId, new SemanticTypeId("BPMN.SequenceFlow"),
                    startId, taskId),
                new SemanticRelationshipSnapshot(secondFlowId, new SemanticTypeId("BPMN.SequenceFlow"),
                    taskId, endId),
            ]),
            new VisualModelSnapshot(documentId, revision,
            [
                new VisualStateSnapshot(new VisualStateId("consumer:fixture:visual:start"),
                    startId, new PointD(100d, 140d), new SizeD(40d, 40d), VisualPlacementMode.Pinned,
                    connectorAnchors: [new ConnectorAnchor(startSource, ConnectorAnchorSide.Right,
                        ConnectorAnchorRole.Source, 0)]),
                new VisualStateSnapshot(new VisualStateId("consumer:fixture:visual:task"),
                    taskId, new PointD(260d, 120d), new SizeD(120d, 80d), VisualPlacementMode.Pinned,
                    connectorAnchors:
                    [
                        new ConnectorAnchor(taskTarget, ConnectorAnchorSide.Left, ConnectorAnchorRole.Target, 0),
                        new ConnectorAnchor(taskSource, ConnectorAnchorSide.Right, ConnectorAnchorRole.Source, 0),
                    ]),
                new VisualStateSnapshot(new VisualStateId("consumer:fixture:visual:end"),
                    endId, new PointD(500d, 140d), new SizeD(40d, 40d), VisualPlacementMode.Pinned,
                    connectorAnchors: [new ConnectorAnchor(endTarget, ConnectorAnchorSide.Left,
                        ConnectorAnchorRole.Target, 0)]),
                new VisualStateSnapshot(new VisualStateId("consumer:fixture:visual:start-to-task"),
                    firstFlowId, default, default, VisualPlacementMode.Automatic,
                    sourceAnchorId: startSource, targetAnchorId: taskTarget),
                new VisualStateSnapshot(new VisualStateId("consumer:fixture:visual:task-to-end"),
                    secondFlowId, default, default, VisualPlacementMode.Automatic,
                    sourceAnchorId: taskSource, targetAnchorId: endTarget),
            ]),
            new DocumentMetadataSnapshot(documentId, revision),
            new DocumentPublicationSnapshot("consumer-request-review", "Consumer request review",
                "Independent NuGet consumer Start-Task-End fixture."));
    }
}
