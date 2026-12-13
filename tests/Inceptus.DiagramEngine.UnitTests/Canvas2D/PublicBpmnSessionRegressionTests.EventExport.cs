using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Demo.Publishing;
using Inceptus.DiagramEngine.Contracts.Publishing;
using System.Text;
using System.Text.Json;
using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class PublicBpmnSessionRegressionTests
{
    [Theory]
    [InlineData("white", "#000000", "#000000")]
    [InlineData("mixed", "#223D2B", "#552D2D")]
    [InlineData("custom", "#123456", "#654321")]
    public async Task EventNamesColoursAndExportsPreserveExecutionAndGeometry(string scheme, string startText, string endText)
    {
        await using var fixture = await PublicBpmnSessionFixture.CreateAsync(A23Snapshot(A23Edges("linear")));
        Assert.True((await fixture.ExecuteAsync(new UpdateDocumentPublicationCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, "appearance", "Appearance", null))).Commit.HasValue);
        var builder = new BpmnPublishingService();
        var before = await builder.GenerateAsync((await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value, new(), DemoPublishedShell.Create());
        Assert.True(before.Value.HasValue, AppearanceDiagnostics(before.Diagnostics));
        var geometry = fixture.Snapshot;
        foreach (var (id, name) in new[] { ("start", "Order received"), ("end", "Order completed") })
            Assert.True((await fixture.ExecuteAsync(new UpdateBpmnEventNameCommand(fixture.Guard.DocumentId, fixture.Guard.Revision, new(id), name))).Commit.HasValue);
        Assert.True((await fixture.ExecuteAsync(new SetBpmnDocumentAppearanceCommand(fixture.Guard.DocumentId, fixture.Guard.Revision,
            [new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText(scheme == "white" ? "white" : "mixed")),
             new(BpmnAppearanceSettings.Key(scheme == "white" ? "white" : "mixed", "start-event", "text"), PropertyValue.FromText(startText)),
             new(BpmnAppearanceSettings.Key(scheme == "white" ? "white" : "mixed", "end-event", "text"), PropertyValue.FromText(endText))]))).Commit.HasValue);
        await fixture.IdleAsync();
        var renamed = fixture.Snapshot;
        Assert.Equal(geometry.VisualModel.VisualStates.AsEnumerable(), renamed.VisualModel.VisualStates);
        foreach (var scope in geometry.VisualModel.RoutingScopes!.Value)
        {
            var other = renamed.VisualModel.RoutingScopes!.Value.Single(item => item.ScopeId == scope.ScopeId);
            // Caption text and its measurements must refresh; node/container geometry must not.
            Assert.Equal(scope.Geometry.Nodes.AsEnumerable(), other.Geometry.Nodes);
            Assert.Equal(scope.Geometry.Regions.AsEnumerable(), other.Geometry.Regions);
            Assert.Equal(scope.Geometry.SpatialWidths.AsEnumerable(), other.Geometry.SpatialWidths);
            Assert.Equal(scope.Connectors.AsEnumerable(), other.Connectors);
        }
        var capture = (await fixture.Session.Presentation.CaptureAsync(fixture.View)).Value.Value;
        foreach (var (id, colour) in new[] { ("start", startText), ("end", endText) })
        {
            var labels = capture.Data.Items.Where(i => i.Origin.SemanticElementId?.Value == id && i.Geometry.Kind == Canvas2DSceneGeometryKind.Text).ToArray();
            Assert.NotEmpty(labels);
            Assert.All(labels, item => Assert.Equal(colour, item.Style.Fill));
        }
        var svg = await new DiagramGraphicalExporter().ExportAsync(capture, new(GraphicalFormat.Svg));
        Assert.Equal(OperationStatus.Succeeded, svg.Status);
        var svgText = Encoding.UTF8.GetString(svg.Value.Value.Bytes.AsSpan());
        Assert.Contains("Order received", svgText, StringComparison.Ordinal);
        Assert.Contains("Order completed", svgText, StringComparison.Ordinal);
        var browser = new AppearanceExportRuntime();
        Assert.True((await new DiagramGraphicalExporter(browser).ExportAsync(capture, new Inceptus.DiagramEngine.Contracts.Hosting.GraphicalExportOptions(GraphicalFormat.Png))).Value.HasValue);
        Assert.Contains(browser.Frame!.Items, item => item.Fill == startText);
        Assert.Contains(browser.Frame.Items, item => item.Fill == endText);
        var after = await builder.GenerateAsync(capture, new(), DemoPublishedShell.Create());
        Assert.True(after.Value.HasValue, AppearanceDiagnostics(after.Diagnostics));
        Assert.Equal(JsonSerializer.Serialize(before.Value.Value.Snapshot.Execution), JsonSerializer.Serialize(after.Value.Value.Snapshot.Execution));
        using var oldJson = JsonDocument.Parse(before.Value.Value.ProcessJson.AsMemory());
        using var newJson = JsonDocument.Parse(after.Value.Value.ProcessJson.AsMemory());
        Assert.Equal(oldJson.RootElement.GetProperty("tokenGraph").GetRawText(), newJson.RootElement.GetProperty("tokenGraph").GetRawText());
        Assert.Equal(1, newJson.RootElement.GetProperty("formatVersion").GetInt32());
        Assert.Contains("Order received", Encoding.UTF8.GetString(after.Value.Value.ProcessJson.AsSpan()), StringComparison.Ordinal);
        Assert.Contains("Order completed", Encoding.UTF8.GetString(after.Value.Value.ProcessJson.AsSpan()), StringComparison.Ordinal);
    }

}
