using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Demo.Demo;

/// <summary>Example application workflow. It never writes native state or retains menu tokens.</summary>
internal sealed class EditorActions(IDiagramSession session) : IDisposable
{
    private CancellationTokenSource? _pending;
    private long _generation;
    private bool _disposed;
    private CapturedTargetContext? _installedContext;
    private long _installedPolicy;
    private readonly Dictionary<(DocumentId Document, TargetRef Target), string> _notes = [];
    internal long PolicyRevision { get; private set; }
    internal long Generation => _generation;
    internal bool Enabled { get; private set; } = true;
    internal bool IsPending => _pending is not null;
    internal string? Result { get; private set; }
    internal string? Error { get; private set; }
    internal string Note { get; set; } = "";
    internal bool CanSaveNote => !_disposed && Enabled && _installedContext?.Targets.Length == 1;
    internal void ChangePolicy()
    {
        Enabled = !Enabled;
        PolicyRevision++;
        Cancel();
        Result = null;
        _installedContext = null;
        Note = "";
    }
    internal void Cancel()
    {
        _generation++;
        Result = null;
        Error = null;
        _installedContext = null;
        Note = "";
        var pending = _pending;
        _pending = null;
        pending?.Cancel();
    }
    internal async Task<bool> InspectAsync(CapturedTargetContext captured, Func<CancellationToken, Task<string>> load)
    {
        Cancel();
        Result = null;
        if (_disposed || !Enabled) return false;
        var generation = _generation;
        var policy = PolicyRevision;
        using var lifetime = new CancellationTokenSource();
        _pending = lifetime;
        try
        {
            if (!await IsCurrent()) return false;
            var text = await load(lifetime.Token).WaitAsync(lifetime.Token);
            if (!await IsCurrent()) return false;
            Result = text;
            _installedContext = captured;
            _installedPolicy = policy;
            Note = captured.Targets.Length == 1 ? _notes.GetValueOrDefault((captured.Document.DocumentId, captured.Targets[0]), "") : "";
            return true;
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { return false; }
        catch (Exception exception) when (exception is not OutOfMemoryException and not StackOverflowException)
        {
            // External work is not an engine failure; a retired request cannot replace newer UI.
            if (!_disposed && Enabled && generation == _generation && policy == PolicyRevision)
                Error = "Application inspection failed. The native document is unchanged.";
            return false;
        }
        finally { if (ReferenceEquals(_pending, lifetime)) _pending = null; }

        async Task<bool> IsCurrent()
        {
            if (_disposed || !Enabled || generation != _generation || policy != PolicyRevision || lifetime.IsCancellationRequested) return false;
            var validated = await session.Contexts.ResolveAsync(new ContextRequest.Captured(captured, ContextUse.ExplicitTargetApplicationAction), lifetime.Token);
            if (!validated.Value.HasValue) return false;
            await session.Contexts.ReleaseAsync(validated.Value.Value.Token);
            return !_disposed && Enabled && generation == _generation && policy == PolicyRevision && !lifetime.IsCancellationRequested;
        }
    }
    internal async Task<bool> SaveNoteAsync()
    {
        if (!CanSaveNote || _installedContext is not { } captured || _installedPolicy != PolicyRevision) return false;
        var generation = _generation;
        var value = Note;
        if (value.Length > 4096) return false;
        var validated = await session.Contexts.ResolveAsync(new ContextRequest.Captured(captured, ContextUse.ExplicitTargetApplicationAction));
        if (!validated.Value.HasValue) return false;
        await session.Contexts.ReleaseAsync(validated.Value.Value.Token);
        if (!CanSaveNote || generation != _generation || _installedPolicy != PolicyRevision) return false;
        _notes[(captured.Document.DocumentId, captured.Targets[0])] = value;
        Result = "Application note saved for the original target. Native document unchanged.";
        return true;
    }
    public void Dispose() { if (_disposed) return; _disposed = true; Cancel(); _notes.Clear(); }
}
