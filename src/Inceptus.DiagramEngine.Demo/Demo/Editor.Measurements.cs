using System.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private TaskCompletionSource? _hostRender;
    private bool _measuring;
    private async Task<bool> WaitForFrame()
    {
        if (_model?.Document is not { } document) return false;
        var idle = await _model.Session.WaitForIdleAsync(new(document.AttachmentId, Timeout: TimeSpan.FromSeconds(30),
            Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame), _lifetime.Token);
        if (idle.Status == OperationStatus.Succeeded) return true;
        _model.Report(idle);
        return false;
    }
    private async Task MeasureSurface(string workload)
    {
        if (_measuring || _model?.Document is null) return;
        _measuring = true;
        var model = _model;
        try
        {
            await model.Dismiss(); model.CloseDraft(); model.Application.Cancel();
            var prepared = workload == "replacement" ? await new NativeDocumentService(CanvasSurfaceTemplates.Contributions().AnchorPolicies)
                .PrepareAsync(model.Session.Documents.Capture().Value.Value.Document, new(), _lifetime.Token) : null;
            if (prepared is not null && !prepared.Value.HasValue) { model.Report(prepared); return; }
            var samples = new List<double>();
            var warmup = workload == "viewport" ? 5 : 3;
            var count = workload == "viewport" ? 30 : 20;
            for (var index = 0; index < count + warmup; index++)
            {
                if (workload == "attachment")
                {
                    await CancelDrop(); _mounted = false; await RenderHost();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    await foreach (var notification in model.Session.WatchAsync(new(), timeout.Token))
                        if (notification.State.Surface == DiagramSurfaceStatus.Detached) break;
                }
                var timer = Stopwatch.StartNew();
                if (workload == "viewport")
                {
                    // Begin away from the clamped document origin so a fresh fixture
                    // measures real viewport work, never a successful-looking no-op.
                    var result = await model.Session.Viewport.ApplyAsync(new ViewportIntent.Pan(new(index % 2 == 0 ? -8 : 8, 0)), model.View!, _lifetime.Token);
                    if (result.Status != OperationStatus.Succeeded) { model.Report(result); return; }
                }
                else if (workload == "replacement")
                {
                    var result = await model.Session.Documents.ReplaceAsync(prepared!.Value.Value,
                        new(new DocumentInstallationExpectation.Active(model.Document!), new()), _lifetime.Token);
                    if (result.Status != OperationStatus.Succeeded) { model.Report(result); return; }
                }
                else
                {
                    _mounted = true; await RenderHost();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));
                    await foreach (var notification in model.Session.WatchAsync(new(), timeout.Token))
                        if (notification.State.Guards.Geometry.IsAvailable) break;
                }
                if (!await WaitForFrame()) return;
                var elapsed = timer.Elapsed.TotalMilliseconds;
                if (index >= warmup) samples.Add(elapsed);
                model.Status = FormattableString.Invariant($"{workload} {index + 1}/{count + warmup}: {elapsed:F3} ms");
                await InvokeAsync(StateHasChanged);
            }
            samples.Sort();
            _measurements += FormattableString.Invariant($"{workload} {_template}: warmup={warmup} n={count}; p95={samples[(int)Math.Ceiling(count * .95) - 1]:F3} ms; max={samples[^1]:F3} ms; renderer completion, not physical paint.\n");
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _measuring = false; }
    }
    private async Task RenderHost()
    {
        var rendered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _hostRender = rendered;
        await InvokeAsync(StateHasChanged);
        await rendered.Task.WaitAsync(TimeSpan.FromSeconds(30), _lifetime.Token);
        if (ReferenceEquals(_hostRender, rendered)) _hostRender = null;
    }
}
