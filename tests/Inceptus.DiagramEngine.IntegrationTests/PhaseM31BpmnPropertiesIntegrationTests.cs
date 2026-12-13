using Inceptus.DiagramEngine.Contracts.Hosting;
using System.Collections.Immutable;
using System.Reflection;
using Inceptus.DiagramEngine.Demo.Demo;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Canvas2D.Rendering.Interop;
using Inceptus.DiagramEngine.Canvas2D.Scene;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Text;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class PhaseM31BpmnPropertiesIntegrationTests
{
    private const string InitialDescription =
        "Review the incoming customer order.\nCheck completeness before approval.";

    [Fact]
    public async Task TaskBodyAndLabelResolveTheExactSchemaWhileStartAndEndEventsExposeOnlyOptionalName()
    {
        await using var harness = await NativeSessionFixture.CreateAsync();
        await using var interaction = new Canvas2DInteractionController(harness.Session);
        var initial = harness.Composition.Document.CaptureSnapshot();
        var history = harness.State.HistoryStatus;
        var body = NodeBody(harness.Scene, BpmnDemoPipeline.TaskVisualId);
        var points = new[] { new PointD(body.Bounds.Left + body.Bounds.Width * 0.25, body.Bounds.Top + body.Bounds.Height * 0.8),
            DocumentTextAnchor(Assert.Single(TaskLabelLines(harness.Scene))) };
        foreach (var point in points)
        {
            var context = await interaction.PointerContextMenuAsync(harness.Scene.ViewportTransform.TransformPoint(point));
            Assert.Equal(BpmnDemoPipeline.TaskVisualId, Assert.Single(context.SessionState.EditorState.Selection));
            AssertTaskIdentityAndFields(harness.Inspect(BpmnDemoPipeline.TaskVisualId));
        }
        foreach (var (visualId, semanticId, typeId) in new[]
        {
            (BpmnDemoPipeline.StartEventVisualId, BpmnDemoPipeline.StartEventId, BpmnSemanticTypes.StartEvent),
            (BpmnDemoPipeline.EndEventVisualId, BpmnDemoPipeline.EndEventId, BpmnSemanticTypes.EndEvent),
        })
        {
            var context = await interaction.PointerContextMenuAsync(harness.Scene.ViewportTransform.TransformPoint(Center(NodeBody(harness.Scene, visualId).Bounds)));
            Assert.Equal(visualId, Assert.Single(context.SessionState.EditorState.Selection));
            Assert.Equal(semanticId, initial.VisualModel.VisualStates.Single(v => v.Id == visualId).SemanticElementId);
            var properties = harness.Inspect(visualId);
            Assert.Equal("bpmn:properties/" + typeId.Value, properties.SchemaId);
            Assert.Empty(properties.AllowedTypes);
            Assert.All(properties.Fields.Where(f => f.Id.StartsWith("visual:", StringComparison.Ordinal)), f => Assert.True(f.ReadOnly));
            var field = Assert.Single(properties.Fields.Where(f => !f.Id.StartsWith("visual:", StringComparison.Ordinal)));
            Assert.Equal("name", field.Id);
            Assert.False(field.ReadOnly);
        }
        Assert.Same(initial, harness.Composition.Document.CaptureSnapshot());
        Assert.Equal(history, harness.State.HistoryStatus);
    }

    [Fact]
    public async Task CodeEditIsIndependentAndUndoRedoRefreshNativeInspection()
    {
        await using var harness = await NativeSessionFixture.CreateAsync();
        var original = harness.Inspect(BpmnDemoPipeline.TaskVisualId);
        var visualsBefore = CaptureTaskVisuals(harness.Scene);
        var stateBefore = harness.State;
        var renderCountBefore = harness.Execution.RenderCount;

        var committed = await CommitFieldAsync(
            harness,
            original,
            "code",
            "REVIEW_CUSTOMER_ORDER");

        Assert.Equal(
            "REVIEW_CUSTOMER_ORDER",
            TaskProperty(harness, BpmnSemanticProperties.Code).TextValue);
        Assert.Equal("Review order", TaskProperty(harness, BpmnSemanticProperties.Name).TextValue);
        AssertField(committed, "code", "REVIEW_CUSTOMER_ORDER", PropertyValueKind.Text);
        AssertTaskVisualsEqual(visualsBefore, CaptureTaskVisuals(harness.Scene));
        AssertOneCommit(stateBefore, harness.State);
        Assert.Equal(renderCountBefore + 1, harness.Execution.RenderCount);

        await harness.UndoAsync();
        Assert.Equal("REVIEW_ORDER", TaskProperty(harness, BpmnSemanticProperties.Code).TextValue);
        AssertCurrentField(harness, "code", "REVIEW_ORDER", PropertyValueKind.Text);
        AssertTaskVisualsEqual(visualsBefore, CaptureTaskVisuals(harness.Scene));

        await harness.RedoAsync();
        Assert.Equal(
            "REVIEW_CUSTOMER_ORDER",
            TaskProperty(harness, BpmnSemanticProperties.Code).TextValue);
        AssertCurrentField(
            harness,
            "code",
            "REVIEW_CUSTOMER_ORDER",
            PropertyValueKind.Text);
        AssertTaskVisualsEqual(visualsBefore, CaptureTaskVisuals(harness.Scene));
    }

    [Fact]
    public async Task NameEditRebuildsTheProjectedAndSceneLabelWithoutChangingGeometryOrRoutes()
    {
        const string renamed = "Review customer order";
        await using var harness = await NativeSessionFixture.CreateAsync();
        var original = harness.Inspect(BpmnDemoPipeline.TaskVisualId);
        var visualsBefore = CaptureTaskVisuals(harness.Scene);

        var committed = await CommitFieldAsync(harness, original, "name", renamed);

        Assert.Equal(renamed, TaskProperty(harness, BpmnSemanticProperties.Name).TextValue);
        Assert.Equal("REVIEW_ORDER", TaskProperty(harness, BpmnSemanticProperties.Code).TextValue);
        AssertField(committed, "name", renamed, PropertyValueKind.Text);
        var renamedVisuals = CaptureTaskVisuals(harness.Scene);
        AssertGeometryAndRoutesEqual(visualsBefore, renamedVisuals);
        Assert.Equal(renamed, renamedVisuals.Label);
        Assert.Equal(
            renamed,
            Assert.Single(
                harness.State.ProjectedGraph!.Labels,
                label => label.Source.SemanticElementId == BpmnDemoPipeline.TaskId).Text);

        await harness.UndoAsync();
        Assert.Equal("Review order", CaptureTaskVisuals(harness.Scene).Label);
        AssertCurrentField(harness, "name", "Review order", PropertyValueKind.Text);

        await harness.RedoAsync();
        Assert.Equal(renamed, CaptureTaskVisuals(harness.Scene).Label);
        AssertCurrentField(harness, "name", renamed, PropertyValueKind.Text);
    }

    [Fact]
    public async Task ExternalAuthoritativeNameUpdateRefreshesNativeInspectionAndScene()
    {
        const string renamed = "Externally updated review";
        await using var harness = await NativeSessionFixture.CreateAsync();
        var original = harness.Inspect(BpmnDemoPipeline.TaskVisualId);

        var result = await harness.Session.ExecuteAsync(new UpdateSemanticElementNameCommand(
            harness.Composition.Document.DocumentId,
            harness.State.DocumentRevision,
            BpmnDemoPipeline.TaskId,
            BpmnSemanticProperties.Name,
            renamed));

        Assert.True(result.IsCommitted);
        await harness.Session.WaitForIdleAsync();
        AssertCurrentField(harness, "name", renamed, PropertyValueKind.Text);
        Assert.Equal(renamed, CaptureTaskVisuals(harness.Scene).Label);

        var refreshed = harness.Inspect(
            BpmnDemoPipeline.TaskVisualId);
        AssertField(refreshed, "name", renamed, PropertyValueKind.Text);
    }

    [Fact]
    public async Task ElementNumberIsTypedAndEmptyPatchPerformsNoPersistentWork()
    {
        await using var harness = await NativeSessionFixture.CreateAsync();
        var original = harness.Inspect(BpmnDemoPipeline.TaskVisualId);
        var before = harness.Composition.Document.CaptureSnapshot();
        var state = harness.State;
        var renders = harness.Execution.RenderCount;
        var noOp = Assert.IsType<NativeActionPlanResult.Ready>(harness.Plan(BpmnDemoPipeline.TaskVisualId,
            new PropertyPatch(ImmutableDictionary<string, PropertyValue>.Empty)));
        Assert.IsType<NativeActionPlan.NoChange>(noOp.Plan);
        Assert.Same(before, harness.Composition.Document.CaptureSnapshot());
        Assert.Equal(state.DocumentRevision, harness.State.DocumentRevision);
        Assert.Equal(state.HistoryStatus, harness.State.HistoryStatus);
        Assert.Same(state.CurrentScene, harness.State.CurrentScene);
        Assert.Equal(renders, harness.Execution.RenderCount);
        var visuals = CaptureTaskVisuals(harness.Scene);
        var committed = await CommitFieldAsync(harness, original, "element-number", "21");
        Assert.Equal(PropertyValueKind.Integer, TaskProperty(harness, BpmnSemanticProperties.ElementNumber).Kind);
        Assert.Equal(21L, TaskProperty(harness, BpmnSemanticProperties.ElementNumber).IntegerValue);
        AssertField(committed, "element-number", "21", PropertyValueKind.Integer);
        AssertTaskVisualsEqual(visuals, CaptureTaskVisuals(harness.Scene));
        await harness.UndoAsync();
        Assert.Equal(20L, TaskProperty(harness, BpmnSemanticProperties.ElementNumber).IntegerValue);
        AssertCurrentField(harness, "element-number", "20", PropertyValueKind.Integer);
        await harness.RedoAsync();
        Assert.Equal(21L, TaskProperty(harness, BpmnSemanticProperties.ElementNumber).IntegerValue);
        AssertCurrentField(harness, "element-number", "21", PropertyValueKind.Integer);
        AssertTaskVisualsEqual(visuals, CaptureTaskVisuals(harness.Scene));
    }

    [Fact]
    public async Task MultilineDescriptionPersistsExactlyAndRemainsVisuallyNeutralAcrossHistory()
    {
        const string description =
            "Review customer details.\nCheck approval limits.\r\nRecord the decision.";
        await using var harness = await NativeSessionFixture.CreateAsync();
        var original = harness.Inspect(BpmnDemoPipeline.TaskVisualId);
        var visualsBefore = CaptureTaskVisuals(harness.Scene);

        var committed = await CommitFieldAsync(
            harness,
            original,
            "description",
            description);

        Assert.Equal(
            description,
            TaskProperty(harness, BpmnSemanticProperties.Description).TextValue);
        AssertField(committed, "description", description, PropertyValueKind.Text);
        AssertTaskVisualsEqual(visualsBefore, CaptureTaskVisuals(harness.Scene));

        await harness.UndoAsync();
        Assert.Equal(
            InitialDescription,
            TaskProperty(harness, BpmnSemanticProperties.Description).TextValue);
        AssertCurrentField(
            harness,
            "description",
            InitialDescription,
            PropertyValueKind.Text);

        await harness.RedoAsync();
        Assert.Equal(
            description,
            TaskProperty(harness, BpmnSemanticProperties.Description).TextValue);
        AssertCurrentField(harness, "description", description, PropertyValueKind.Text);
        AssertTaskVisualsEqual(visualsBefore, CaptureTaskVisuals(harness.Scene));
    }

    private static void AssertTaskIdentityAndFields(NativePropertyDefinition properties)
    {
        Assert.Equal("bpmn:properties/" + BpmnSemanticTypes.UserTask.Value, properties.SchemaId);
        Assert.Collection(
            properties.Fields.Where(f => !f.Id.StartsWith("visual:", StringComparison.Ordinal)),
            field => AssertDefinition(
                field,
                "code",
                "Code",
                BpmnSemanticProperties.Code,
                ElementPropertyEditorKind.SingleLineText,
                SemanticPropertyMutationKind.Property,
                "REVIEW_ORDER",
                PropertyValueKind.Text),
            field => AssertDefinition(
                field,
                "name",
                "Name",
                BpmnSemanticProperties.Name,
                ElementPropertyEditorKind.SingleLineText,
                SemanticPropertyMutationKind.Name,
                "Review order",
                PropertyValueKind.Text),
            field => AssertDefinition(
                field,
                "element-number",
                "Element number",
                BpmnSemanticProperties.ElementNumber,
                ElementPropertyEditorKind.Integer,
                SemanticPropertyMutationKind.Property,
                "20",
                PropertyValueKind.Integer),
            field => AssertDefinition(
                field,
                "description",
                "Description",
                BpmnSemanticProperties.Description,
                ElementPropertyEditorKind.MultilineText,
                SemanticPropertyMutationKind.Property,
                InitialDescription,
                PropertyValueKind.Text));
    }

    private static void AssertDefinition(PropertyField field, string fieldId, string displayName,
        string propertyKey, ElementPropertyEditorKind editorKind, SemanticPropertyMutationKind mutationKind,
        string editorValue, PropertyValueKind valueKind)
    {
        var schema = Inceptus.DiagramEngine.Bpmn.BpmnPluginRegistration.N100.PropertiesSchemas.Single(x => x.SemanticTypeId == BpmnSemanticTypes.UserTask);
        var definition = schema.Fields.Single(f => f.FieldId.Value == field.Id);
        Assert.Equal(fieldId, field.Id);
        Assert.Equal(displayName, field.Label);
        Assert.Equal(propertyKey, definition.SemanticPropertyKey);
        Assert.Equal(editorKind, definition.EditorKind);
        Assert.Equal(mutationKind, definition.MutationKind);
        Assert.True(definition.IsEditable);
        Assert.False(field.ReadOnly);
        Assert.NotNull(field.Value);
        Assert.Equal(valueKind, field.Kind);
        Assert.Equal(editorValue, FieldText(field));
    }

    private static async Task<NativePropertyDefinition> CommitFieldAsync(NativeSessionFixture harness,
        NativePropertyDefinition authoritative, string fieldId, string editorValue)
    {
        var field = authoritative.Fields.Single(f => f.Id == fieldId);
        var value = field.Kind == PropertyValueKind.Integer
            ? PropertyValue.FromInteger(long.Parse(editorValue, System.Globalization.CultureInfo.InvariantCulture))
            : PropertyValue.FromText(editorValue);
        await harness.ApplyAsync(BpmnDemoPipeline.TaskVisualId, fieldId, value);
        return harness.Inspect(BpmnDemoPipeline.TaskVisualId);
    }



    private static void AssertField(NativePropertyDefinition properties, string fieldId, string editorValue, PropertyValueKind kind)
    {
        var field = properties.Fields.Single(f => f.Id == fieldId);
        Assert.Equal(kind, field.Kind);
        Assert.Equal(editorValue, FieldText(field));
    }

    private static string FieldText(PropertyField field) => field.Kind == PropertyValueKind.Integer
        ? field.Value!.IntegerValue.ToString(System.Globalization.CultureInfo.InvariantCulture) : field.Value!.TextValue;

    private static void AssertCurrentField(NativeSessionFixture harness, string fieldId, string editorValue, PropertyValueKind kind) =>
        AssertField(harness.Inspect(BpmnDemoPipeline.TaskVisualId), fieldId, editorValue, kind);

    private static PropertyValue TaskProperty(NativeSessionFixture harness, string propertyKey)
    {
        var document = harness.Composition.Document.CaptureSnapshot();
        Assert.True(document.SemanticModel.TryGetElement(
            BpmnDemoPipeline.TaskId,
            out var task));
        return Assert.IsType<PropertyValue>(task!.Properties[propertyKey]);
    }

    private static void AssertOneCommit(
        EditingSessionState before,
        EditingSessionState after)
    {
        Assert.Equal(before.DocumentRevision.Value + 1, after.DocumentRevision.Value);
        Assert.Equal(before.HistoryStatus.EntryCount + 1, after.HistoryStatus.EntryCount);
        Assert.True(after.HistoryStatus.CanUndo);
        Assert.False(after.HistoryStatus.CanRedo);
    }

    private static TaskVisualSnapshot CaptureTaskVisuals(Canvas2DScene scene)
    {
        var body = NodeBody(scene, BpmnDemoPipeline.TaskVisualId);
        return new TaskVisualSnapshot(
            body.Id,
            body.Bounds,
            body.Transform,
            body.Geometry,
            body.Style,
            ConnectorPath(scene, BpmnDemoPipeline.FirstSequenceFlowVisualId),
            ConnectorPath(scene, BpmnDemoPipeline.SecondSequenceFlowVisualId),
            TaskLabelText(scene));
    }

    private static void AssertGeometryAndRoutesEqual(
        TaskVisualSnapshot expected,
        TaskVisualSnapshot actual)
    {
        Assert.Equal(expected.BodyId, actual.BodyId);
        Assert.Equal(expected.BodyBounds, actual.BodyBounds);
        Assert.Equal(expected.BodyTransform, actual.BodyTransform);
        Assert.Equal(expected.BodyGeometry, actual.BodyGeometry);
        Assert.Equal(expected.BodyStyle, actual.BodyStyle);
        Assert.Equal(expected.FirstRoute.AsEnumerable(), actual.FirstRoute.AsEnumerable());
        Assert.Equal(expected.SecondRoute.AsEnumerable(), actual.SecondRoute.AsEnumerable());
    }

    private static void AssertTaskVisualsEqual(
        TaskVisualSnapshot expected,
        TaskVisualSnapshot actual)
    {
        AssertGeometryAndRoutesEqual(expected, actual);
        Assert.Equal(expected.Label, actual.Label);
    }

    private static Canvas2DSceneItem NodeBody(
        Canvas2DScene scene,
        VisualStateId visualStateId) =>
        Assert.Single(scene.Items, item =>
            item.Layer == Canvas2DSceneLayer.Content &&
            item.Origin.VisualStateId == visualStateId &&
            item.IsVisible &&
            item.HitTestPolicy.Mode != Canvas2DHitTestMode.None);

    private static ImmutableArray<PointD> ConnectorPath(
        Canvas2DScene scene,
        VisualStateId visualStateId)
    {
        var connector = Assert.Single(scene.Items, item =>
            item.Layer == Canvas2DSceneLayer.Connector &&
            item.Origin.VisualStateId == visualStateId &&
            item.Geometry.Kind == Canvas2DSceneGeometryKind.Path &&
            !item.Metadata.ContainsKey(Canvas2DConnectorArrowMetadata.TargetArrow) &&
            item.HitTestPolicy.Mode != Canvas2DHitTestMode.None);
        return connector.Geometry.Points
            .Select(point => connector.Transform.TransformPoint(point))
            .ToImmutableArray();
    }

    private static Canvas2DSceneItem[] TaskLabelLines(Canvas2DScene scene) =>
        scene.Items
            .Where(item =>
                item.Layer == Canvas2DSceneLayer.Label &&
                item.Origin.VisualStateId == BpmnDemoPipeline.TaskVisualId &&
                item.Geometry.Kind == Canvas2DSceneGeometryKind.Text)
            .OrderBy(item => DocumentTextAnchor(item).Y)
            .ToArray();

    private static string TaskLabelText(Canvas2DScene scene) =>
        string.Join(" ", TaskLabelLines(scene)
            .Select(static item => item.Geometry.Content));

    private static PointD DocumentTextAnchor(Canvas2DSceneItem item) =>
        item.Transform.TransformPoint(item.Geometry.TextAnchor);

    private static PointD Center(RectD bounds) => new(
        bounds.Left + (bounds.Width / 2d),
        bounds.Top + (bounds.Height / 2d));



    private sealed record TaskVisualSnapshot(
        SceneObjectId BodyId,
        RectD BodyBounds,
        Matrix2D BodyTransform,
        Canvas2DSceneGeometry BodyGeometry,
        Canvas2DSceneStyle BodyStyle,
        ImmutableArray<PointD> FirstRoute,
        ImmutableArray<PointD> SecondRoute,
        string Label);

}
