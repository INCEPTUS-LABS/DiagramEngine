using Inceptus.DiagramEngine.Contracts.Canvas2D;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private string _annotationKind = "text";
    private Guid _annotationAttachment;
    private readonly Dictionary<SemanticElementId, DemoAnnotationMessage> _notes = [];
    private SemanticElementId? SelectedBody => _model?.State.Selection.Value is { HasValue: true } selected &&
        selected.Value.Owners is [TargetRef.SemanticElement owner] ? owner.Id : null;
    private bool HasSelectedBody => SelectedBody is not null;
    private Task ChangeSelectedAnnotation(bool remove) => _artifactTask = ChangeSelectedAnnotationCore(remove);
    private async Task ChangeSelectedAnnotationCore(bool remove)
    {
        if (_artifactBusy || SelectedBody is not { } selected || _model is not { } model || model.View is not { } view ||
            model.State.Guards.Decoration.Value is not { HasValue: true } decoration) return;
        _artifactBusy = true;
        var guard = decoration.Value;
        try
        {
            var captured = await model.Session.Presentation.CaptureAsync(view, _lifetime.Token);
            model.Report(captured);
            if (!captured.Value.HasValue) return;
            var capture = captured.Value.Value;
            var bodies = capture.Data.DecorationParts.Where(p => p.Kind == Canvas2DDecorationPartKind.NodeBody && p.OwnerKind == Canvas2DDecorationOwnerKind.Element).ToLookup(p => p.OwnerId);
            if (bodies[selected].Count() != 1) { model.Status = "A single visible body is required."; return; }
            var notes = _annotationAttachment == guard.Document.AttachmentId ? new Dictionary<SemanticElementId, DemoAnnotationMessage>(_notes) : [];
            if (remove) notes.Remove(selected);
            else notes[selected] = new("note", _annotationKind == "svg" ? null : _annotationText, _annotationKind != "text", 0);
            var svg = await DemoAnnotationProvider.ReadSvgAsync(_lifetime.Token);
            var items = new List<Canvas2DSceneItem>();
            var resources = new Dictionary<string, Canvas2DDecorationSvgResource>(StringComparer.Ordinal);
            var revision = checked(guard.ApplicationRevision + 1);
            foreach (var (owner, message) in notes.OrderBy(n => n.Key.Value, StringComparer.Ordinal))
            {
                var input = DemoAnnotationProvider.CreateInput([message], svg);
                var context = new Canvas2DDecorationContext(guard.Document.AttachmentId, capture.Document.DocumentId, capture.Document.Revision,
                    capture.PresentationContext, guard.Generation, revision, capture.Data.Items, bodies[owner], capture.Resources.DefaultFontFamily);
                items.AddRange(input.Provider.Compose(context, input.Values).Items);
                foreach (var resource in input.Resources.SvgImages) resources[resource.Key] = resource.Value;
            }
            var result = await model.Session.Presentation.ReplaceDecorationsAsync(new(revision, DemoAnnotationProvider.ProviderId,
                new Canvas2DDecorationContent(items), new Canvas2DDecorationResourceSet(resources.Values)), guard, _lifetime.Token);
            model.Report(result);
            if (!result.Value.HasValue) return;
            _annotationAttachment = guard.Document.AttachmentId;
            _notes.Clear();
            foreach (var entry in notes) _notes.Add(entry.Key, entry.Value);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        finally { _artifactBusy = false; }
    }
}
