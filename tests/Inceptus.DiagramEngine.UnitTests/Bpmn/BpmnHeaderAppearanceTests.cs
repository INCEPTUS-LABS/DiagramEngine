using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Bpmn;

public sealed class BpmnHeaderAppearanceTests
{
    [Theory]
    [InlineData("pool-header", "#E9EEF5", "#7B8DA5", "#334155", "#eef2f7", "#64748b", "#0f172a")]
    [InlineData("lane-header", "#E7F0EF", "#76938F", "#294A45", "#eef2f7", "#64748b", "#0f172a")]
    [InlineData("participant-header", "#ECE9F4", "#8B80A3", "#433957", null, "#111827", "#111827")]
    public void HeaderDefaultsPreserveWhiteAndDefineMatteMixed(string family, string background, string border,
        string text, string? whiteBackground, string whiteBorder, string whiteText)
    {
        Assert.Equal(new BpmnElementColours(background, border, text), BpmnAppearanceSettings.Preset("mixed", family));
        Assert.Equal(new BpmnElementColours(whiteBackground, whiteBorder, whiteText), BpmnAppearanceSettings.Resolve(null).Colours[family]);
        foreach (var scheme in BpmnAppearanceSettings.Schemes)
            foreach (var channel in BpmnAppearanceSettings.Channels)
                Assert.True(BpmnAppearanceSettings.IsColourKey(BpmnAppearanceSettings.Key(scheme, family, channel)));
    }

    [Fact]
    public void HeaderFallbackPreservesInvalidAndFutureMetadata()
    {
        var key = BpmnAppearanceSettings.Key("white", "participant-header", "background");
        var metadata = new DocumentMetadataSnapshot(new("headers"), DocumentRevision.Zero,
            extensionProperties: [new(key, PropertyValue.FromText("transparent")), new("bpmn:appearance.future", PropertyValue.FromText("raw"))]);
        var appearance = BpmnAppearanceSettings.Resolve(metadata);
        Assert.Null(appearance.Colours["participant-header"].Background);
        Assert.Contains(key, appearance.InvalidKeys);
        Assert.Equal("transparent", metadata.ExtensionProperties[key].TextValue);
    }
}
