using System.Diagnostics;
using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Demo.Publishing;
using Microsoft.JSInterop;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private bool _artifactBusy, _publishPools, _publishCurrentView;
    private string _annotationText = "Application status";
    private Task? _artifactTask;

    private Task ExportArtifact(string kind) => _artifactTask = ExportArtifactCore(kind, download: true);
    private async Task<bool> ExportArtifactCore(string kind, bool download)
    {
        if (_artifactBusy || _disposed || _model?.View is not { } view) return false;
        _artifactBusy = true;
        var model = _model;
        try
        {
            var captured = await model.Session.Presentation.CaptureAsync(view, _lifetime.Token);
            model.Report(captured);
            if (!captured.Value.HasValue || _disposed) return false;
            if (kind == "publication")
            {
                var result = await new BpmnPublishingService().GenerateAsync(captured.Value.Value,
                    new()
                    {
                        IncludePools = _publishPools,
                        InitialViewMode = _publishCurrentView
                        ? BpmnPublishingInitialViewMode.CurrentEditorView : BpmnPublishingInitialViewMode.FitEntireDiagram
                    },
                    DemoPublishedShell.Create(), _lifetime.Token);
                if (_disposed) return false;
                model.Report(result);
                if (!result.Value.HasValue) return false;
                if (download) await BrowserFileDownload.DownloadAsync(JavaScript, result.Value.Value.Archive.ToArray(), "application/zip", "published-process.zip", _lifetime.Token);
            }
            else
            {
                var format = kind == "svg" ? GraphicalFormat.Svg : GraphicalFormat.Png;
                var result = await new DiagramGraphicalExporter(JavaScript).ExportAsync(captured.Value.Value, new(format), _lifetime.Token);
                if (_disposed) return false;
                model.Report(result);
                if (!result.Value.HasValue) return false;
                if (download) await BrowserFileDownload.DownloadAsync(JavaScript, result.Value.Value.Bytes.ToArray(), result.Value.Value.MediaType, "diagram." + kind, _lifetime.Token);
            }
            return true;
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { return false; }
        catch (JSException) { if (!_disposed) model.Status = "Artifact delivery failed; native save state is unchanged."; return false; }
        finally { _artifactBusy = false; }
    }

    private Task ReplaceAnnotations() => _artifactTask = ReplaceAnnotationsCore();
    private async Task ReplaceAnnotationsCore()
    {
        if (_artifactBusy || _disposed || _model?.View is not { } view) return;
        _artifactBusy = true;
        var model = _model;
        var guard = model.State.Guards.Decoration.Value.Value;
        try
        {
            var captured = await model.Session.Presentation.CaptureAsync(view, _lifetime.Token);
            model.Report(captured);
            if (!captured.Value.HasValue || _disposed) return;
            var svg = await DemoAnnotationProvider.ReadSvgAsync(_lifetime.Token);
            var input = DemoAnnotationProvider.CreateInput(DemoAnnotationProvider.CreateMixedMessages(_annotationText), svg);
            var capture = captured.Value.Value;
            var revision = checked(guard.ApplicationRevision + 1);
            var context = new Canvas2DDecorationContext(guard.Document.AttachmentId, capture.Document.DocumentId, capture.Document.Revision,
                capture.PresentationContext, guard.Generation, revision, capture.Data.Items, capture.Data.DecorationParts, capture.Resources.DefaultFontFamily);
            var content = input.Provider.Compose(context, input.Values);
            model.Report(await model.Session.Presentation.ReplaceDecorationsAsync(new(revision, input.ProviderId, content, input.Resources), guard, _lifetime.Token));
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _artifactBusy = false; }
    }
    private Task ClearAnnotations() => _artifactTask = ClearAnnotationsCore();
    private async Task ClearAnnotationsCore()
    {
        if (_model is not { } model || !model.State.Guards.Decoration.IsAvailable) return;
        var cleared = await model.Session.Presentation.ClearDecorationsAsync(model.State.Guards.Decoration.Value.Value, _lifetime.Token);
        model.Report(cleared);
        if (cleared.Value.HasValue) _notes.Clear();
    }

    private Task MeasureArtifact(string kind) => _artifactTask = MeasureArtifactCore(kind);
    private Task MeasureAnnotations() => _artifactTask = MeasureAnnotationsCore();
    private async Task MeasureAnnotationsCore()
    {
        if (_measuring || _artifactBusy || _model?.View is not { } view) return;
        _measuring = _artifactBusy = true;
        var model = _model;
        try
        {
            var captured = await model.Session.Presentation.CaptureAsync(view, _lifetime.Token);
            model.Report(captured);
            if (!captured.Value.HasValue) return;
            var capture = captured.Value.Value;
            var input = DemoAnnotationProvider.CreateInput(DemoAnnotationProvider.CreateMixedMessages(_annotationText),
                await DemoAnnotationProvider.ReadSvgAsync(_lifetime.Token));
            var initial = model.State.Guards.Decoration.Value.Value;
            var context = new Canvas2DDecorationContext(initial.Document.AttachmentId, capture.Document.DocumentId, capture.Document.Revision,
                capture.PresentationContext, initial.Generation, initial.ApplicationRevision + 1, capture.Data.Items,
                capture.Data.DecorationParts, capture.Resources.DefaultFontFamily);
            var content = input.Provider.Compose(context, input.Values);
            var samples = new List<double>();
            for (var index = 0; index < 35; index++)
            {
                var guard = model.State.Guards.Decoration.Value.Value;
                var timer = Stopwatch.StartNew();
                var result = await model.Session.Presentation.ReplaceDecorationsAsync(
                    new(checked(guard.ApplicationRevision + 1), input.ProviderId, content, input.Resources), guard, _lifetime.Token);
                if (!result.Value.HasValue || !result.Value.Value.Presented) { model.Report(result); return; }
                var elapsed = timer.Elapsed.TotalMilliseconds;
                if (index >= 5) samples.Add(elapsed);
                model.Status = FormattableString.Invariant($"annotations {index + 1}/35: {elapsed:F3} ms");
                await InvokeAsync(StateHasChanged);
            }
            samples.Sort();
            _measurements += FormattableString.Invariant($"annotations {_template}: warmup=5 n=30; items={content.Items.Length}; p95={samples[28]:F3} ms; max={samples[^1]:F3} ms; frozen batch admission to renderer completion, initial capture/composition excluded.\n");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _measuring = _artifactBusy = false; }
    }
    private async Task MeasureArtifactCore(string kind)
    {
        if (_measuring || _model?.View is null) return;
        _measuring = true;
        var samples = new List<double>();
        try
        {
            for (var index = 0; index < 23; index++)
            {
                var timer = Stopwatch.StartNew();
                if (!await ExportArtifactCore(kind, download: false)) return;
                var elapsed = timer.Elapsed.TotalMilliseconds;
                if (index >= 3) samples.Add(elapsed);
                _model.Status = FormattableString.Invariant($"{kind} {index + 1}/23: {elapsed:F3} ms");
                await InvokeAsync(StateHasChanged);
            }
            samples.Sort();
            _measurements += FormattableString.Invariant($"capture+{kind} {_template}: warmup=3 n=20; p95={samples[18]:F3} ms; max={samples[^1]:F3} ms; complete immutable artifact, download excluded.\n");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _measuring = false; }
    }
}
