using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Reflection;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.History;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Text;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Runtime.Commands;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class PhaseL5NativeContextGeometryIntegrationTests
{
    private static readonly ElementPropertyFieldId NameFieldId =
        NeutralDemoPropertiesSchemas.NameFieldId;
    private static readonly ElementPropertyFieldId ElementNumberFieldId =
        NeutralDemoPropertiesSchemas.ElementNumberFieldId;
    private static readonly ElementPropertyFieldId DescriptionFieldId =
        NeutralDemoPropertiesSchemas.DescriptionFieldId;
    private static readonly VisualStateId AlphaId = new("demo:visual:alpha");
    private static readonly VisualStateId BetaId = new("demo:visual:beta");
    private static readonly VisualStateId GammaId = new("demo:visual:gamma");
    private static readonly VisualStateId AlphaBetaConnectorId =
        new("demo:visual:alpha-beta");
    private static readonly VisualStateId BetaGammaConnectorId =
        new("demo:visual:beta-gamma");

    [Fact]
    public async Task ContextMenuUsesCanonicalHitSelectionRulesAndNormalizesHelpersToOwner()
    {
        await using var harness = await NativeFixture.CreateAsync();
        var session = harness.Session;
        var initialDocument = CaptureDocument(session);
        var initialRevision = session.CaptureState().DocumentRevision;
        var initialHistory = session.CaptureState().HistoryStatus;

        var scene = CurrentScene(session);
        var betaBody = MovableContent(scene, BetaId);
        await harness.ContextMenuDocumentPointAsync(
            scene,
            new PointD(betaBody.Bounds.Left + 20d, betaBody.Bounds.Top + 18d));

        AssertSelection(session, BetaId);
        Assert.Equal(BetaId, harness.Context?.TargetOrigin?.VisualStateId);

        scene = CurrentScene(session);
        var gammaLabel = Label(scene, GammaId);
        await harness.ContextMenuDocumentPointAsync(scene, Center(gammaLabel.Bounds));

        AssertSelection(session, GammaId);
        Assert.Equal(GammaId, harness.Context?.TargetOrigin?.VisualStateId);

        await SetSelectionAsync(session, AlphaId, BetaId);
        scene = CurrentScene(session);
        var betaLabel = Label(scene, BetaId);
        await harness.ContextMenuDocumentPointAsync(scene, Center(betaLabel.Bounds));

        AssertSelection(session, AlphaId, BetaId);
        Assert.Equal(BetaId, harness.Context?.TargetOrigin?.VisualStateId);
        scene = CurrentScene(session);
        await harness.ContextMenuDocumentPointAsync(scene, new PointD(-500d, -500d));

        AssertSelection(session, AlphaId, BetaId);
        Assert.Null(harness.Context?.TargetOrigin);

        await SetSelectionAsync(session, GammaId);
        scene = CurrentScene(session);
        var northEdge = ResizeInteraction(scene, GammaId, "north");
        await harness.ContextMenuDocumentPointAsync(scene, Center(northEdge.Bounds));

        AssertSelection(session, GammaId);
        Assert.Equal(GammaId, harness.Context?.TargetOrigin?.VisualStateId);

        scene = CurrentScene(session);
        var northWest = ResizeInteraction(scene, GammaId, "northwest");
        await harness.ContextMenuDocumentPointAsync(scene, Center(northWest.Bounds));

        AssertSelection(session, GammaId);
        Assert.Equal(GammaId, harness.Context?.TargetOrigin?.VisualStateId);
        Assert.Equal(initialRevision, session.CaptureState().DocumentRevision);
        Assert.Equal(initialHistory, session.CaptureState().HistoryStatus);
        Assert.Same(initialDocument, CaptureDocument(session));
    }

    [Fact]
    public async Task StraightConnectorPathAndSelectedEndpointsNormalizeWithoutPersistenceAcrossViewportChanges()
    {
        await using var harness = await NativeFixture.CreateAsync(devicePixelRatio: 2d);
        var session = harness.Session;
        var initialDocument = CaptureDocument(session);
        var initialState = session.CaptureState();
        var initialCounters = harness.CaptureCounters();
        var initialEventCount = harness.Events.Events.Count;
        var scene = CurrentScene(session);
        var connector = Connector(scene, AlphaBetaConnectorId);
        var path = DocumentPath(connector);

        Assert.Equal(2, path.Length);
        Assert.Empty(ConnectorEndpoints(scene, AlphaBetaConnectorId));
        var lineMiddle = new PointD(
            (path[0].X + path[1].X) / 2d,
            (path[0].Y + path[1].Y) / 2d);

        await harness.ContextMenuDocumentPointAsync(scene, lineMiddle);

        AssertSelection(session, AlphaBetaConnectorId);
        Assert.Equal(AlphaBetaConnectorId,
            harness.Context?.TargetOrigin?.VisualStateId);
        Assert.Same(initialDocument, CaptureDocument(session));
        Assert.Equal(initialState.DocumentRevision, session.CaptureState().DocumentRevision);
        Assert.Equal(initialState.HistoryStatus, session.CaptureState().HistoryStatus);
        Assert.Equal(initialEventCount, harness.Events.Events.Count);
        AssertSceneOnlyChange(initialCounters, harness.CaptureCounters());

        scene = CurrentScene(session);
        connector = Connector(scene, AlphaBetaConnectorId);
        path = DocumentPath(connector);
        var endpoints = ConnectorEndpoints(scene, AlphaBetaConnectorId);
        var start = Assert.Single(endpoints, item => EndpointRole(item) ==
            Canvas2DConnectorEndpointMetadata.StartEndpointRole);
        var end = Assert.Single(endpoints, item => EndpointRole(item) ==
            Canvas2DConnectorEndpointMetadata.EndEndpointRole);
        Assert.Empty(RouteBendHandles(scene, AlphaBetaConnectorId));
        Assert.Equal(path[0], Center(start.Bounds));
        Assert.Equal(path[^1], Center(end.Bounds));
        Assert.NotEqual(start.Id, end.Id);

        foreach (var endpoint in new[] { start, end })
        {
            await harness.ContextMenuDocumentPointAsync(
                CurrentScene(session),
                Center(endpoint.Bounds));
            Assert.Equal(AlphaBetaConnectorId,
                harness.Context?.TargetOrigin?.VisualStateId);
            Assert.Equal(new SemanticElementId("demo:alpha-beta"),
                CaptureDocument(session).VisualModel.VisualStates.Single(v => v.Id == AlphaBetaConnectorId).SemanticElementId);
        }

        var beforeEndpointDragDocument = CaptureDocument(session);
        var beforeEndpointDragState = session.CaptureState();
        var beforeEndpointDragCounters = harness.CaptureCounters();
        var beforeEndpointDragEvents = harness.Events.Events.Count;
        var direction = path[1] - path[0];
        var length = Math.Sqrt((direction.X * direction.X) +
            (direction.Y * direction.Y));
        var unit = new VectorD(direction.X / length, direction.Y / length);
        var startPoint = Center(start.Bounds);
        var draggedPoint = startPoint + (unit * 20d);
        await harness.DownDocumentPointAsync(
            CurrentScene(session),
            startPoint,
            pointerId: 501L);
        await harness.MoveDocumentPointAsync(
            CurrentScene(session),
            draggedPoint,
            pointerId: 501L,
            buttons: 1);
        await harness.UpDocumentPointAsync(
            CurrentScene(session),
            draggedPoint,
            pointerId: 501L);

        var afterEndpointDragState = session.CaptureState();
        Assert.Null(afterEndpointDragState.EditorState.ActiveGesture);
        Assert.Same(beforeEndpointDragDocument, CaptureDocument(session));
        Assert.Equal(beforeEndpointDragState.DocumentRevision,
            afterEndpointDragState.DocumentRevision);
        Assert.Equal(beforeEndpointDragState.HistoryStatus,
            afterEndpointDragState.HistoryStatus);
        Assert.Equal(beforeEndpointDragCounters, harness.CaptureCounters());
        Assert.Equal(beforeEndpointDragEvents, harness.Events.Events.Count);
        AssertSelection(session, AlphaBetaConnectorId);

        foreach (var zoom in new[] { 0.75d, 1d, 1.5d })
        {
            var viewport = session.CaptureState().EditorState.Viewport;
            var zoomResult = await session.UpdateViewportAsync(new ViewportSnapshot(
                zoom,
                viewport.Pan,
                viewport.VisibleDocumentRegion));
            Assert.True(zoomResult.Succeeded);
            scene = CurrentScene(session);
            connector = Connector(scene, AlphaBetaConnectorId);
            path = DocumentPath(connector);
            AssertEndpointsMatchPath(scene, AlphaBetaConnectorId, path);
            lineMiddle = new PointD(
                (path[0].X + path[1].X) / 2d,
                (path[0].Y + path[1].Y) / 2d);
            await harness.ContextMenuDocumentPointAsync(scene, lineMiddle);
            Assert.Equal(AlphaBetaConnectorId,
                harness.Context?.TargetOrigin?.VisualStateId);
        }

        await harness.ResizeAsync(new Canvas2DSurfaceSize(960d, 540d, 1.25d));
        scene = CurrentScene(session);
        connector = Connector(scene, AlphaBetaConnectorId);
        path = DocumentPath(connector);
        AssertEndpointsMatchPath(scene, AlphaBetaConnectorId, path);
        lineMiddle = new PointD(
            (path[0].X + path[1].X) / 2d,
            (path[0].Y + path[1].Y) / 2d);
        await harness.ContextMenuDocumentPointAsync(scene, lineMiddle);
        Assert.Equal(AlphaBetaConnectorId,
            harness.Context?.TargetOrigin?.VisualStateId);
        Assert.Equal(initialState.DocumentRevision, session.CaptureState().DocumentRevision);
        Assert.Equal(initialState.HistoryStatus, session.CaptureState().HistoryStatus);
        Assert.Same(initialDocument, CaptureDocument(session));
        Assert.Equal(initialEventCount, harness.Events.Events.Count);

        var semanticBeforeGeometryChanges = Relationship(
            initialDocument,
            new SemanticElementId("demo:alpha-beta"));
        var connectorVisualBefore = initialDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId);
        var beforeMovePath = path;
        var alpha = initialDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaId);
        var move = await session.ExecuteAsync(new MoveVisualStateCommand(
            initialDocument.DocumentId,
            initialDocument.Revision,
            AlphaId,
            alpha.Position + new VectorD(24d, 16d),
            VisualPlacementMode.Pinned));
        Assert.True(move.IsCommitted);
        await session.WaitForIdleAsync();
        var movedDocument = CaptureDocument(session);
        var movedScene = CurrentScene(session);
        var movedPath = DocumentPath(Connector(movedScene, AlphaBetaConnectorId));
        Assert.NotEqual(beforeMovePath[0], movedPath[0]);
        Assert.Equal(beforeMovePath[^1], movedPath[^1]);
        AssertEndpointsMatchPath(movedScene, AlphaBetaConnectorId, movedPath);
        Assert.Equal(semanticBeforeGeometryChanges, Relationship(
            movedDocument,
            semanticBeforeGeometryChanges.Id));
        Assert.Equal(connectorVisualBefore.Route,
            movedDocument.VisualModel.VisualStates.Single(
                visual => visual.Id == AlphaBetaConnectorId).Route);

        var beta = movedDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == BetaId);
        var resize = await session.ExecuteAsync(new ResizeVisualStateCommand(
            movedDocument.DocumentId,
            movedDocument.Revision,
            BetaId,
            new RectD(
                beta.Position.X,
                beta.Position.Y,
                beta.Size.Width + 20d,
                beta.Size.Height + 30d),
            VisualPlacementMode.Pinned));
        Assert.True(resize.IsCommitted);
        await session.WaitForIdleAsync();
        var resizedDocument = CaptureDocument(session);
        var resizedScene = CurrentScene(session);
        var resizedPath = DocumentPath(Connector(resizedScene, AlphaBetaConnectorId));
        Assert.Equal(movedPath[0], resizedPath[0]);
        Assert.NotEqual(movedPath[^1], resizedPath[^1]);
        AssertEndpointsMatchPath(resizedScene, AlphaBetaConnectorId, resizedPath);
        Assert.Equal(semanticBeforeGeometryChanges, Relationship(
            resizedDocument,
            semanticBeforeGeometryChanges.Id));
        Assert.Equal(connectorVisualBefore.Route,
            resizedDocument.VisualModel.VisualStates.Single(
                visual => visual.Id == AlphaBetaConnectorId).Route);

        await harness.SetNameAsync(AlphaBetaConnectorId, "event");
        AssertRelationshipData(CaptureDocument(session), new("demo:alpha-beta"), "event", "Initial Alpha to Beta description");

        await SetSelectionAsync(session, AlphaId);
        var labelScene = CurrentScene(session);
        Assert.Empty(ConnectorEndpoints(labelScene, AlphaBetaConnectorId));
        var connectorLabel = Assert.Single(LabelLines(labelScene, AlphaBetaConnectorId));
        var labelPoint = DocumentTextAnchor(connectorLabel);
        await harness.ClickDocumentPointAsync(labelScene, labelPoint, pointerId: 502L);
        AssertSelection(session, AlphaBetaConnectorId);
        labelScene = CurrentScene(session);
        AssertEndpointsMatchPath(
            labelScene,
            AlphaBetaConnectorId,
            DocumentPath(Connector(labelScene, AlphaBetaConnectorId)));
        await harness.ContextMenuDocumentPointAsync(labelScene, labelPoint);
        Assert.Equal(AlphaBetaConnectorId,
            harness.Context?.TargetOrigin?.VisualStateId);
    }

    private static void AssertRelationshipData(
        DocumentSnapshot document,
        SemanticElementId relationshipId,
        string expectedName,
        string expectedDescription)
    {
        Assert.True(document.SemanticModel.TryGetRelationship(
            relationshipId,
            out var relationship));
        var semantic = Assert.IsType<
            global::Inceptus.DiagramEngine.Contracts.Semantics.SemanticRelationshipSnapshot>(
                relationship);
        Assert.Equal(expectedName,
            semantic.Properties[NeutralDemoPipeline.LabelPropertyKey].TextValue);
        Assert.Equal(expectedDescription,
            semantic.Properties[NeutralDemoPipeline.DescriptionPropertyKey].TextValue);
        Assert.False(semantic.Properties.ContainsKey(
            NeutralDemoPipeline.ElementNumberPropertyKey));
    }

    [Theory]
    [InlineData("east", -70d, 0d)]
    [InlineData("west", 70d, 0d)]
    [InlineData("northwest", 70d, 10d)]
    [InlineData("southeast", -70d, 10d)]
    public async Task LongNameReflowsInResizePreviewCommitUndoAndRedoWithoutTextPersistence(
        string role,
        double deltaX,
        double deltaY)
    {
        const string longName = "Beta sales order verification process";
        await using var harness = await NativeFixture.CreateAsync();
        var session = harness.Session;
        await SetSelectionAsync(session, BetaId);
        await harness.SetNameAsync(BetaId, longName);

        var baselineState = session.CaptureState();
        var baselineDocument = CaptureDocument(session);
        var baselineScene = CurrentScene(session);
        var baselineNode = MovableContent(baselineScene, BetaId);
        var baselineLines = LabelLines(baselineScene, BetaId);
        var baselineContents = baselineLines.Select(static line => line.Geometry.Content).ToArray();
        var start = Center(ResizeInteraction(baselineScene, BetaId, role).Bounds);
        var finish = start + new VectorD(deltaX, deltaY);
        var baselineCounters = harness.CaptureCounters();
        var baselineEvents = harness.Events.Events.Count;
        const long pointerId = 300;

        await harness.DownDocumentPointAsync(
            baselineScene,
            start,
            pointerId);
        var pressedState = session.CaptureState();
        var pressedCounters = harness.CaptureCounters();

        Assert.NotNull(pressedState.EditorState.ActiveGesture);
        Assert.Equal(baselineState.DocumentRevision, pressedState.DocumentRevision);
        Assert.Equal(baselineState.HistoryStatus, pressedState.HistoryStatus);
        Assert.Equal(baselineEvents, harness.Events.Events.Count);
        AssertSceneOnlyChange(baselineCounters, pressedCounters);

        await harness.MoveDocumentPointAsync(
            pressedState.CurrentScene!,
            finish,
            pointerId,
            buttons: 1);
        var previewState = session.CaptureState();
        var previewCounters = harness.CaptureCounters();
        var previewNode = ResizePreviewNode(
            previewState.CurrentScene!,
            BetaId,
            baselineNode.Id);
        var previewLines = ResizePreviewLabelLines(previewState.CurrentScene!, BetaId);

        Assert.True(previewNode.Bounds.Width < baselineNode.Bounds.Width);
        Assert.True(previewLines.Length > baselineLines.Length);
        AssertWrappedText(longName, previewLines);
        AssertCenteredBlock(previewNode.Bounds, previewLines);
        Assert.Equal(baselineState.DocumentRevision, previewState.DocumentRevision);
        Assert.Equal(baselineState.HistoryStatus, previewState.HistoryStatus);
        Assert.Equal(baselineEvents, harness.Events.Events.Count);
        Assert.Same(baselineDocument, CaptureDocument(session));
        AssertSceneOnlyChange(pressedCounters, previewCounters);

        await harness.UpDocumentPointAsync(
            previewState.CurrentScene!,
            finish,
            pointerId);
        await session.WaitForIdleAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        var committedState = session.CaptureState();
        var committedCounters = harness.CaptureCounters();
        var committedLines = LabelLines(committedState.CurrentScene!, BetaId);

        Assert.Equal(baselineState.DocumentRevision.Increment(), committedState.DocumentRevision);
        Assert.Equal(new HistoryStatus(2, canUndo: true, canRedo: false),
            committedState.HistoryStatus);
        Assert.Equal(previewNode.Bounds, MovableContent(committedState.CurrentScene!, BetaId).Bounds);
        Assert.Equal(
            previewLines.Select(static line => line.Geometry.Content),
            committedLines.Select(static line => line.Geometry.Content));
        AssertCenteredBlock(previewNode.Bounds, committedLines);
        Assert.Equal(
            longName,
            NativeName(session, BetaId));
        AssertOnePipelineWithoutLayout(previewCounters, committedCounters);
        await harness.WaitForEventCountAsync(baselineEvents + 1);

        await harness.Session.UndoAsync();
        await session.WaitForIdleAsync();
        var undoneState = session.CaptureState();
        Assert.Equal(baselineNode.Bounds, MovableContent(undoneState.CurrentScene!, BetaId).Bounds);
        Assert.Equal(
            baselineContents,
            LabelLines(undoneState.CurrentScene!, BetaId)
                .Select(static line => line.Geometry.Content));
        Assert.Equal(
            longName,
            NativeName(session, BetaId));

        await harness.Session.RedoAsync();
        await session.WaitForIdleAsync();
        var redoneState = session.CaptureState();
        Assert.Equal(previewNode.Bounds, MovableContent(redoneState.CurrentScene!, BetaId).Bounds);
        Assert.Equal(
            committedLines.Select(static line => line.Geometry.Content),
            LabelLines(redoneState.CurrentScene!, BetaId)
                .Select(static line => line.Geometry.Content));
        Assert.Equal(
            longName,
            NativeName(session, BetaId));
    }

    [Theory]
    [InlineData(0.75d, 1d)]
    [InlineData(1d, 1.25d)]
    [InlineData(1.5d, 2d)]
    public async Task LogicalWrappingIsInvariantAcrossZoomAndDevicePixelRatio(
        double zoom,
        double devicePixelRatio)
    {
        const string longName = "Beta sales order verification process";
        await using var harness = await NativeFixture.CreateAsync(devicePixelRatio);
        var session = harness.Session;
        await SetSelectionAsync(session, BetaId);
        await harness.SetNameAsync(BetaId, longName);

        var beforeState = session.CaptureState();
        var beforeDocument = CaptureDocument(session);
        var beforeCounters = harness.CaptureCounters();
        var beforeLines = LabelLines(beforeState.CurrentScene!, BetaId);
        Assert.Equal(
            ["Beta sales order", "verification process"],
            beforeLines.Select(static line => line.Geometry.Content));

        var source = beforeState.EditorState;
        var viewportOnly = new EditorStateSnapshot(
            source.Selection,
            source.HoveredObjectId,
            source.ActiveToolId,
            source.FocusTargetId,
            new ViewportSnapshot(zoom, source.Viewport.Pan),
            source.ActiveGesture,
            source.TemporaryFeedback,
            source.ToolState);
        Assert.True((await session.UpdateEditorStateAsync(viewportOnly)).Succeeded);
        var afterState = session.CaptureState();
        var afterCounters = harness.CaptureCounters();
        var afterLines = LabelLines(afterState.CurrentScene!, BetaId);

        Assert.Equal(zoom, afterState.EditorState.Viewport.Zoom);
        Assert.Equal(
            beforeLines.Select(static line => line.Geometry.Content),
            afterLines.Select(static line => line.Geometry.Content));
        Assert.Equal(
            beforeLines.Select(DocumentTextAnchor),
            afterLines.Select(DocumentTextAnchor));
        Assert.Equal(beforeState.DocumentRevision, afterState.DocumentRevision);
        Assert.Equal(beforeState.HistoryStatus, afterState.HistoryStatus);
        Assert.Same(beforeDocument, CaptureDocument(session));
        AssertSceneOnlyChange(beforeCounters, afterCounters);
    }

    private static string NativeName(EditingSession session, VisualStateId id)
    {
        var document = CaptureDocument(session);
        var visual = document.VisualModel.VisualStates.Single(v => v.Id == id);
        Assert.True(document.SemanticModel.TryGetElement(visual.SemanticElementId, out var element));
        Assert.NotNull(element);
        return element.Properties[NeutralDemoPipeline.LabelPropertyKey].TextValue;
    }

    [Fact]
    public async Task ConnectorLabelDragIsSceneOnlyUntilCommitAndFollowsRouteChanges()
    {
        await using var harness = await NativeFixture.CreateAsync(devicePixelRatio: 2d);
        var session = harness.Session;
        await SetSelectionAsync(session, BetaGammaConnectorId);
        await harness.SetNameAsync(BetaGammaConnectorId, "Approved");

        var semanticBefore = Relationship(CaptureDocument(session));
        var scene = CurrentScene(session);
        AssertEndpointsMatchPath(
            scene,
            BetaGammaConnectorId,
            DocumentPath(Connector(scene, BetaGammaConnectorId)));
        Assert.Single(RouteBendHandles(scene, BetaGammaConnectorId));
        var label = Assert.Single(LabelLines(scene, BetaGammaConnectorId));
        var originalAnchor = DocumentTextAnchor(label);
        var dragDelta = new VectorD(72d, 26d);
        var pointerStart = new PointD(label.Bounds.Left + 1d, originalAnchor.Y);
        var pointerTarget = pointerStart + dragDelta;
        var convertedDelta = Canvas2DRenderer.ConvertCssToDocument(scene,
            scene.ViewportTransform.TransformPoint(pointerTarget)) -
            Canvas2DRenderer.ConvertCssToDocument(scene, scene.ViewportTransform.TransformPoint(pointerStart));
        var targetAnchor = originalAnchor + convertedDelta;
        var before = session.CaptureState();
        var beforeCounters = harness.CaptureCounters();
        var beforeEvents = harness.Events.Events.Count;

        await harness.DownDocumentPointAsync(scene, pointerStart, pointerId: 401L);
        var pressed = session.CaptureState();
        Assert.NotNull(pressed.EditorState.ActiveGesture);
        Assert.Equal(before.DocumentRevision, pressed.DocumentRevision);
        Assert.Equal(before.HistoryStatus, pressed.HistoryStatus);
        Assert.Equal(beforeEvents, harness.Events.Events.Count);
        AssertSceneOnlyChange(beforeCounters, harness.CaptureCounters());

        var beforeMoveCounters = harness.CaptureCounters();
        await harness.MoveDocumentPointAsync(
            pressed.CurrentScene!,
            pointerTarget,
            pointerId: 401L,
            buttons: 1);
        var preview = session.CaptureState();
        Assert.Equal(before.DocumentRevision, preview.DocumentRevision);
        Assert.Equal(before.HistoryStatus, preview.HistoryStatus);
        Assert.Equal(beforeEvents, harness.Events.Events.Count);
        AssertSceneOnlyChange(beforeMoveCounters, harness.CaptureCounters());
        var previewLine = Assert.Single(preview.CurrentScene!.Items, item =>
            item.Layer == Canvas2DSceneLayer.Overlay &&
            item.Origin.VisualStateId == BetaGammaConnectorId &&
            item.Origin.StableSourceKey?.StartsWith(
                "connector-label-preview:",
                StringComparison.Ordinal) == true);
        Assert.Equal(targetAnchor, DocumentTextAnchor(previewLine));

        var beforeReleaseCounters = harness.CaptureCounters();
        await harness.UpDocumentPointAsync(
            preview.CurrentScene!,
            pointerTarget,
            pointerId: 401L);
        await harness.WaitForEventCountAsync(beforeEvents + 1);
        await session.WaitForIdleAsync();
        var committed = session.CaptureState();
        Assert.Null(committed.EditorState.ActiveGesture);
        Assert.Equal(before.DocumentRevision.Increment(), committed.DocumentRevision);
        Assert.Equal(before.HistoryStatus.EntryCount + 1,
            committed.HistoryStatus.EntryCount);
        Assert.Equal(MoveLabelCommand.KnownTypeId,
            harness.Events.Events.Last().CommandTypeId);
        AssertSceneOnlyChange(
            beforeReleaseCounters,
            harness.CaptureCounters());
        AssertSelection(session, BetaGammaConnectorId);
        Assert.Equal(semanticBefore, Relationship(CaptureDocument(session)));
        var connectorVisual = CaptureDocument(session).VisualModel.VisualStates.Single(
            visual => visual.Id == BetaGammaConnectorId);
        Assert.True(ConnectorLabelPlacement.TryRead(
            connectorVisual.Properties,
            out var committedPlacement));
        Assert.NotNull(committedPlacement);
        Assert.InRange(committedPlacement.PathPosition, 0d, 1d);
        Assert.Equal(targetAnchor,
            DocumentTextAnchor(Assert.Single(LabelLines(
                committed.CurrentScene!,
                BetaGammaConnectorId))));

        var placementDocument = CaptureDocument(session);
        var placementCounters = harness.CaptureCounters();
        await harness.Session.UndoAsync();
        await harness.WaitForEventCountAsync(beforeEvents + 2);
        var undoneVisual = CaptureDocument(session).VisualModel.VisualStates.Single(
            visual => visual.Id == BetaGammaConnectorId);
        Assert.False(ConnectorLabelPlacement.TryRead(undoneVisual.Properties, out _));
        Assert.Equal(originalAnchor,
            DocumentTextAnchor(Assert.Single(LabelLines(
                CurrentScene(session),
                BetaGammaConnectorId))));
        AssertSceneOnlyChange(placementCounters, harness.CaptureCounters());

        var undoCounters = harness.CaptureCounters();
        await harness.Session.RedoAsync();
        await harness.WaitForEventCountAsync(beforeEvents + 3);
        Assert.Equal(
            placementDocument.VisualModel.VisualStates.AsEnumerable(),
            CaptureDocument(session).VisualModel.VisualStates.AsEnumerable());
        Assert.Equal(targetAnchor,
            DocumentTextAnchor(Assert.Single(LabelLines(
                CurrentScene(session),
                BetaGammaConnectorId))));
        AssertSceneOnlyChange(undoCounters, harness.CaptureCounters());

        var beforeNodeMoveAnchor = DocumentTextAnchor(Assert.Single(LabelLines(
            CurrentScene(session),
            BetaGammaConnectorId)));
        var beforeNodeMoveDocument = CaptureDocument(session);
        var beta = beforeNodeMoveDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == BetaId);
        var moveResult = await session.ExecuteAsync(new MoveVisualStateCommand(
            beforeNodeMoveDocument.DocumentId,
            beforeNodeMoveDocument.Revision,
            BetaId,
            beta.Position + new VectorD(25d, 18d),
            VisualPlacementMode.Pinned));
        Assert.True(moveResult.IsCommitted);
        await session.WaitForIdleAsync();
        var afterNodeMove = CaptureDocument(session);
        var afterMoveVisual = afterNodeMove.VisualModel.VisualStates.Single(
            visual => visual.Id == BetaGammaConnectorId);
        Assert.Equal(committedPlacement,
            ConnectorLabelPlacement.Resolve(afterMoveVisual.Properties));
        Assert.Equal(semanticBefore, Relationship(afterNodeMove));
        Assert.NotEqual(beforeNodeMoveAnchor,
            DocumentTextAnchor(Assert.Single(LabelLines(
                CurrentScene(session),
                BetaGammaConnectorId))));
        var afterMoveScene = CurrentScene(session);
        AssertEndpointsMatchPath(
            afterMoveScene,
            BetaGammaConnectorId,
            DocumentPath(Connector(afterMoveScene, BetaGammaConnectorId)));

        var beforeNodeResizeAnchor = DocumentTextAnchor(Assert.Single(LabelLines(
            CurrentScene(session),
            BetaGammaConnectorId)));
        var beforeNodeResizeDocument = CaptureDocument(session);
        var beforeNodeResizeState = session.CaptureState();
        var beforeNodeResizeCounters = harness.CaptureCounters();
        var beforeNodeResizeEvents = harness.Events.Events.Count;
        var gamma = beforeNodeResizeDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == GammaId);
        var resizeResult = await session.ExecuteAsync(new ResizeVisualStateCommand(
            beforeNodeResizeDocument.DocumentId,
            beforeNodeResizeDocument.Revision,
            GammaId,
            new RectD(
                gamma.Position.X,
                gamma.Position.Y,
                gamma.Size.Width + 30d,
                gamma.Size.Height + 24d),
            VisualPlacementMode.Pinned));
        Assert.True(resizeResult.IsCommitted);
        await harness.WaitForEventCountAsync(beforeNodeResizeEvents + 1);
        await session.WaitForIdleAsync();
        var afterNodeResizeState = session.CaptureState();
        var afterNodeResize = CaptureDocument(session);
        Assert.Equal(
            beforeNodeResizeState.DocumentRevision.Increment(),
            afterNodeResizeState.DocumentRevision);
        Assert.Equal(
            beforeNodeResizeState.HistoryStatus.EntryCount + 1,
            afterNodeResizeState.HistoryStatus.EntryCount);
        Assert.Equal(
            ResizeVisualStateCommand.KnownTypeId,
            harness.Events.Events.Last().CommandTypeId);
        AssertOnePipelineWithoutLayout(beforeNodeResizeCounters, harness.CaptureCounters());
        Assert.Equal(committedPlacement,
            ConnectorLabelPlacement.Resolve(afterNodeResize.VisualModel.VisualStates.Single(
                visual => visual.Id == BetaGammaConnectorId).Properties));
        Assert.Equal(semanticBefore, Relationship(afterNodeResize));
        Assert.NotEqual(beforeNodeResizeAnchor,
            DocumentTextAnchor(Assert.Single(LabelLines(
                CurrentScene(session),
                BetaGammaConnectorId))));
        var afterResizeScene = CurrentScene(session);
        AssertEndpointsMatchPath(
            afterResizeScene,
            BetaGammaConnectorId,
            DocumentPath(Connector(afterResizeScene, BetaGammaConnectorId)));

        await SetSelectionAsync(session, BetaGammaConnectorId);
        var bendScene = CurrentScene(session);
        var bendHandle = bendScene.Items.Single(item =>
            item.Origin.VisualStateId == BetaGammaConnectorId &&
            item.Origin.StableSourceKey?.StartsWith(
                "route-bend-handle:",
                StringComparison.Ordinal) == true);
        var bendPoint = Center(bendHandle.Bounds);
        await harness.DownDocumentPointAsync(bendScene, bendPoint, pointerId: 402L);
        var bendPressed = session.CaptureState();
        var bendTarget = bendPoint + new VectorD(0d, 22d);
        await harness.MoveDocumentPointAsync(
            bendPressed.CurrentScene!,
            bendTarget,
            pointerId: 402L,
            buttons: 1);
        var bendPreview = session.CaptureState();
        await harness.UpDocumentPointAsync(
            bendPreview.CurrentScene!,
            bendTarget,
            pointerId: 402L);
        await session.WaitForIdleAsync();
        var afterBend = CaptureDocument(session);
        Assert.Equal(committedPlacement,
            ConnectorLabelPlacement.Resolve(afterBend.VisualModel.VisualStates.Single(
                visual => visual.Id == BetaGammaConnectorId).Properties));
        Assert.Equal(semanticBefore, Relationship(afterBend));
        var afterBendScene = CurrentScene(session);
        AssertEndpointsMatchPath(
            afterBendScene,
            BetaGammaConnectorId,
            DocumentPath(Connector(afterBendScene, BetaGammaConnectorId)));
        Assert.Single(RouteBendHandles(afterBendScene, BetaGammaConnectorId));
    }

    [Fact]
    public async Task ConnectorRoutePointContextActionsAreRoleSpecificAndZoomDprInvariant()
    {
        await using var harness = await NativeFixture.CreateAsync(devicePixelRatio: 2d);
        var session = harness.Session;
        var initialDocument = CaptureDocument(session);
        var initialState = session.CaptureState();
        var initialHistory = initialState.HistoryStatus;
        var initialEvents = harness.Events.Events.Count;
        var straightVisual = initialDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId);
        Assert.Empty(straightVisual.Route);

        PointD? invariantRoutePoint = null;
        foreach (var zoom in new[] { 0.75d, 1d, 1.5d })
        {
            var viewport = session.CaptureState().EditorState.Viewport;
            Assert.True((await session.UpdateViewportAsync(new ViewportSnapshot(
                zoom,
                viewport.Pan,
                viewport.VisibleDocumentRegion))).Succeeded);
            var scene = CurrentScene(session);
            var path = DocumentPath(Connector(scene, AlphaBetaConnectorId));
            var direction = path[1] - path[0];
            var length = Math.Sqrt((direction.X * direction.X) +
                (direction.Y * direction.Y));
            var click = new PointD(
                path[0].X + (direction.X * 0.4d) - ((direction.Y / length) * 3d),
                path[0].Y + (direction.Y * 0.4d) + ((direction.X / length) * 3d));
            var projected = Canvas2DConnectorPathGeometry.FindNearest(path, click);

            await harness.ContextMenuDocumentPointAsync(scene, click);

            var menu = Assert.IsType<Canvas2DInteractionResult>(
                harness.Context);
            var action = Assert.IsType<Canvas2DConnectorRouteContextAction>(
                menu.ConnectorRouteContextAction);
            Assert.Equal(AlphaBetaConnectorId, menu.TargetOrigin?.VisualStateId);
            Assert.Equal(Canvas2DConnectorRouteContextActionKind.AddPoint, action.Kind);
            Assert.Equal(0, action.RouteIndex);
            Assert.Equal(click, action.DocumentPoint);
            Assert.Equal(projected.RoutePoint, action.RoutePoint);
            Assert.Equal(invariantRoutePoint ?? action.RoutePoint, action.RoutePoint);
            invariantRoutePoint = action.RoutePoint;
        }

        await harness.ResizeAsync(new Canvas2DSurfaceSize(960d, 540d, 1.25d));
        var dprScene = CurrentScene(session);
        var dprPath = DocumentPath(Connector(dprScene, AlphaBetaConnectorId));
        var dprDirection = dprPath[1] - dprPath[0];
        var dprLength = Math.Sqrt((dprDirection.X * dprDirection.X) +
            (dprDirection.Y * dprDirection.Y));
        var dprClick = new PointD(
            dprPath[0].X + (dprDirection.X * 0.4d) - ((dprDirection.Y / dprLength) * 3d),
            dprPath[0].Y + (dprDirection.Y * 0.4d) + ((dprDirection.X / dprLength) * 3d));
        await harness.ContextMenuDocumentPointAsync(dprScene, dprClick);
        var dprAction = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.Equal(invariantRoutePoint, dprAction.RoutePoint);

        await SetSelectionAsync(session, GammaId);
        var nearEndpointScene = CurrentScene(session);
        var nearEndpointPath = DocumentPath(Connector(
            nearEndpointScene,
            AlphaBetaConnectorId));
        var nearDirection = nearEndpointPath[1] - nearEndpointPath[0];
        var nearLength = Math.Sqrt((nearDirection.X * nearDirection.X) +
            (nearDirection.Y * nearDirection.Y));
        var nearEndpoint = nearEndpointPath[0] +
            new VectorD(nearDirection.X / nearLength, nearDirection.Y / nearLength) * 4.9d;
        await harness.ContextMenuDocumentPointAsync(nearEndpointScene, nearEndpoint);
        Assert.Equal(AlphaBetaConnectorId,
            harness.Context?.TargetOrigin?.VisualStateId);
        Assert.Null(harness.Context?.ConnectorRouteContextAction);

        var selectedStraightScene = CurrentScene(session);
        foreach (var endpoint in ConnectorEndpoints(selectedStraightScene, AlphaBetaConnectorId))
        {
            await harness.ContextMenuDocumentPointAsync(
                CurrentScene(session),
                Center(endpoint.Bounds));
            Assert.Equal(AlphaBetaConnectorId,
                harness.Context?.TargetOrigin?.VisualStateId);
            Assert.Null(harness.Context?.ConnectorRouteContextAction);
        }

        await SetSelectionAsync(session, BetaGammaConnectorId);
        var bentScene = CurrentScene(session);
        var bentPath = DocumentPath(Connector(bentScene, BetaGammaConnectorId));
        var firstSegmentPoint = new PointD(
            (bentPath[0].X + bentPath[1].X) / 2d,
            (bentPath[0].Y + bentPath[1].Y) / 2d);
        await harness.ContextMenuDocumentPointAsync(bentScene, firstSegmentPoint);
        var pathAction = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.Equal(Canvas2DConnectorRouteContextActionKind.AddPoint, pathAction.Kind);

        bentScene = CurrentScene(session);
        var bend = Assert.Single(RouteBendHandles(bentScene, BetaGammaConnectorId));
        await harness.ContextMenuDocumentPointAsync(bentScene, Center(bend.Bounds));
        var deleteAction = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.Equal(Canvas2DConnectorRouteContextActionKind.DeletePoint, deleteAction.Kind);
        Assert.Equal(1, deleteAction.RouteIndex);

        await harness.SetNameAsync(BetaGammaConnectorId, "Approved");

        await SetSelectionAsync(session, AlphaId);
        var labelScene = CurrentScene(session);
        var label = Assert.Single(LabelLines(labelScene, BetaGammaConnectorId));
        await harness.ContextMenuDocumentPointAsync(
            labelScene,
            DocumentTextAnchor(label));
        Assert.Equal(BetaGammaConnectorId,
            harness.Context?.TargetOrigin?.VisualStateId);
        Assert.Null(harness.Context?.ConnectorRouteContextAction);

        await SetSelectionAsync(session, BetaId);
        var nodeScene = CurrentScene(session);
        await harness.ContextMenuDocumentPointAsync(
            nodeScene,
            Center(MovableContent(nodeScene, BetaId).Bounds));
        Assert.Equal(BetaId, harness.Context?.TargetOrigin?.VisualStateId);
        Assert.Null(harness.Context?.ConnectorRouteContextAction);

        Assert.Equal(initialHistory.EntryCount + 1,
            session.CaptureState().HistoryStatus.EntryCount);
        Assert.Equal(initialEvents + 1, harness.Events.Events.Count);
        Assert.Equal(initialDocument.VisualModel.VisualStates.AsEnumerable(),
            CaptureDocument(session).VisualModel.VisualStates.AsEnumerable());
    }

    [Fact]
    public async Task StraightConnectorAddMoveDeleteHasAtomicMixedHistoryAndLabelInvariants()
    {
        await using var harness = await NativeFixture.CreateAsync();
        var session = harness.Session;
        await SetSelectionAsync(session, AlphaBetaConnectorId);
        await harness.SetNameAsync(AlphaBetaConnectorId, "Approved");

        var baselineDocument = CaptureDocument(session);
        var baselineState = session.CaptureState();
        var baselineSemantic = Relationship(
            baselineDocument,
            new SemanticElementId("demo:alpha-beta"));
        var baselineVisual = baselineDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId);
        var baselinePlacement = ConnectorLabelPlacement.Resolve(baselineVisual.Properties);
        Assert.Empty(baselineVisual.Route);
        Assert.Equal("Approved", Assert.Single(
            LabelLines(CurrentScene(session), AlphaBetaConnectorId)).Geometry.Content);

        var addScene = CurrentScene(session);
        var displayedStraightRoute = DocumentPath(Connector(
            addScene,
            AlphaBetaConnectorId));
        var addPoint = new PointD(
            (displayedStraightRoute[0].X + displayedStraightRoute[1].X) / 2d,
            (displayedStraightRoute[0].Y + displayedStraightRoute[1].Y) / 2d);
        await harness.ContextMenuDocumentPointAsync(addScene, addPoint);
        var addAction = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.True(addAction.TryResolveTargetRoute(
            CurrentScene(session),
            baselineVisual.Route,
            out var insertedRoute));
        var beforeAddCounters = harness.CaptureCounters();
        var beforeAddEvents = harness.Events.Events.Count;
        var add = await harness.ExecuteRouteAsync();
        await harness.WaitForEventCountAsync(beforeAddEvents + 1);

        Assert.True(Assert.IsType<HistoryOperationResult>(add).IsCommitted);
        Assert.Equal(UpdateConnectionRouteCommand.KnownTypeId,
            harness.Events.Events.Last().CommandTypeId);
        AssertOnePipelineWithoutLayout(beforeAddCounters, harness.CaptureCounters());
        var insertedDocument = CaptureDocument(session);
        Assert.Equal(insertedRoute.AsEnumerable(), insertedDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId).Route.AsEnumerable());
        Assert.Single(RouteBendHandles(CurrentScene(session), AlphaBetaConnectorId));
        AssertEndpointsMatchPath(
            CurrentScene(session),
            AlphaBetaConnectorId,
            DocumentPath(Connector(CurrentScene(session), AlphaBetaConnectorId)));
        Assert.Equal(baselineSemantic, Relationship(
            insertedDocument,
            baselineSemantic.Id));
        Assert.Equal(baselinePlacement, ConnectorLabelPlacement.Resolve(
            insertedDocument.VisualModel.VisualStates.Single(
                visual => visual.Id == AlphaBetaConnectorId).Properties));

        var moveScene = CurrentScene(session);
        var insertedHandle = Assert.Single(RouteBendHandles(
            moveScene,
            AlphaBetaConnectorId));
        var insertedPoint = Center(insertedHandle.Bounds);
        var movedPoint = insertedPoint + new VectorD(28d, -22d);
        await harness.DownDocumentPointAsync(
            moveScene,
            insertedPoint,
            pointerId: 701L);
        await harness.MoveDocumentPointAsync(
            CurrentScene(session),
            movedPoint,
            pointerId: 701L,
            buttons: 1);
        var beforeMoveReleaseCounters = harness.CaptureCounters();
        var beforeMoveEvents = harness.Events.Events.Count;
        await harness.UpDocumentPointAsync(
            CurrentScene(session),
            movedPoint,
            pointerId: 701L);
        await harness.WaitForEventCountAsync(beforeMoveEvents + 1);
        await session.WaitForIdleAsync();
        AssertOnePipelineWithoutLayout(
            beforeMoveReleaseCounters,
            harness.CaptureCounters());
        var movedRoute = CaptureDocument(session).VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId).Route;
        Assert.Equal(movedPoint, movedRoute[1]);

        var deleteScene = CurrentScene(session);
        var movedHandle = Assert.Single(RouteBendHandles(
            deleteScene,
            AlphaBetaConnectorId));
        await harness.ContextMenuDocumentPointAsync(
            deleteScene,
            Center(movedHandle.Bounds));
        var deleteAction = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.Equal(Canvas2DConnectorRouteContextActionKind.DeletePoint, deleteAction.Kind);
        var beforeDeleteCounters = harness.CaptureCounters();
        var beforeDeleteEvents = harness.Events.Events.Count;
        var delete = await harness.ExecuteRouteAsync();
        await harness.WaitForEventCountAsync(beforeDeleteEvents + 1);

        Assert.True(Assert.IsType<HistoryOperationResult>(delete).IsCommitted);
        AssertOnePipelineWithoutLayout(beforeDeleteCounters, harness.CaptureCounters());
        var deletedDocument = CaptureDocument(session);
        var deletedVisual = deletedDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId);
        Assert.Empty(deletedVisual.Route);
        Assert.Empty(RouteBendHandles(CurrentScene(session), AlphaBetaConnectorId));
        Assert.Equal(baselineSemantic, Relationship(deletedDocument, baselineSemantic.Id));
        Assert.Equal(baselineVisual.Properties, deletedVisual.Properties);
        Assert.Equal(baselinePlacement, ConnectorLabelPlacement.Resolve(deletedVisual.Properties));
        Assert.Equal("Approved", Assert.Single(
            LabelLines(CurrentScene(session), AlphaBetaConnectorId)).Geometry.Content);
        Assert.Equal(baselineState.HistoryStatus.EntryCount + 3,
            session.CaptureState().HistoryStatus.EntryCount);
        AssertSelection(session, AlphaBetaConnectorId);

        Assert.True((await session.UndoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(movedRoute.AsEnumerable(), CaptureDocument(session).VisualModel.VisualStates
            .Single(visual => visual.Id == AlphaBetaConnectorId).Route.AsEnumerable());
        Assert.True((await session.UndoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(insertedRoute.AsEnumerable(), CaptureDocument(session).VisualModel.VisualStates
            .Single(visual => visual.Id == AlphaBetaConnectorId).Route.AsEnumerable());
        Assert.True((await session.UndoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Empty(CaptureDocument(session).VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId).Route);

        Assert.True((await session.RedoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(insertedRoute.AsEnumerable(), CaptureDocument(session).VisualModel.VisualStates
            .Single(visual => visual.Id == AlphaBetaConnectorId).Route.AsEnumerable());
        Assert.True((await session.RedoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(movedRoute.AsEnumerable(), CaptureDocument(session).VisualModel.VisualStates
            .Single(visual => visual.Id == AlphaBetaConnectorId).Route.AsEnumerable());
        Assert.True((await session.RedoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(deletedVisual.Route.AsEnumerable(), CaptureDocument(session).VisualModel
            .VisualStates.Single(visual => visual.Id == AlphaBetaConnectorId).Route.AsEnumerable());

        var redoneDocument = CaptureDocument(session);
        Assert.Equal(baselineSemantic, Relationship(redoneDocument, baselineSemantic.Id));
        Assert.Equal(baselineVisual.Properties, redoneDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaBetaConnectorId).Properties);
        Assert.Equal("Approved", Assert.Single(
            LabelLines(CurrentScene(session), AlphaBetaConnectorId)).Geometry.Content);
        AssertSelection(session, AlphaBetaConnectorId);
    }

    [Fact]
    public async Task BentConnectorInsertionUsesHitSegmentOrderingAndDeletionRejoinsAdjacentSegments()
    {
        await using var harness = await NativeFixture.CreateAsync();
        var session = harness.Session;
        await SetSelectionAsync(session, BetaGammaConnectorId);
        var beforeDocument = CaptureDocument(session);
        var beforeSemantic = Relationship(beforeDocument);
        var beforeVisual = beforeDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == BetaGammaConnectorId);
        var beforePlacement = ConnectorLabelPlacement.Resolve(beforeVisual.Properties);
        var beforeRoute = beforeVisual.Route;
        Assert.Equal(3, beforeRoute.Length);

        var scene = CurrentScene(session);
        var path = DocumentPath(Connector(scene, BetaGammaConnectorId));
        var click = new PointD(
            path[1].X + ((path[2].X - path[1].X) * 0.35d) + 2d,
            path[1].Y + ((path[2].Y - path[1].Y) * 0.35d));
        var expectedProjection = Canvas2DConnectorPathGeometry.FindNearest(path, click);
        Assert.Equal(1, expectedProjection.SegmentIndex);
        await harness.ContextMenuDocumentPointAsync(scene, click);
        var action = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.Equal(Canvas2DConnectorRouteContextActionKind.AddPoint, action.Kind);
        Assert.Equal(1, action.RouteIndex);
        AssertPointApproximately(expectedProjection.RoutePoint, action.RoutePoint);
        var events = harness.Events.Events.Count;
        Assert.True(Assert.IsType<HistoryOperationResult>(
            await harness.ExecuteRouteAsync()).IsCommitted);
        await harness.WaitForEventCountAsync(events + 1);

        var insertedDocument = CaptureDocument(session);
        var insertedVisual = insertedDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == BetaGammaConnectorId);
        Assert.Equal(4, insertedVisual.Route.Length);
        Assert.Equal(beforeRoute[0], insertedVisual.Route[0]);
        Assert.Equal(beforeRoute[1], insertedVisual.Route[1]);
        AssertPointApproximately(expectedProjection.RoutePoint, insertedVisual.Route[2]);
        Assert.Equal(beforeRoute[2], insertedVisual.Route[3]);
        Assert.Equal(beforeSemantic, Relationship(insertedDocument));
        Assert.Equal(beforeVisual.Properties, insertedVisual.Properties);
        Assert.Equal(beforePlacement, ConnectorLabelPlacement.Resolve(insertedVisual.Properties));
        Assert.Equal(2, RouteBendHandles(CurrentScene(session), BetaGammaConnectorId).Length);

        var insertedHandle = RouteBendHandles(CurrentScene(session), BetaGammaConnectorId)
            .OrderBy(handle => DistanceSquared(
                Center(handle.Bounds),
                insertedVisual.Route[2]))
            .First();
        AssertPointApproximately(insertedVisual.Route[2], Center(insertedHandle.Bounds));
        await harness.ContextMenuDocumentPointAsync(
            CurrentScene(session),
            Center(insertedHandle.Bounds));
        var delete = Assert.IsType<Canvas2DConnectorRouteContextAction>(
            harness.Context?.ConnectorRouteContextAction);
        Assert.Equal(Canvas2DConnectorRouteContextActionKind.DeletePoint, delete.Kind);
        Assert.Equal(2, delete.RouteIndex);
        events = harness.Events.Events.Count;
        Assert.True(Assert.IsType<HistoryOperationResult>(
            await harness.ExecuteRouteAsync()).IsCommitted);
        await harness.WaitForEventCountAsync(events + 1);

        var deletedDocument = CaptureDocument(session);
        var deletedVisual = deletedDocument.VisualModel.VisualStates.Single(
            visual => visual.Id == BetaGammaConnectorId);
        Assert.Equal(beforeRoute.AsEnumerable(), deletedVisual.Route.AsEnumerable());
        Assert.Equal(beforeSemantic, Relationship(deletedDocument));
        Assert.Equal(beforeVisual.Properties, deletedVisual.Properties);
        Assert.Single(RouteBendHandles(CurrentScene(session), BetaGammaConnectorId));

        Assert.True((await session.UndoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(insertedVisual.Route.AsEnumerable(), CaptureDocument(session).VisualModel
            .VisualStates.Single(visual => visual.Id == BetaGammaConnectorId).Route.AsEnumerable());
        Assert.True((await session.UndoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(beforeRoute.AsEnumerable(), CaptureDocument(session).VisualModel.VisualStates
            .Single(visual => visual.Id == BetaGammaConnectorId).Route.AsEnumerable());
        Assert.True((await session.RedoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(insertedVisual.Route.AsEnumerable(), CaptureDocument(session).VisualModel
            .VisualStates.Single(visual => visual.Id == BetaGammaConnectorId).Route.AsEnumerable());
        Assert.True((await session.RedoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(beforeRoute.AsEnumerable(), CaptureDocument(session).VisualModel.VisualStates
            .Single(visual => visual.Id == BetaGammaConnectorId).Route.AsEnumerable());
    }

    [Fact]
    public async Task ActivityAnchorEdgeActionsRedistributeMixedRolesAndDeleteWithAtomicHistory()
    {
        await using var harness = await NativeFixture.CreateAsync();
        var session = harness.Session;
        await SetSelectionAsync(session, AlphaId);
        var baseline = CaptureDocument(session);
        var baselineRelationship = Relationship(
            baseline,
            new SemanticElementId("demo:alpha-beta"));
        Assert.Empty(baseline.VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaId).ConnectorAnchors);

        (double Parameter, ConnectorAnchorRole Role, int InsertionIndex)[] additions =
        [
            (0.50d, ConnectorAnchorRole.Source, 0),
            (0.10d, ConnectorAnchorRole.Source, 0),
            (0.50d, ConnectorAnchorRole.Source, 1),
            (0.38d, ConnectorAnchorRole.Target, 1),
        ];
        ConnectorAnchorId[] priorIds = [];
        foreach (var addition in additions)
        {
            var scene = CurrentScene(session);
            var alpha = MovableContent(scene, AlphaId);
            var contextPoint = new PointD(
                alpha.Bounds.Right,
                alpha.Bounds.Top + (alpha.Bounds.Height * addition.Parameter));
            await harness.ContextMenuDocumentPointAsync(scene, contextPoint);

            var menu = Assert.IsType<Canvas2DInteractionResult>(
                harness.Context);
            var action = Assert.IsType<Canvas2DConnectorAnchorContextAction>(
                menu.ConnectorAnchorContextAction);
            Assert.Equal(Canvas2DConnectorAnchorContextActionKind.AddAnchor, action.Kind);
            Assert.Equal(AlphaId, action.TargetVisualStateId);
            Assert.Equal(ConnectorAnchorSide.Right, action.Side);
            Assert.Equal(addition.InsertionIndex, action.InsertionIndex);

            var beforeState = session.CaptureState();
            var beforeCounters = harness.CaptureCounters();
            var beforeEvents = harness.Events.Events.Count;
            var result = Assert.IsType<HistoryOperationResult>(
                await harness.ExecuteAnchorAsync(addition.Role));
            Assert.True(result.IsCommitted);
            Assert.Equal(AddConnectorAnchorCommand.KnownTypeId, result.CommandTypeId);
            await harness.WaitForEventCountAsync(beforeEvents + 1);

            var afterState = session.CaptureState();
            Assert.Equal(beforeState.DocumentRevision.Increment(), afterState.DocumentRevision);
            Assert.Equal(beforeState.HistoryStatus.EntryCount + 1,
                afterState.HistoryStatus.EntryCount);
            AssertOnePipelineWithoutLayout(beforeCounters, harness.CaptureCounters());
            AssertSelection(session, AlphaId);

            var document = CaptureDocument(session);
            Assert.Equal(baselineRelationship, Relationship(
                document,
                baselineRelationship.Id));
            var anchors = document.VisualModel.VisualStates.Single(
                visual => visual.Id == AlphaId).ConnectorAnchors;
            Assert.Equal(priorIds.Length + 1, anchors.Length);
            Assert.All(priorIds, id => Assert.Contains(anchors, anchor => anchor.Id == id));
            priorIds = anchors.Select(static anchor => anchor.Id).ToArray();
        }

        var addedVisual = CaptureDocument(session).VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaId);
        Assert.Equal(
            [
                ConnectorAnchorRole.Source,
                ConnectorAnchorRole.Target,
                ConnectorAnchorRole.Source,
                ConnectorAnchorRole.Source,
            ],
            addedVisual.ConnectorAnchors.Select(static anchor => anchor.Role));
        Assert.Equal(
            [0, 1, 2, 3],
            addedVisual.ConnectorAnchors.Select(static anchor => anchor.Order));

        var anchorScene = CurrentScene(session);
        var alphaBounds = MovableContent(anchorScene, AlphaId).Bounds;
        var handles = ConnectorAnchorHandles(anchorScene, AlphaId);
        Assert.Equal(4, handles.Length);
        for (var index = 0; index < handles.Length; index++)
        {
            var anchor = addedVisual.ConnectorAnchors[index];
            var handle = Assert.Single(handles, item => AnchorId(item) == anchor.Id);
            AssertPointApproximately(
                ConnectorAnchorGeometryResolver.ResolvePoint(
                    alphaBounds,
                    ConnectorAnchorSide.Right,
                    index,
                    4),
                Center(handle.Bounds));
        }

        var removedAnchor = addedVisual.ConnectorAnchors[1];
        var removedHandle = Assert.Single(handles, item => AnchorId(item) == removedAnchor.Id);
        await harness.ContextMenuDocumentPointAsync(
            anchorScene,
            Center(removedHandle.Bounds));
        var deleteMenu = Assert.IsType<Canvas2DInteractionResult>(
            harness.Context);
        var deleteAction = Assert.IsType<Canvas2DConnectorAnchorContextAction>(
            deleteMenu.ConnectorAnchorContextAction);
        Assert.Equal(Canvas2DConnectorAnchorContextActionKind.DeleteAnchor, deleteAction.Kind);
        Assert.True(deleteAction.CanDelete);
        Assert.Equal(removedAnchor.Id, deleteAction.AnchorId);

        var beforeDeleteState = session.CaptureState();
        var beforeDeleteCounters = harness.CaptureCounters();
        var beforeDeleteEvents = harness.Events.Events.Count;
        var deleteResult = Assert.IsType<HistoryOperationResult>(
            await harness.ExecuteAnchorAsync());
        Assert.True(deleteResult.IsCommitted);
        Assert.Equal(RemoveConnectorAnchorCommand.KnownTypeId, deleteResult.CommandTypeId);
        await harness.WaitForEventCountAsync(beforeDeleteEvents + 1);
        Assert.Equal(beforeDeleteState.DocumentRevision.Increment(),
            session.CaptureState().DocumentRevision);
        Assert.Equal(beforeDeleteState.HistoryStatus.EntryCount + 1,
            session.CaptureState().HistoryStatus.EntryCount);
        AssertOnePipelineWithoutLayout(beforeDeleteCounters, harness.CaptureCounters());

        var remaining = CaptureDocument(session).VisualModel.VisualStates.Single(
            visual => visual.Id == AlphaId).ConnectorAnchors;
        Assert.Equal(
            addedVisual.ConnectorAnchors
                .Where(anchor => anchor.Id != removedAnchor.Id)
                .Select(static anchor => anchor.Id),
            remaining.Select(static anchor => anchor.Id));
        Assert.Equal([0, 1, 2], remaining.Select(static anchor => anchor.Order));
        Assert.Equal(baselineRelationship, Relationship(
            CaptureDocument(session),
            baselineRelationship.Id));

        Assert.True((await session.UndoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(
            addedVisual.ConnectorAnchors.AsEnumerable(),
            CaptureDocument(session).VisualModel.VisualStates.Single(
                visual => visual.Id == AlphaId).ConnectorAnchors.AsEnumerable());
        Assert.True((await session.RedoAsync()).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.Equal(
            remaining.AsEnumerable(),
            CaptureDocument(session).VisualModel.VisualStates.Single(
                visual => visual.Id == AlphaId).ConnectorAnchors.AsEnumerable());
    }

    [Theory]
    [InlineData("demo:visual:alpha-beta")]
    [InlineData("demo:visual:beta-gamma")]
    public async Task DirectedConnectorArrowUsesActualTargetAndNormalizesToConnector(
        string connectorVisualStateId)
    {
        await using var harness = await NativeFixture.CreateAsync();
        var connectorId = new VisualStateId(connectorVisualStateId);
        var session = harness.Session;
        var scene = CurrentScene(session);
        var connector = Connector(scene, connectorId);
        var arrow = ConnectorTargetArrow(scene, connectorId);
        var path = DocumentPath(connector);

        Assert.Equal(connector.Origin.VisualStateId, arrow.Origin.VisualStateId);
        Assert.Equal(connector.Origin.ProjectedObjectId, arrow.Origin.ProjectedObjectId);
        Assert.True(arrow.Geometry.IsClosed);
        Assert.Equal(3, arrow.Geometry.Points.Length);
        AssertPointApproximately(path[^1],
            arrow.Transform.TransformPoint(arrow.Geometry.Points[0]));

        var arrowHitPoint = new PointD(
            arrow.Geometry.Points.Average(static point => point.X),
            arrow.Geometry.Points.Average(static point => point.Y));
        arrowHitPoint = arrow.Transform.TransformPoint(arrowHitPoint);
        await harness.ContextMenuDocumentPointAsync(scene, arrowHitPoint);
        var menu = Assert.IsType<Canvas2DInteractionResult>(
            harness.Context);
        Assert.Equal(connectorId, menu.TargetOrigin?.VisualStateId);
        Assert.Null(menu.ConnectorRouteContextAction);
        Assert.Null(menu.ConnectorAnchorContextAction);

        var before = arrow.Geometry.Points.ToArray();
        await SetZoomAsync(session, 0.75d);
        Assert.Equal(before, ConnectorTargetArrow(CurrentScene(session), connectorId)
            .Geometry.Points.AsEnumerable());
        await SetZoomAsync(session, 1.5d);
        Assert.Equal(before, ConnectorTargetArrow(CurrentScene(session), connectorId)
            .Geometry.Points.AsEnumerable());
    }

    private static async ValueTask SetZoomAsync(EditingSession session, double zoom)
    {
        var source = session.CaptureState().EditorState;
        var updated = new EditorStateSnapshot(
            source.Selection,
            source.HoveredObjectId,
            source.ActiveToolId,
            source.FocusTargetId,
            new ViewportSnapshot(zoom, source.Viewport.Pan),
            source.ActiveGesture,
            source.TemporaryFeedback,
            source.ToolState);
        Assert.True((await session.UpdateEditorStateAsync(updated)).Succeeded);
    }

    private static async ValueTask SetSelectionAsync(
        EditingSession session,
        params VisualStateId[] selection)
    {
        var source = session.CaptureState().EditorState;
        var updated = new EditorStateSnapshot(
            selection,
            source.HoveredObjectId,
            source.ActiveToolId,
            source.FocusTargetId,
            source.Viewport,
            source.ActiveGesture,
            source.TemporaryFeedback,
            source.ToolState);
        var result = await session.UpdateEditorStateAsync(updated);
        Assert.True(result.Succeeded);
    }

    private static DocumentSnapshot CaptureDocument(EditingSession session)
    {
        Assert.True(session.TryCaptureDocumentSnapshot(out var snapshot));
        return Assert.IsType<DocumentSnapshot>(snapshot);
    }

    private static global::Inceptus.DiagramEngine.Contracts.Semantics.SemanticRelationshipSnapshot
        Relationship(DocumentSnapshot document) => Relationship(
            document,
            new SemanticElementId("demo:beta-gamma"));

    private static global::Inceptus.DiagramEngine.Contracts.Semantics.SemanticRelationshipSnapshot
        Relationship(DocumentSnapshot document, SemanticElementId semanticRelationshipId)
    {
        Assert.True(document.SemanticModel.TryGetRelationship(
            semanticRelationshipId,
            out var relationship));
        return Assert.IsType<
            global::Inceptus.DiagramEngine.Contracts.Semantics.SemanticRelationshipSnapshot>(
                relationship);
    }

    private static Canvas2DScene CurrentScene(EditingSession session) =>
        Assert.IsType<Canvas2DScene>(session.CaptureState().CurrentScene);

    private static Canvas2DSceneItem MovableContent(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items.Last(item =>
            item.Layer == Canvas2DSceneLayer.Content &&
            item.Origin.VisualStateId == visualStateId &&
            item.HitTestPolicy.Mode != Canvas2DHitTestMode.None);

    private static Canvas2DSceneItem Label(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items.Last(item =>
            item.Layer == Canvas2DSceneLayer.Label &&
            item.Origin.VisualStateId == visualStateId &&
            item.HitTestPolicy.Mode != Canvas2DHitTestMode.None);

    private static Canvas2DSceneItem Connector(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items.Single(item =>
            item.Layer == Canvas2DSceneLayer.Connector &&
            item.Origin.VisualStateId == visualStateId &&
            item.Geometry.Kind == Canvas2DSceneGeometryKind.Path &&
            !item.Metadata.ContainsKey(Canvas2DConnectorArrowMetadata.TargetArrow));

    private static Canvas2DSceneItem[] ConnectorEndpoints(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items
            .Where(item =>
                item.Layer == Canvas2DSceneLayer.Overlay &&
                item.Origin.VisualStateId == visualStateId &&
                item.Metadata.TryGetValue(
                    Canvas2DConnectorEndpointMetadata.HandleRole,
                    out var role) &&
                role.Kind == PropertyValueKind.Text)
            .OrderBy(static item => item.Id.Value, StringComparer.Ordinal)
            .ToArray();

    private static Canvas2DSceneItem[] ConnectorAnchorHandles(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items
            .Where(item =>
                item.Layer == Canvas2DSceneLayer.Overlay &&
                item.Origin.VisualStateId == visualStateId &&
                item.Metadata.TryGetValue(
                    Canvas2DConnectorAnchorMetadata.AnchorId,
                    out var anchorId) &&
                anchorId.Kind == PropertyValueKind.Text)
            .OrderBy(static item => item.Id.Value, StringComparer.Ordinal)
            .ToArray();

    private static ConnectorAnchorId AnchorId(Canvas2DSceneItem item) =>
        new(item.Metadata[Canvas2DConnectorAnchorMetadata.AnchorId].TextValue);

    private static Canvas2DSceneItem ConnectorTargetArrow(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items.Single(item =>
            item.Layer == Canvas2DSceneLayer.Connector &&
            item.Origin.VisualStateId == visualStateId &&
            item.Metadata.TryGetValue(
                Canvas2DConnectorArrowMetadata.TargetArrow,
                out var targetArrow) &&
            targetArrow.Kind == PropertyValueKind.Boolean &&
            targetArrow.BooleanValue);

    private static string EndpointRole(Canvas2DSceneItem item) =>
        item.Metadata[Canvas2DConnectorEndpointMetadata.HandleRole].TextValue;

    private static Canvas2DSceneItem[] RouteBendHandles(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items
            .Where(item =>
                item.Layer == Canvas2DSceneLayer.Overlay &&
                item.Origin.VisualStateId == visualStateId &&
                item.Metadata.TryGetValue(
                    Canvas2DRouteGestureMetadata.HandleRole,
                    out var role) &&
                role.Kind == PropertyValueKind.Text &&
                StringComparer.Ordinal.Equals(
                    role.TextValue,
                    Canvas2DRouteGestureMetadata.BendRole))
            .OrderBy(static item => item.Id.Value, StringComparer.Ordinal)
            .ToArray();

    private static void AssertEndpointsMatchPath(
        Canvas2DScene scene,
        VisualStateId visualStateId,
        PointD[] path)
    {
        Assert.True(path.Length >= 2);
        var endpoints = ConnectorEndpoints(scene, visualStateId);
        var start = Assert.Single(endpoints, item => EndpointRole(item) ==
            Canvas2DConnectorEndpointMetadata.StartEndpointRole);
        var end = Assert.Single(endpoints, item => EndpointRole(item) ==
            Canvas2DConnectorEndpointMetadata.EndEndpointRole);
        Assert.Equal(path[0], Center(start.Bounds));
        Assert.Equal(path[^1], Center(end.Bounds));
    }

    private static PointD[] DocumentPath(Canvas2DSceneItem connector) =>
        connector.Geometry.Points
            .Select(connector.Transform.TransformPoint)
            .ToArray();

    private static Canvas2DSceneItem[] LabelLines(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items
            .Where(item =>
                item.Layer == Canvas2DSceneLayer.Label &&
                item.Geometry.Kind == Canvas2DSceneGeometryKind.Text &&
                item.Origin.VisualStateId == visualStateId &&
                item.HitTestPolicy.Mode != Canvas2DHitTestMode.None)
            .OrderBy(DocumentTextAnchor, PointByYComparer.Instance)
            .ToArray();

    private static Canvas2DSceneItem ResizePreviewNode(
        Canvas2DScene scene,
        VisualStateId visualStateId,
        SceneObjectId sourceNodeId) =>
        scene.Items.Single(item =>
            item.Layer == Canvas2DSceneLayer.Overlay &&
            item.Geometry.Kind == Canvas2DSceneGeometryKind.Rectangle &&
            item.Origin.VisualStateId == visualStateId &&
            item.Origin.StableSourceKey?.StartsWith(
                "resize-preview:",
                StringComparison.Ordinal) == true &&
            item.Origin.RelatedSceneObjectIds.Contains(sourceNodeId));

    private static Canvas2DSceneItem[] ResizePreviewLabelLines(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        scene.Items
            .Where(item =>
                item.Layer == Canvas2DSceneLayer.Overlay &&
                item.Geometry.Kind == Canvas2DSceneGeometryKind.Text &&
                item.Origin.VisualStateId == visualStateId &&
                item.Origin.StableSourceKey?.StartsWith(
                    "resize-preview:",
                    StringComparison.Ordinal) == true)
            .OrderBy(DocumentTextAnchor, PointByYComparer.Instance)
            .ToArray();

    private static Canvas2DSceneItem ResizeInteraction(
        Canvas2DScene scene,
        VisualStateId visualStateId,
        string role) =>
        scene.Items.Single(item =>
            item.Origin.VisualStateId == visualStateId &&
            item.Origin.StableSourceKey?.StartsWith(
                role is "north" or "east" or "south" or "west"
                    ? $"resize-edge-zone:{role}:"
                    : $"resize-handle:{role}:",
                StringComparison.Ordinal) == true);

    private static PointD Center(RectD bounds) =>
        new(bounds.X + (bounds.Width / 2d), bounds.Y + (bounds.Height / 2d));

    private static double DistanceSquared(PointD left, PointD right)
    {
        var delta = left - right;
        return (delta.X * delta.X) + (delta.Y * delta.Y);
    }

    private static void AssertPointApproximately(PointD expected, PointD actual)
    {
        Assert.Equal(expected.X, actual.X, precision: 10);
        Assert.Equal(expected.Y, actual.Y, precision: 10);
    }

    private static PointD DocumentTextAnchor(Canvas2DSceneItem line) =>
        line.Transform.TransformPoint(line.Geometry.TextAnchor);

    private static void AssertWrappedText(
        string expected,
        IReadOnlyCollection<Canvas2DSceneItem> lines)
    {
        Assert.NotEmpty(lines);
        Assert.Equal(
            WithoutWhitespace(expected),
            WithoutWhitespace(string.Concat(lines.Select(static line =>
                line.Geometry.Content))));
        Assert.All(lines, static line => Assert.False(string.IsNullOrEmpty(line.Geometry.Content)));
    }

    private static string WithoutWhitespace(string value) =>
        new(value.Where(static character => !char.IsWhiteSpace(character)).ToArray());

    private static void AssertCenteredBlock(
        RectD nodeBounds,
        IReadOnlyCollection<Canvas2DSceneItem> lines)
    {
        Assert.NotEmpty(lines);
        var anchors = lines.Select(DocumentTextAnchor)
            .OrderBy(static point => point.Y)
            .ToArray();
        var center = Center(nodeBounds);
        Assert.All(lines, line =>
        {
            Assert.Equal(Canvas2DTextAlignment.Center, line.Geometry.TextAlignment);
            Assert.Equal(Canvas2DTextBaseline.Middle, line.Geometry.TextBaseline);
            Assert.NotNull(line.Clip);
            Assert.Equal(center.X, DocumentTextAnchor(line).X, precision: 10);
        });
        Assert.Equal(center.Y, (anchors[0].Y + anchors[^1].Y) / 2d, precision: 10);
        for (var index = 1; index < anchors.Length; index++)
        {
            Assert.True(anchors[index].Y > anchors[index - 1].Y);
        }
    }

    private static void AssertSelection(
        EditingSession session,
        params VisualStateId[] expected) =>
        Assert.True(expected.AsSpan().SequenceEqual(
            session.CaptureState().EditorState.Selection.AsSpan()));

    private static void AssertOneFullPipeline(CounterSnapshot before, CounterSnapshot after)
    {
        Assert.Equal(before.ProjectionRules + 5, after.ProjectionRules);
        Assert.Equal(before.Layouts + 1, after.Layouts);
        Assert.Equal(before.Routings + 1, after.Routings);
        Assert.Equal(before.SceneContributions + 1, after.SceneContributions);
        Assert.Equal(before.Renders + 1, after.Renders);
    }

    private static void AssertOnePipelineWithoutLayout(
        CounterSnapshot before,
        CounterSnapshot after)
    {
        Assert.Equal(before.ProjectionRules + 5, after.ProjectionRules);
        Assert.Equal(before.Layouts, after.Layouts);
        Assert.Equal(before.Routings + 1, after.Routings);
        Assert.Equal(before.SceneContributions + 1, after.SceneContributions);
        Assert.Equal(before.Renders + 1, after.Renders);
    }

    private static void AssertSceneOnlyChange(CounterSnapshot before, CounterSnapshot after)
    {
        Assert.Equal(before.ProjectionRules, after.ProjectionRules);
        Assert.Equal(before.Layouts, after.Layouts);
        Assert.Equal(before.Routings, after.Routings);
        Assert.Equal(before.SceneContributions + 1, after.SceneContributions);
        Assert.Equal(before.Renders + 1, after.Renders);
    }

    private sealed class PointByYComparer : IComparer<PointD>
    {
        internal static PointByYComparer Instance { get; } = new();

        public int Compare(PointD left, PointD right)
        {
            var byY = left.Y.CompareTo(right.Y);
            return byY != 0 ? byY : left.X.CompareTo(right.X);
        }
    }

    private sealed class RecordingSubscriber : IDocumentChangedSubscriber
    {
        internal ConcurrentQueue<DocumentChangedEvent> Events { get; } = new();

        public ValueTask OnDocumentChangedAsync(DocumentChangedEvent change)
        {
            Events.Enqueue(change);
            return ValueTask.CompletedTask;
        }
    }

    private sealed record CounterSnapshot(
        int ProjectionRules,
        int Layouts,
        int Routings,
        int SceneContributions,
        int Renders);

    private sealed class NativeFixture(NeutralDemoComposition composition, EditingSession session,
        Canvas2DRenderer renderer, RecordingRenderExecution execution, RecordingSubscriber events) : IAsyncDisposable
    {
        internal EditingSession Session => session;
        internal RecordingSubscriber Events => events;
        internal Canvas2DInteractionResult? Context { get; private set; }
        private Canvas2DInteractionController Controller { get; } = new(session);

        internal static async Task<NativeFixture> CreateAsync(double devicePixelRatio = 1.25)
        {
            var composition = NeutralDemoPipeline.CreateComposition();
            var events = new RecordingSubscriber();
            var source = composition.Configuration;
            var configuration = new EditingSessionConfiguration(source.ProjectionEngine, source.LayoutEngine,
                source.LayoutAlgorithmId, source.RoutingEngine, source.RoutingAlgorithmId, source.SceneBuilder,
                source.ProjectionContext, source.LayoutContext, source.RoutingContext, source.InitialEditorState,
                source.CommandHandlers, source.CommandValidators, source.HistoryPolicies,
                [.. source.DocumentChangedSubscribers, events], source.ConnectorAnchorPolicyProvider,
                source.ModelProfileCatalog, source.InitialModelProfileViewState, source.RoutingInputPreparer);
            var execution = new RecordingRenderExecution();
            var renderer = new Canvas2DRenderer(execution, new(fontResources:
                [new("org.dejavu.DejaVuSans", "2.37", "DejaVu Sans", "fonts/DejaVuSans-2.37.ttf")],
                defaultFontFamily: "DejaVu Sans"));
            var size = new Canvas2DSurfaceSize(800, 600, devicePixelRatio);
            Assert.True((await renderer.InitializeAsync("native-context", size)).Succeeded);
            var attached = await EditingSession.AttachAsync(composition.Document, renderer, configuration);
            Assert.Equal(EditingSessionAttachStatus.Ready, attached.Status);
            var session = Assert.IsType<EditingSession>(attached.Session);
            Assert.True((await session.ResizeAsync(size)).Succeeded);
            return new(composition, session, renderer, execution, events);
        }

        internal CounterSnapshot CaptureCounters() => new(composition.Counters.ProjectionRuleInvocationCount,
            composition.Counters.LayoutInvocationCount, composition.Counters.RoutingInvocationCount,
            composition.Counters.SceneContributionInvocationCount, execution.RenderCount);
        internal async Task WaitForEventCountAsync(int expected)
        {
            await CommandProcessor.WaitForEventDispatchIdleAsync(composition.Document).WaitAsync(TimeSpan.FromSeconds(10));
            await session.WaitForIdleAsync();
            Assert.Equal(expected, events.Events.Count);
        }
        internal async Task SetNameAsync(VisualStateId id, string name)
        {
            var document = CaptureDocument(session);
            var visual = document.VisualModel.VisualStates.Single(v => v.Id == id);
            Assert.True((await session.ExecuteAsync(new UpdateSemanticElementPropertyCommand(document.DocumentId,
                document.Revision, visual.SemanticElementId, NeutralDemoPipeline.LabelPropertyKey, PropertyValue.FromText(name)))).IsCommitted);
            await CommandProcessor.WaitForEventDispatchIdleAsync(composition.Document);
            await session.WaitForIdleAsync();
        }
        internal async Task ContextMenuDocumentPointAsync(Canvas2DScene scene, PointD point) =>
            Context = await Controller.PointerContextMenuAsync(scene.ViewportTransform.TransformPoint(point));
        internal async Task DownDocumentPointAsync(Canvas2DScene scene, PointD point, long pointerId) =>
            Assert.True((await Controller.PointerPressedAsync(new Canvas2DPointerInput(pointerId, scene.ViewportTransform.TransformPoint(point), buttons: 1))).Succeeded);
        internal async Task MoveDocumentPointAsync(Canvas2DScene scene, PointD point, long pointerId, int buttons) =>
            Assert.True((await Controller.PointerMovedAsync(new Canvas2DPointerInput(pointerId, scene.ViewportTransform.TransformPoint(point), buttons: buttons))).Succeeded);
        internal async Task UpDocumentPointAsync(Canvas2DScene scene, PointD point, long pointerId) =>
            Assert.True((await Controller.PointerReleasedAsync(new Canvas2DPointerInput(pointerId, scene.ViewportTransform.TransformPoint(point)))).Succeeded);
        internal async Task ClickDocumentPointAsync(Canvas2DScene scene, PointD point, long pointerId)
        {
            await DownDocumentPointAsync(scene, point, pointerId);
            await UpDocumentPointAsync(CurrentScene(session), point, pointerId);
            await session.WaitForIdleAsync();
        }
        internal async Task ResizeAsync(Canvas2DSurfaceSize size) => Assert.True((await session.ResizeAsync(size)).Succeeded);
        internal async Task<HistoryOperationResult> ExecuteRouteAsync()
        {
            var command = Canvas2DContextActionPlanner.Route(CaptureDocument(session), CurrentScene(session),
                Assert.IsType<Canvas2DConnectorRouteContextAction>(Context?.ConnectorRouteContextAction));
            Assert.NotNull(command);
            return await session.ExecuteAsync(command);
        }
        internal async Task<HistoryOperationResult> ExecuteAnchorAsync(ConnectorAnchorRole? role = null)
        {
            var command = Canvas2DContextActionPlanner.Anchor(CaptureDocument(session), CurrentScene(session),
                composition.Configuration.ConnectorAnchorPolicyProvider,
                Assert.IsType<Canvas2DConnectorAnchorContextAction>(Context?.ConnectorAnchorContextAction), role,
                () => new ConnectorAnchorId("test:anchor:" + Guid.NewGuid().ToString("N")));
            Assert.NotNull(command);
            return await session.ExecuteAsync(command);
        }
        public async ValueTask DisposeAsync() { await Controller.DisposeAsync(); await session.DisposeAsync(); await renderer.DisposeAsync(); }
    }

    private sealed class RecordingRenderExecution : ICanvas2DRenderExecution
    {
        internal int RenderCount { get; private set; }

        public ValueTask<Canvas2DInteropOperationResult> InitializeAsync(
            string canvasElementId,
            Canvas2DSurfaceSize surfaceSize,
            ImmutableSortedDictionary<string, string> imageResources,
            ImmutableArray<Canvas2DFontResource> fontResources,
            string? defaultFontFamily) =>
            ValueTask.FromResult(Success());

        public ValueTask<Canvas2DInteropOperationResult> ResizeAsync(
            Canvas2DSurfaceSize surfaceSize) =>
            ValueTask.FromResult(Success());

        public ValueTask<Canvas2DInteropOperationResult> RenderAsync(Canvas2DRenderFrame frame)
        {
            RenderCount++;
            return ValueTask.FromResult(Success());
        }

        public ValueTask<Canvas2DInteropOperationResult> RenderViewportAsync(Canvas2DViewportFrame frame)
        {
            RenderCount++;
            return ValueTask.FromResult(Success());
        }

        public ValueTask<Canvas2DTextMeasurementInteropResult> MeasureTextAsync(
            Canvas2DTextMeasurementRequestData request)
        {
            var width = request.Text.Sum(character => character switch
            {
                ' ' => request.FontSize * 0.33d,
                >= 'A' and <= 'Z' => request.FontSize * 0.62d,
                >= 'a' and <= 'z' => request.FontSize * 0.54d,
                >= '0' and <= '9' => request.FontSize * 0.55d,
                _ => request.FontSize * 0.58d,
            });
            var ascent = request.FontSize * 0.75d;
            var descent = request.FontSize * 0.25d;
            return ValueTask.FromResult(new Canvas2DTextMeasurementInteropResult
            {
                Succeeded = true,
                Width = width,
                Ascent = ascent,
                Descent = descent,
                LineHeight = request.LineHeight,
                BoundingX = 0d,
                BoundingY = -ascent,
                BoundingWidth = width,
                BoundingHeight = ascent + descent,
                ResolvedFontIdentity = $"{request.FontIdentity}@{request.FontVersion}",
            });
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private static Canvas2DInteropOperationResult Success() => new() { Succeeded = true };
    }
}
