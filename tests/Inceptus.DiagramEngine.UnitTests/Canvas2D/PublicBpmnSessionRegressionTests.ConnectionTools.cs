using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.ConnectionCreation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    private static readonly SemanticElementId A22ToolLocalTask = new("a22:tools:local-task");
    private static readonly VisualStateId A22ToolLocalVisual = new("a22:tools:local-visual");
    private static readonly SemanticElementId A22ToolPeerTask = new("a22:host:peer-task");
    private static readonly VisualStateId A22ToolPeerVisual = new("a22:host:peer-task-visual");

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task A22ExplicitMessageToolControlsPointerPreviewAcquisitionCommitAndOneShotCleanup(
        bool participantSource, bool existingTargetAnchor, bool existingSourceAnchor)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot(existingTargetAnchor, existingSourceAnchor: existingSourceAnchor));
        var sourceId = participantSource ? A22ViewParticipantId : A22ViewTaskId;
        var sourceVisual = participantSource ? A22ViewParticipantVisualId : A22ViewTaskVisualId;
        await fixture.SelectAsync(sourceVisual);
        await fixture.IdleAsync();
        var tool = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(tool.ItemId);
        Assert.Equal(tool.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        var scene = fixture.State.CurrentScene!;
        var start = Center(A22ViewBody(scene, sourceId).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, start, pointerId: 301);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Null(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        await fixture.PointerAsync(DiagramPointerKind.Up, start, pointerId: 301);
        var pending = Assert.IsType<ElementConnectionPreview>(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        Assert.Equal(sourceId, pending.Source.SemanticId);
        var descriptor = pending.Descriptor;
        Assert.Equal<double>([6d, 4d], descriptor.DashPattern);
        Assert.Equal(ConnectorEndpointDecoration.OpenCircle, descriptor.SourceDecoration);
        Assert.Equal(ConnectorEndpointDecoration.OpenArrow, descriptor.TargetDecoration);
        Assert.Same(before, fixture.Snapshot);
        var target = Center(A22ViewBody(fixture.State.CurrentScene!, A22ToolPeerTask).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Move, target, pointerId: 301, buttons: 0);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.State.HistoryStatus.EntryCount);
        var previewScene = fixture.State.CurrentScene!;
        var sourceCircle = Assert.Single(previewScene.Items, item =>
            item.Origin.StableSourceKey == ElementConnectionPreview.FeedbackId + ":source-decoration");
        Assert.Equal(Canvas2DSceneGeometryKind.Ellipse, sourceCircle.Geometry.Kind);
        Assert.Equal("#ffffff", sourceCircle.Style.Fill);
        Assert.Equal(start, Center(sourceCircle.Bounds));
        Assert.DoesNotContain(previewScene.Items, item => item.Metadata.ContainsKey(Canvas2DConnectorAnchorMetadata.AnchorId));
        await fixture.PointerAsync(DiagramPointerKind.Down, target, pointerId: 302);
        await fixture.PointerAsync(DiagramPointerKind.Up, target, pointerId: 302);
        await fixture.IdleAsync();

        var after = fixture.Snapshot;
        var flow = Assert.Single(after.SemanticModel.Relationships);
        Assert.Equal(BpmnSemanticTypes.MessageFlow, flow.TypeId);
        Assert.Equal(sourceId, flow.SourceId);
        Assert.Equal(A22ToolPeerTask, flow.TargetId);
        Assert.Equal(history + 1, fixture.State.HistoryStatus.EntryCount);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Null(ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
        var visual = Assert.Single(after.VisualModel.VisualStates, value => value.SemanticElementId == flow.Id);
        if (existingSourceAnchor) Assert.Equal(A22SourceAnchor(sourceVisual), visual.SourceAnchorId);
        else Assert.NotNull(visual.SourceAnchorId);
        Assert.NotNull(visual.TargetAnchorId);
        Assert.Empty(after.VisualModel.DocumentRoutingStates);
        Assert.Single(after.VisualModel.EnumerateConnectorRoutingRecords());
        Assert.Equal(before.VisualModel.VisualStates.Where(value => value.Id != A22ToolPeerVisual && value.Id != sourceVisual),
            after.VisualModel.VisualStates.Where(value => value.Id != A22ToolPeerVisual && value.Id != sourceVisual && value.Id != visual.Id));
        if (existingSourceAnchor) Assert.Equal(before.VisualModel.VisualStates.Single(value => value.Id == sourceVisual),
            after.VisualModel.VisualStates.Single(value => value.Id == sourceVisual));
        await fixture.UndoAsync();
        Assert.Empty(fixture.Snapshot.SemanticModel.Relationships);
        await fixture.RedoAsync();
        Assert.Equal(flow, Assert.Single(fixture.Snapshot.SemanticModel.Relationships));
        Assert.Equal(visual, fixture.Snapshot.VisualModel.VisualStates.Single(value => value.Id == visual.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22SequenceFlowToolAndExistingImplicitSourceShortcutKeepExactSequenceFlowCreation(bool explicitTool)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        if (explicitTool)
        {
            var tool = A22FlowTool("Sequence Flow");
            await fixture.ActivateAsync(tool.ItemId);
        }
        var scene = fixture.State.CurrentScene!;
        var target = Center(A22ViewBody(scene, A22ToolLocalTask).Bounds);
        if (explicitTool)
        {
            var source = Center(A22ViewBody(scene, A22ViewTaskId).Bounds);
            await fixture.PointerAsync(DiagramPointerKind.Down, source, pointerId: 302);
            await fixture.PointerAsync(DiagramPointerKind.Up, source, pointerId: 302);
            Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
            Assert.Null(fixture.State.EditorState.ActiveGesture);
            await fixture.PointerAsync(DiagramPointerKind.Move, target, pointerId: 302, buttons: 0);
            await fixture.PointerAsync(DiagramPointerKind.Down, target, pointerId: 303);
            await fixture.PointerAsync(DiagramPointerKind.Up, target, pointerId: 303);
        }
        else
        {
            await fixture.PointerAsync(DiagramPointerKind.Down, A22SourcePoint(scene, A22ViewTaskVisualId), pointerId: 302);
            var gesture = Assert.IsType<EditorGestureSnapshot>(fixture.State.EditorState.ActiveGesture);
            Assert.Equal(Canvas2DAnchorConnectionGestureMetadata.Kind, gesture.Kind);
            Assert.Equal(ConnectorVisualDescriptor.Default, ConnectorVisualMetadata.Resolve(gesture.Properties));
            await fixture.PointerAsync(DiagramPointerKind.Move, target, pointerId: 302, buttons: 1);
            await fixture.PointerAsync(DiagramPointerKind.Up, target, pointerId: 302);
        }
        await fixture.IdleAsync();
        var after = fixture.Snapshot;
        Assert.Equal(BpmnSemanticTypes.SequenceFlow, Assert.Single(after.SemanticModel.Relationships).TypeId);
        Assert.Empty(after.VisualModel.DocumentRoutingStates);
        Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A22MessageFlowInvalidTargetOrCancellationDoesNotCreateOrFallBack(bool cancel)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        var tool = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(tool.ItemId);
        var before = fixture.Snapshot;
        var history = fixture.State.HistoryStatus.EntryCount;
        var scene = fixture.State.CurrentScene!;
        var sourcePoint = Center(A22ViewBody(scene, A22ViewTaskId).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, sourcePoint, pointerId: 303);
        await fixture.PointerAsync(DiagramPointerKind.Up, sourcePoint, pointerId: 303);
        Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        if (cancel) await fixture.CancelToolAsync();
        else
        {
            var target = Center(A22ViewBody(fixture.State.CurrentScene!, A22ToolLocalTask).Bounds);
            await fixture.PointerAsync(DiagramPointerKind.Move, target, pointerId: 303, buttons: 0);
            await fixture.PointerAsync(DiagramPointerKind.Down, target, pointerId: 304);
            await fixture.PointerAsync(DiagramPointerKind.Up, target, pointerId: 303);
        }
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(history, fixture.State.HistoryStatus.EntryCount);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        if (cancel)
        {
            Assert.Null(ConnectionToolState.GetSelection(fixture.State.EditorState));
            Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
        }
        else
        {
            Assert.Equal(tool.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
            Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        }
    }

    [Fact]
    public async Task A22ConnectionSelectionCancelAndChangingToAnElementToolAreTransient()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var before = fixture.Snapshot;
        var tool = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(tool.ItemId);
        Assert.Equal(tool.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
        await fixture.CancelToolAsync();
        Assert.Null(ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
        await fixture.ActivateAsync(tool.ItemId);
        var task = new ToolboxCatalog(BpmnPluginRegistration.N100.ToolboxContributions).Items.Single(item => item.DisplayName == "Task");
        await fixture.ActivateAsync(task.ItemId);
        Assert.Null(ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.Equal(task.ItemId.Value, fixture.State.EditorState.ActiveToolId);
        Assert.Same(before, fixture.Snapshot);
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
    }

    [Fact]
    public async Task A22MessageToolInNormalPoolDiagramAcceptsSourceWithoutMovingTheNode()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        var tool = A22FlowTool("Message Flow");
        var source = Center(A22ViewBody(fixture.State.CurrentScene!, A22ViewTaskId).Bounds);
        await fixture.ActivateAsync(tool.ItemId);
        var before = fixture.Snapshot;
        var scene = fixture.State.CurrentScene!;
        await fixture.PointerAsync(DiagramPointerKind.Move, source, buttons: 0);
        Assert.NotEqual("not-allowed", fixture.Surface.Cursor);
        await fixture.PointerAsync(DiagramPointerKind.Down, source, pointerId: 304);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        await fixture.PointerAsync(DiagramPointerKind.Up, source, pointerId: 304);
        scene = fixture.State.CurrentScene!;
        var body = Center(A22ViewBody(scene, A22ViewTaskId).Bounds);
        var moved = body + new VectorD(80d, 50d);
        await fixture.PointerAsync(DiagramPointerKind.Down, body, pointerId: 305);
        await fixture.PointerAsync(DiagramPointerKind.Move, moved, pointerId: 305, buttons: 1);
        await fixture.PointerAsync(DiagramPointerKind.Up, moved, pointerId: 305);
        Assert.Same(before, fixture.Snapshot);
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Equal(tool.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.Equal(0, fixture.State.HistoryStatus.EntryCount);
    }

    [Theory]
    [InlineData("BPMN.ExclusiveGateway")]
    [InlineData("BPMN.ReceiveTask")]
    [InlineData("BPMN.MessageCatchEvent")]
    public async Task A22ExplicitToolsOfferEligibleBodiesWithoutAnchorHandles(string type)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot(sourceType: new(type)));
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        _ = A22SourcePoint(fixture.State.CurrentScene!, A22ViewTaskVisualId);
        var before = fixture.Snapshot;
        var message = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(message.ItemId);
        Assert.False(ConnectionCandidateMetadata.AllowsSource(fixture.State.EditorState.ToolState, A22ViewTaskVisualId));
        Assert.DoesNotContain(fixture.State.CurrentScene!.Items, item =>
            item.Metadata.ContainsKey(Canvas2DConnectorAnchorMetadata.AnchorId));
        var sequence = A22FlowTool("Sequence Flow");
        await fixture.ActivateAsync(sequence.ItemId);
        Assert.Equal(sequence.CreationId, ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.True(ConnectionCandidateMetadata.AllowsSource(fixture.State.EditorState.ToolState, A22ViewTaskVisualId));
        Assert.DoesNotContain(fixture.State.CurrentScene!.Items, item => item.Metadata.ContainsKey(Canvas2DConnectorAnchorMetadata.AnchorId));
        Assert.Same(before, fixture.Snapshot);
    }

    [Fact]
    public async Task A22RevisionWithoutActiveGestureClearsSourceEligibilityAndSelectedTool()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        var tool = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(tool.ItemId);
        Assert.True(ConnectionCandidateMetadata.AllowsSource(fixture.State.EditorState.ToolState, A22ViewTaskVisualId));
        // Public host commands reject an active tool; a canonical lower-layer commit still
        // has to invalidate the issued tool and pending source when its revision changes.
        var command = new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            A22ToolLocalVisual, new(400d, 60d), VisualPlacementMode.Pinned);
        Assert.Equal(OperationStatus.Rejected, (await fixture.ExecuteAsync(command)).Status);
        Assert.True((await DiagramSessionFactory.Resolve(fixture.Session).ExecuteAsync(command)).IsCommitted);
        await fixture.IdleAsync();
        Assert.Null(ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
        Assert.Empty(fixture.State.EditorState.ToolState);
    }

    [Fact]
    public async Task A22ExternalRevisionClearsCapturedMessageGestureAndCannotCommitItsStaleTarget()
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A22ConnectionSnapshot());
        await fixture.SelectAsync(A22ViewTaskVisualId);
        await fixture.IdleAsync();
        var tool = A22FlowTool("Message Flow");
        await fixture.ActivateAsync(tool.ItemId);
        var scene = fixture.State.CurrentScene!;
        var sourcePoint = Center(A22ViewBody(scene, A22ViewTaskId).Bounds);
        await fixture.PointerAsync(DiagramPointerKind.Down, sourcePoint, pointerId: 306);
        await fixture.PointerAsync(DiagramPointerKind.Up, sourcePoint, pointerId: 306);
        Assert.NotNull(ConnectionToolState.GetPendingSource(fixture.State.EditorState));
        // Public host commands reject an active tool; a canonical lower-layer commit still
        // has to invalidate the issued tool and pending source when its revision changes.
        var command = new MoveVisualStateCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            A22ToolLocalVisual, new(400d, 60d), VisualPlacementMode.Pinned);
        Assert.Equal(OperationStatus.Rejected, (await fixture.ExecuteAsync(command)).Status);
        Assert.True((await DiagramSessionFactory.Resolve(fixture.Session).ExecuteAsync(command)).IsCommitted);
        await fixture.IdleAsync();
        var changed = fixture.Snapshot;
        Assert.Null(fixture.State.EditorState.ActiveGesture);
        Assert.Null(ConnectionToolState.GetSelection(fixture.State.EditorState));
        Assert.False(fixture.Session.CaptureState().Interaction.IsAvailable);
        await fixture.PointerAsync(DiagramPointerKind.Up, Center(A22ViewBody(fixture.State.CurrentScene!, A22ToolPeerTask).Bounds), pointerId: 306);
        Assert.Same(changed, fixture.Snapshot);
        Assert.Empty(changed.SemanticModel.Relationships);
        Assert.Equal(1, fixture.State.HistoryStatus.EntryCount);
    }

    private static ToolboxConnectionItemDefinition A22FlowTool(string displayName) =>
        new ToolboxCatalog(BpmnPluginRegistration.N100.ToolboxContributions).ConnectionItems.Single(item => item.DisplayName == displayName);

    private static ConnectorAnchorId A22SourceAnchor(VisualStateId visual) => new(visual.Value + ":source");

    private static PointD A22SourcePoint(Canvas2DScene scene, VisualStateId visual) => Center(Assert.Single(scene.Items,
        item => item.Metadata.TryGetValue(Canvas2DConnectorAnchorMetadata.AnchorId, out var id) &&
            id.TextValue == A22SourceAnchor(visual).Value).Bounds);

    private static DocumentSnapshot A22ConnectionSnapshot(bool existingTargetAnchor = true,
        SemanticTypeId? sourceType = null, bool existingSourceAnchor = true, bool unassignedLocalTask = false)
    {
        var source = A22ViewSnapshot();
        var semantic = new SemanticModelSnapshot(source.DocumentId, source.Revision,
            source.SemanticModel.Elements.Select(element => element.Id == A22ViewTaskId && sourceType is not null
                ? new SemanticElementSnapshot(element.Id, sourceType, element.Properties,
                    element.AttachedToElementId, element.ContainmentKind) : element)
                .Append(BpmnSemanticFactory.CreateTask(A22ToolLocalTask, "LOCAL", "Local", 3)),
            source.SemanticModel.Relationships, source.SemanticModel.NestedScopes, source.SemanticModel.ScopeMemberships,
            source.SemanticModel.ModelProfiles, unassignedLocalTask ? source.SemanticModel.ProfileAssignments :
                source.SemanticModel.ProfileAssignments.Append(
                    new(Inceptus.DiagramEngine.Organizational.Profiles.OrganizationalModelProfile.Id, A22ToolLocalTask, A22ViewPoolId)));
        var visuals = source.VisualModel.VisualStates.Append(new VisualStateSnapshot(A22ToolLocalVisual,
            A22ToolLocalTask, new(350d, 60d), new(120d, 80d), VisualPlacementMode.Pinned)).Select(visual =>
            new VisualStateSnapshot(visual.Id, visual.SemanticElementId, visual.Position, visual.Size, visual.PlacementMode,
                visual.Route, visual.Properties,
                visual.Id == A22ViewTaskVisualId || visual.Id == A22ViewParticipantVisualId
                    ? existingSourceAnchor ? [new ConnectorAnchor(A22SourceAnchor(visual.Id), ConnectorAnchorSide.Bottom, ConnectorAnchorRole.Source, 0)] : []
                    : visual.Id == A22ToolLocalVisual || (visual.Id == A22ToolPeerVisual && existingTargetAnchor)
                        ? [new ConnectorAnchor(new(visual.Id.Value + ":target"), ConnectorAnchorSide.Top, ConnectorAnchorRole.Target, 0)]
                        : [], visual.SourceAnchorId, visual.TargetAnchorId, visual.BoundaryAttachment));
        return new DocumentSnapshot(semantic,
            new VisualModelSnapshot(source.DocumentId, source.Revision, visuals), source.Metadata);
    }
}
