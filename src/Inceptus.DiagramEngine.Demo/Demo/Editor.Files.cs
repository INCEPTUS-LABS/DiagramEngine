using System.Text;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Text;
using Inceptus.DiagramEngine.Runtime.Documents;
using Microsoft.AspNetCore.Components.Forms;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private readonly string _measurementId = "external-import-" + Guid.NewGuid().ToString("N");
    private string _conversion = "";
    private bool _importing;
    private async Task ImportBpmn(InputFileChangeEventArgs input)
    {
        if (_model is not { } model || _importing) return;
        var expected = model.ExpectedInstallation;
        _importing = true;
        _conversion = "";
        try
        {
            await using var stream = input.File.OpenReadStream(16 * 1024 * 1024, _lifetime.Token);
            using var reader = new StreamReader(stream, detectEncodingFromByteOrderMarks: true);
            var xml = await reader.ReadToEndAsync(_lifetime.Token);
            var rendererConfiguration = new Canvas2DRendererConfiguration(
                fontResources: [new("org.dejavu.DejaVuSans", "2.37", "DejaVu Sans",
                    "_content/Inceptus.DiagramEngine.Blazor/fonts/DejaVuSans-2.37.ttf", 400, TextFontStyle.Normal)],
                defaultFontFamily: "DejaVu Sans");
            await using var renderer = new Canvas2DRenderer(JavaScript, rendererConfiguration);
            var initialized = await renderer.InitializeAsync(_measurementId, new(1, 1, 1), _lifetime.Token);
            if (!initialized.Succeeded) { model.Status = "Import measurement is unavailable."; return; }
            var converted = await BpmnStandardConverter.ImportAsync(xml, DemoBpmnImportPreparation.Create(renderer), _lifetime.Token);
            _conversion = string.Join("\n", converted.Diagnostics.Select(d => d.Code + ": " + d.Message)) + "\n" +
                string.Join("\n", converted.ConversionLog.Select(e => e.Disposition + ": " + e.Message + " (" + e.Code + ")"));
            if (!converted.Succeeded) { model.Status = "BPMN import rejected; current document retained."; return; }
            var prepared = await new NativeDocumentService(CanvasSurfaceTemplates.Contributions().AnchorPolicies).PrepareAsync(converted.Document!, new(), _lifetime.Token);
            model.Report(prepared);
            if (prepared.Value.HasValue && !_disposed)
                model.Report(await model.Session.Documents.ReplaceAsync(prepared.Value.Value, new(expected, new()), _lifetime.Token));
        }
        catch (IOException) { model.Status = "BPMN input could not be read; current document retained."; }
        catch (JSException) { model.Status = "BPMN preparation failed; current document retained."; }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _importing = false; }
    }
    private async Task ExportBpmn()
    {
        if (_model is not { } model) return;
        var captured = model.Session.Documents.Capture();
        if (!captured.Value.HasValue) { model.Report(captured); return; }
        var converted = BpmnStandardConverter.Export(captured.Value.Value.Document);
        _conversion = string.Join("\n", converted.Diagnostics.Select(d => d.Code + ": " + d.Message)) + "\n" +
            string.Join("\n", converted.ConversionLog.Select(e => e.Disposition + ": " + e.Message + " (" + e.Code + ")"));
        if (!converted.Succeeded) { model.Status = "BPMN export rejected."; return; }
        try
        {
            await BrowserFileDownload.DownloadAsync(JavaScript, Encoding.UTF8.GetBytes(converted.Xml!), "application/xml;charset=utf-8", "diagram.bpmn", _lifetime.Token);
            model.Status = "BPMN interchange downloaded; native save state unchanged.";
        }
        catch (JSException) { model.Status = "BPMN download failed."; }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }
}
