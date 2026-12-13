using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Bpmn;

public sealed class BpmnAppearanceTests
{
    [Theory]
    [InlineData("start-event", "#E5F1E8", "#60846B", "#223D2B")]
    [InlineData("task", "#E7EFF8", "#5D7FA5", "#263C56")]
    [InlineData("gateway", "#F8F1D9", "#9B8744", "#493E20")]
    [InlineData("end-event", "#F7E5E5", "#A46B6B", "#552D2D")]
    public void AppearancePresetsAndLegacyDefaults(string family, string background, string border, string text)
    {
        Assert.Equal(new BpmnElementColours(background, border, text), BpmnAppearanceSettings.Preset("mixed", family));
        Assert.Equal(new BpmnElementColours("#ffffff", "#000000", "#000000"), BpmnAppearanceSettings.Resolve(null).Colours[family]);
    }

    [Theory]
    [InlineData("red")]
    [InlineData("#123")]
    [InlineData("#12345678")]
    [InlineData("url(test)")]
    [InlineData("#12345z")]
    public void AppearanceInvalidPaintFallsBackWithoutChangingRawMetadata(string raw)
    {
        var key = BpmnAppearanceSettings.Key("mixed", "task", "background");
        var metadata = Metadata(new(BpmnAppearanceSettings.SchemeKey, PropertyValue.FromText("mixed")), new(key, PropertyValue.FromText(raw)));
        var resolved = BpmnAppearanceSettings.Resolve(metadata);
        Assert.Equal("#E7EFF8", resolved.Colours["task"].Background);
        Assert.Contains(key, resolved.InvalidKeys);
        Assert.Equal(raw, metadata.ExtensionProperties[key].TextValue);
    }

    private static DocumentMetadataSnapshot Metadata(params KeyValuePair<string, PropertyValue>[] values) =>
        new(new DocumentId("appearance"), DocumentRevision.Zero, extensionProperties: values);
}
