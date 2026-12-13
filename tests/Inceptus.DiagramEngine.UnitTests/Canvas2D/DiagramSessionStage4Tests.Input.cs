using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Geometry;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionStage4Tests
{
    [Fact]
    public async Task HostedEventLabelCommitAndHistoryKeepCompletedPixelsDuringGestureRetirement()
    {
        await using var session = await Create();
        var owner = DiagramSessionFactory.Resolve(session);
        var surface = new Surface();
        await owner.AttachHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var view = session.CaptureState().Guards.View.Value.Value;
        var tool = await session.Toolbox.BeginExternalDropAsync(new(new("bpmn:toolbox:start-event"), ActionArguments.Empty), view);
        var lease = session.CaptureState().SurfaceInfo.Value.Value.Lease;
        var placement = new ClientPointRequest(lease, new(360, 410));
        Assert.Equal(OperationStatus.Succeeded, (await session.Toolbox.PreviewExternalDropAsync(tool.Value.Value, placement)).Status);
        Assert.Equal(OperationStatus.Succeeded, (await session.Toolbox.CommitExternalDropAsync(tool.Value.Value, placement)).Status);
        await Idle(session);
        var guard = session.CaptureState().Guards.Document.Value.Value;
        var visual = Assert.Single(session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates);
        Assert.Equal(OperationStatus.Succeeded, (await session.Commands.ExecuteAsync(
            new Inceptus.DiagramEngine.Bpmn.Commands.UpdateBpmnEventNameCommand(guard.DocumentId, guard.Revision,
                visual.SemanticElementId, "Start review"), guard)).Status);
        await Idle(session);
        var scene = owner.CaptureState().CurrentScene!;
        var label = scene.Items.Single(item => item.Layer == Inceptus.DiagramEngine.Contracts.Canvas2D.Canvas2DSceneLayer.Label &&
            item.Metadata.ContainsKey(Inceptus.DiagramEngine.Canvas2D.Interaction.Canvas2DNodeLabelGestureMetadata.InteractionCapable));
        var start = scene.ViewportTransform.TransformPoint(new(label.Bounds.Left + label.Bounds.Width / 2,
            label.Bounds.Top + label.Bounds.Height / 2)) + new VectorD(surface.Measurement.Origin.X, surface.Measurement.Origin.Y);
        var end = start + new VectorD(20, 0);
        var before = session.Documents.Capture().Value.Value.Document;
        var initialHistory = session.CaptureState().History.EntryCount;
        surface.Presentations.Clear();
        await Pointer(session, surface, DiagramPointerKind.Down, start);
        await Pointer(session, surface, DiagramPointerKind.Move, start + new VectorD(6, 0));
        await Pointer(session, surface, DiagramPointerKind.Move, end);
        await Pointer(session, surface, DiagramPointerKind.Up, end);
        await Idle(session);
        var moved = session.Documents.Capture().Value.Value.Document;
        Assert.Equal(before.Revision.Increment(), moved.Revision);
        Assert.Equal(initialHistory + 1, session.CaptureState().History.EntryCount);
        Assert.False(session.CaptureState().Interaction.IsAvailable);
        Assert.Equal(visual.Position, Assert.Single(moved.VisualModel.VisualStates).Position);
        Assert.Equal(OperationStatus.Succeeded, (await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
        await Idle(session);
        Assert.Equal(OperationStatus.Succeeded, (await session.History.RedoAsync(session.CaptureState().Guards.History.Value.Value)).Status);
        await Idle(session);
        Assert.Contains(DiagramSurfacePresentation.Retained, surface.Presentations);
        Assert.DoesNotContain(DiagramSurfacePresentation.Hidden, surface.Presentations);
        Assert.True(surface.Visible);
    }

    private static async Task<TargetRef.Visual> AddTask(IDiagramSession session, PointD point)
    {
        var existing = session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates.Select(v => v.Id).ToHashSet();
        var tool = await session.Toolbox.BeginExternalDropAsync(new(new("bpmn:toolbox:task"), ActionArguments.Empty), session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, tool.Status);
        var placed = await session.Toolbox.CommitExternalDropAsync(tool.Value.Value, new(session.CaptureState().SurfaceInfo.Value.Value.Lease, point));
        Assert.True(placed.Status == OperationStatus.Succeeded, string.Join(";", placed.Diagnostics));
        await Idle(session);
        var visual = session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates.Single(v => !existing.Contains(v.Id));
        return new(visual.Id, visual.SemanticElementId, SemanticOwnerKind.Element);
    }
    private static ValueTask Pointer(IDiagramSession session, Surface port, DiagramPointerKind kind, PointD point, int button = 0) =>
        DiagramSessionFactory.Resolve(session).DeliverHostingPointerAsync(port, session.CaptureState().SurfaceInfo.Value.Value.Lease.Generation,
            new(kind, 1, button, kind is DiagramPointerKind.Down or DiagramPointerKind.Move ? 1 : 0, true,
                point.X, point.Y, port.Measurement.Origin.X, port.Measurement.Origin.Y, false, false, false, false, 1), CancellationToken.None);

    [Fact]
    public async Task Stage4PointerContextBPreservesSelectionAAndKeyboardHasNoInventedPart()
    {
        await using var session = await Create(); var port = new Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        var a = await AddTask(session, new(250, 350));
        var b = await AddTask(session, new(550, 350));
        await session.Selection.SetAsync(new(SelectionMode.Replace, [a], Primary: a), session.CaptureState().Guards.View.Value.Value);
        var geometry = session.CaptureState().Guards.Geometry.Value.Value;
        var context = await session.Contexts.ResolveAsync(new ContextRequest.Pointer(new(geometry.Surface, new(550, 350)), geometry));
        Assert.Equal(OperationStatus.Succeeded, context.Status);
        Assert.Equal(b, Assert.Single(context.Value.Value.Targets));
        Assert.Equal(a, Assert.Single(session.CaptureState().Selection.Value.Value.Representations));
        Assert.NotNull(context.Value.Value.ActualPart);
        Assert.Equal(new PointD(550, 350), Assert.IsType<AnchorSnapshot>(context.Value.Value.Anchor).ClientPosition);
        var keyboard = await session.Contexts.ResolveAsync(new ContextRequest.Keyboard(session.CaptureState().Guards.Selection.Value.Value));
        Assert.Equal(a, Assert.Single(keyboard.Value.Value.Targets)); Assert.Null(keyboard.Value.Value.ActualPart);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var events = session.WatchAsync(new(), limit.Token).GetAsyncEnumerator();
        Assert.True(await events.MoveNextAsync());
        await Pointer(session, port, DiagramPointerKind.ContextMenu, new(550, 350), 2);
        do { Assert.True(await events.MoveNextAsync()); } while (events.Current.Kind != DiagramNotificationKind.ContextRequested);
        Assert.Equal(b, Assert.Single(events.Current.Context!.Targets));
    }

    [Fact]
    public async Task Stage4BackgroundContextAnchorsAtTheQualifiedPointerAfterZoomAndSurfaceMovement()
    {
        await using var session = await Create();
        var engine = DiagramSessionFactory.Resolve(session);
        var surface = new Surface();
        await engine.AttachHostingSurfaceAsync(surface);
        await InstallEmpty(session);
        var document = session.Documents.Capture().Value.Value.Document;
        var initial = session.CaptureState().Guards;
        Assert.Equal(OperationStatus.Succeeded, (await session.Viewport.ApplyAsync(
            new ViewportIntent.ZoomTo(1.25), initial.View.Value.Value)).Status);
        await Idle(session);
        surface.Measurement = surface.Measurement with { Origin = new(300, 150) };
        await engine.UpdateHostingSurfaceAsync(surface);
        var current = session.CaptureState().Guards.Geometry.Value.Value;
        var click = new ClientPointRequest(current.Surface, new(477.5, 394.125));
        Assert.Equal(OperationStatus.Stale, (await session.Contexts.ResolveAsync(
            new ContextRequest.Pointer(click, initial.Geometry.Value.Value))).Status);

        var result = await session.Contexts.ResolveAsync(new ContextRequest.Pointer(click, current));
        Assert.Equal(OperationStatus.Succeeded, result.Status);
        var context = result.Value.Value;
        Assert.Equal(ContextSource.Pointer, context.Source);
        var target = Assert.IsType<TargetRef.Background>(Assert.Single(context.Targets));
        Assert.Null(context.ActualPart);
        var anchor = Assert.IsType<AnchorSnapshot>(context.Anchor);
        Assert.Equal(target, anchor.Target);
        Assert.Equal(click.ClientPosition, anchor.ClientPosition);
        Assert.Equal(new PointD(177.5, 244.125), anchor.SurfacePosition.Position);
        Assert.Equal(current, anchor.Geometry);
        Assert.True(anchor.Bounds.IsEmpty);
        Assert.False(anchor.IsClipped);
        var mapped = await session.Viewport.MapClientPointAsync(click);
        Assert.Equal(mapped.Value.Value.Document.Position, anchor.DocumentPosition);
        Assert.Equal(OperationStatus.Unavailable, (await session.Contexts.ResolveAsync(
            new ContextRequest.Pointer(new(current.Surface, new(299, 150)), current))).Status);
        Assert.Same(document, session.Documents.Capture().Value.Value.Document);
        Assert.Equal(0, session.CaptureState().History.EntryCount);
        await session.Contexts.ReleaseAsync(context.Token);
    }

    [Fact]
    public async Task Stage4MappingAndFinalDropReadFreshBrowserOrigin()
    {
        await using var session = await Create(); var port = new Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        var lease = session.CaptureState().SurfaceInfo.Value.Value.Lease;
        var before = session.CaptureState().Guards.Geometry.Value.Value;
        port.Measurement = port.Measurement with { Origin = new(300, 450) };
        var mapped = await session.Viewport.MapClientPointAsync(new(lease, new(330, 490)));
        Assert.Equal(new PointD(30, 40), mapped.Value.Value.Surface.Position);
        Assert.True(mapped.Value.Value.Surface.MeasurementGeneration > before.MeasurementGeneration);
        var started = await session.Toolbox.BeginExternalDropAsync(new(new("bpmn:toolbox:task"), ActionArguments.Empty), session.CaptureState().Guards.View.Value.Value);
        port.Measurement = port.Measurement with { Origin = new(100, 200) };
        var result = await session.Toolbox.CommitExternalDropAsync(started.Value.Value, new(lease, new(350, 450)));
        Assert.Equal(OperationStatus.Succeeded, result.Status); await Idle(session);
        var state = session.CaptureState();
        var hit = await session.Contexts.ResolveAsync(new ContextRequest.Pointer(new(lease, new(350, 450)), state.Guards.Geometry.Value.Value));
        Assert.Single(hit.Value.Value.Targets);
    }

    [Fact]
    public async Task Stage4SelectionDoesNotChangeNativeContentGenerationAndViewportFrameIsCoherent()
    {
        await using var session = await Create(); var port = new Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        var a = await AddTask(session, new(300, 350));
        var before = session.CaptureState().Guards.Geometry.Value.Value;
        await session.Selection.SetAsync(new(SelectionMode.Replace, [a], Primary: a), session.CaptureState().Guards.View.Value.Value);
        Assert.Equal(before.ContentGeneration, session.CaptureState().Guards.Geometry.Value.Value.ContentGeneration);
        await session.Viewport.ApplyAsync(new ViewportIntent.Pan(new(20, 10)), session.CaptureState().Guards.View.Value.Value); await Idle(session);
        var state = session.CaptureState();
        Assert.Equal(state.Guards.Geometry.Value.Value.ViewportGeneration, state.SurfaceInfo.Value.Value.LastCompletedFrame.Value.Value.ViewportGeneration);
        Assert.Equal(before.ContentGeneration, state.Guards.Geometry.Value.Value.ContentGeneration);
    }

    [Fact]
    public async Task Stage4RawMoveCommitsOnceAndUndoRedoKeepIdentities()
    {
        await using var session = await Create(); var port = new Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        await AddTask(session, new(300, 350));
        var initial = session.Documents.Capture().Value.Value.Document;
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var notifications = session.WatchAsync(new(), limit.Token).GetAsyncEnumerator();
        Assert.True(await notifications.MoveNextAsync());
        await Pointer(session, port, DiagramPointerKind.Down, new(270, 325));
        await Pointer(session, port, DiagramPointerKind.Move, new(310, 365));
        await Pointer(session, port, DiagramPointerKind.Up, new(310, 365)); await Idle(session);
        var moved = session.Documents.Capture().Value.Value.Document;
        Assert.Equal(initial.Revision.Value + 1, moved.Revision.Value);
        Assert.Equal(initial.VisualModel.VisualStates.Single().Id, moved.VisualModel.VisualStates.Single().Id);
        Assert.NotEqual(initial.VisualModel.VisualStates.Single().Position, moved.VisualModel.VisualStates.Single().Position);
        Assert.False(session.CaptureState().Interaction.IsAvailable);
        do { Assert.True(await notifications.MoveNextAsync()); } while (notifications.Current.Kind != DiagramNotificationKind.InteractionEnded);
        Assert.Equal("Completed", notifications.Current.Reason);
        await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value); await Idle(session);
        Assert.Equivalent(initial.VisualModel.VisualStates, session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates);
        await session.History.RedoAsync(session.CaptureState().Guards.History.Value.Value); await Idle(session);
        Assert.Equivalent(moved.VisualModel.VisualStates, session.Documents.Capture().Value.Value.Document.VisualModel.VisualStates);
    }

    [Fact]
    public async Task Stage4CloseHidesOldPixelsAndReplacementRetiresArmedToolAndOldLease()
    {
        await using var session = await Create(); var port = new Surface();
        var owner = DiagramSessionFactory.Resolve(session);
        await owner.AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        var old = session.CaptureState().SurfaceInfo.Value.Value.Lease;
        var tool = await session.Toolbox.ActivateAsync(new(new("bpmn:toolbox:task"), ActionArguments.Empty), session.CaptureState().Guards.View.Value.Value);
        await InstallEmpty(session);
        Assert.False(session.CaptureState().Interaction.IsAvailable);
        Assert.NotSame(old, session.CaptureState().SurfaceInfo.Value.Value.Lease);
        Assert.Equal(OperationStatus.NoChange, (await session.Editing.CancelAsync(tool.Value.Value)).Status);
        await session.CloseDocumentAsync(session.CaptureState().Guards.Document.Value.Value);
        Assert.False(port.Visible); Assert.False(session.CaptureState().Guards.Geometry.IsAvailable);
        Assert.Equal(DiagramLifecycle.Empty, session.CaptureState().Lifecycle);
        Assert.Equal(OperationStatus.Stale, (await session.Viewport.FocusCanvasAsync(old)).Status);
        await InstallEmpty(session); Assert.True(port.Visible);
    }

    [Fact]
    public async Task Stage4ExplicitConnectionIntentUsesRegisteredPolicyAndOneHistoryCommit()
    {
        await using var session = await Create(); var port = new Surface();
        await DiagramSessionFactory.Resolve(session).AttachHostingSurfaceAsync(port); await InstallEmpty(session);
        var source = await AddTask(session, new(300, 350));
        await AddTask(session, new(550, 350));
        var before = session.Documents.Capture().Value.Value.Document;
        var invalid = await session.Editing.BeginAsync(new(InteractionKind.Connect, [source], RegisteredOperationId: "missing"), session.CaptureState().Guards.Geometry.Value.Value);
        Assert.Equal(OperationStatus.Rejected, invalid.Status);
        var started = await session.Editing.BeginAsync(new(InteractionKind.Connect, [source], RegisteredOperationId: "bpmn:connection-creation/sequence-flow"), session.CaptureState().Guards.Geometry.Value.Value);
        Assert.Equal(OperationStatus.Succeeded, started.Status);
        await Pointer(session, port, DiagramPointerKind.Down, new(270, 325));
        await Pointer(session, port, DiagramPointerKind.Up, new(270, 325));
        await Pointer(session, port, DiagramPointerKind.Down, new(520, 325));
        await Pointer(session, port, DiagramPointerKind.Up, new(520, 325)); await Idle(session);
        var after = session.Documents.Capture().Value.Value.Document;
        Assert.Equal(before.Revision.Value + 1, after.Revision.Value);
        Assert.Single(after.SemanticModel.Relationships);
        await session.History.UndoAsync(session.CaptureState().Guards.History.Value.Value); await Idle(session);
        Assert.Empty(session.Documents.Capture().Value.Value.Document.SemanticModel.Relationships);
    }

    [Fact]
    public async Task Stage4TwoSessionsDoNotShareSurfaceOrContextAuthority()
    {
        await using var a = await Create(); await using var b = await Create();
        var first = new Surface(); var second = new Surface();
        await DiagramSessionFactory.Resolve(a).AttachHostingSurfaceAsync(first);
        await DiagramSessionFactory.Resolve(b).AttachHostingSurfaceAsync(second);
        await InstallEmpty(a); await InstallEmpty(b);
        var lease = a.CaptureState().SurfaceInfo.Value.Value.Lease;
        Assert.Equal(OperationStatus.Stale, (await b.Viewport.MapClientPointAsync(new(lease, new(100, 200)))).Status);
        await a.DisposeAsync();
        Assert.True(first.Disposed); Assert.False(second.Disposed); Assert.True(second.Visible);
        await AddTask(b, new(250, 350));
    }
}
