using System.Globalization;
using System.Text;
using System.Text.Json;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Visuals;
using Inceptus.DiagramEngine.Demo.Publishing;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Canvas2D;

public sealed partial class DiagramSessionStage6Tests
{
    [Theory]
    [InlineData("pl-PL")]
    [InlineData("fr-FR")]
    public async Task Stage6NativeAndPublishedFormatsRemainByteIdenticalAcrossCultures(string culture)
    {
        var original = CultureInfo.CurrentCulture;
        var originalUi = CultureInfo.CurrentUICulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("en-GB");
            var (session, _) = await Sample("sample:representative");
            await using var owned = session;
            var guard = session.CaptureState().Guards.Document.Value.Value;
            Assert.Equal(OperationStatus.Succeeded, (await session.Commands.ExecuteAsync(
                new UpdateDocumentPublicationCommand(guard.DocumentId, guard.Revision, "culture", "Culture process", null), guard)).Status);
            await Ready(session);
            var capture = await Capture(session);
            var native = NativeDocumentSerializer.Export(capture.Document);
            var service = new BpmnPublishingService();
            var shell = DemoPublishedShell.Create();
            var english = await service.GenerateAsync(capture, new(), shell);
            Assert.Equal(OperationStatus.Succeeded, english.Status);
            var badEnglish = NativeDocumentSerializer.Import(Encoding.UTF8.GetBytes("{}"));

            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(culture);
            var localizedCapture = await Capture(session);
            var localized = await service.GenerateAsync(localizedCapture, new(), shell);
            Assert.True(localized.Status == OperationStatus.Succeeded, string.Join(";", localized.Diagnostics));
            Assert.Equal(english.Value.Value.Archive.ToArray(), localized.Value.Value.Archive.ToArray());
            Assert.Equal(native.ToArray(), NativeDocumentSerializer.Export(localizedCapture.Document).ToArray());
            Assert.Same(capture.Document, localizedCapture.Document);
            var imported = NativeDocumentSerializer.Import(native.AsMemory(),
                new ElementConnectorAnchorPolicyRegistry(BpmnPluginRegistration.N100.ConnectorAnchorPolicies));
            Assert.True(imported.Succeeded);
            Assert.Equal(native.ToArray(), NativeDocumentSerializer.Export(imported.Document!).ToArray());
            using var nativeJson = JsonDocument.Parse(native.AsMemory());
            Assert.Equal("Inceptus.Document", nativeJson.RootElement.GetProperty("format").GetString());
            Assert.Equal(2, nativeJson.RootElement.GetProperty("formatVersion").GetInt32());
            using var publishedJson = JsonDocument.Parse(localized.Value.Value.ProcessJson.AsMemory());
            Assert.Equal("Inceptus.PublishedProcess", publishedJson.RootElement.GetProperty("format").GetString());
            Assert.Equal(1, publishedJson.RootElement.GetProperty("formatVersion").GetInt32());
            Assert.True(publishedJson.RootElement.TryGetProperty("runtime", out _));
            var badLocalized = NativeDocumentSerializer.Import(Encoding.UTF8.GetBytes("{}"));
            Assert.Equal(badEnglish.Diagnostics.Select(d => (d.Code, d.Severity, d.Message)),
                badLocalized.Diagnostics.Select(d => (d.Code, d.Severity, d.Message)));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
            CultureInfo.CurrentUICulture = originalUi;
        }
    }
}
