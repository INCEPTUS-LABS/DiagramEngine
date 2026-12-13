using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Tests.Support;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.IntegrationTests;

public sealed class BpmnStandardConversionIntegrationTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportedProcessUsesNormalSessionSceneEditingHistoryNativeSaveAndStandardExport(bool lanes)
    {
        var laneXml = lanes ? "<laneSet><lane id='l1' name='Sales'><flowNodeRef>a</flowNodeRef></lane><lane id='l2' name='Warehouse'><flowNodeRef>b</flowNodeRef></lane></laneSet>" : string.Empty;
        var xml = "<definitions xmlns='http://www.omg.org/spec/BPMN/20100524/MODEL' targetNamespace='urn:test'><process id='p'>" + laneXml +
            "<userTask id='a' name='Review'/><serviceTask id='b' name='Complete'/><sequenceFlow id='f' sourceRef='a' targetRef='b'/></process></definitions>";
        var imported = BpmnStandardConverter.Import(xml);
        Assert.True(imported.Succeeded, string.Join(Environment.NewLine, imported.Diagnostics.Select(diagnostic => diagnostic.Message)));
        await using var test = await NativeSessionFixture.CreateAsync(await NativeBpmnTestPipeline.CreateAsync(imported.Document));
        var composition = test.Composition;
        var session = test.Session;
        Assert.Contains(test.Scene.Items, item => item.Origin.VisualStateId?.Value == "bpmn:visual:a");
        Assert.Contains(test.Scene.Items, item => item.Origin.VisualStateId?.Value == "bpmn:visual:f");
        var document = composition.Document.CaptureSnapshot();
        Assert.True((await session.ExecuteAsync(new UpdateSemanticElementNameCommand(document.DocumentId, document.Revision,
            new SemanticElementId("a"), BpmnSemanticProperties.Name, "Reviewed"))).IsCommitted);
        await session.WaitForIdleAsync();
        Assert.True((await session.UndoAsync()).Succeeded);
        await session.WaitForIdleAsync();
        Assert.Equal("Review", Name());
        Assert.True((await session.RedoAsync()).Succeeded);
        await session.WaitForIdleAsync();
        Assert.Equal("Reviewed", Name());
        document = composition.Document.CaptureSnapshot();
        var native = BpmnDocumentSerializer.Deserialize(BpmnDocumentSerializer.Serialize(document).AsMemory());
        Assert.True(native.Succeeded);
        Assert.Equal(document, native.Document);
        var exported = BpmnStandardConverter.Export(document);
        Assert.True(exported.Succeeded, string.Join(Environment.NewLine, exported.Diagnostics.Select(diagnostic => diagnostic.Message)));
        var again = BpmnStandardConverter.Import(exported.Xml!);
        Assert.True(again.Succeeded);
        var flow = Assert.Single(again.Document!.SemanticModel.Relationships);
        Assert.Equal(new SemanticElementId("a"), flow.SourceId);
        Assert.Equal(new SemanticElementId("b"), flow.TargetId);
        Assert.Equal(BpmnSemanticTypes.UserTask, again.Document.SemanticModel.Elements.Single(element => element.Id == flow.SourceId).TypeId);
        Assert.Equal("Reviewed", again.Document.SemanticModel.Elements.Single(element => element.Id == flow.SourceId).Properties[BpmnSemanticProperties.Name].TextValue);
        Assert.Equal(1, session.CaptureState().HistoryStatus.EntryCount);

        string Name() => composition.Document.CaptureSnapshot().SemanticModel.Elements.Single(element => element.Id.Value == "a").Properties[BpmnSemanticProperties.Name].TextValue;
    }
}
