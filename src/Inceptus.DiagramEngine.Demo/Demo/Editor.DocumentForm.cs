using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Bpmn.Properties;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Profiles;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.Demo.Demo;

public partial class Editor
{
    private readonly Dictionary<ModelProfileId, bool> _availability = [], _visibility = [];
    private EditorDraft? _preparedDraft;
    private EditorDraft? _publicationDraft;
    private ViewGuard? _draftView;
    private ProfileViewRequest? _initialChoices;
    private ColourDraft? _colourDraft;
    private EditorDraft? _returnToColoursButton;
    private bool _applyingDocument, _validatingColours;

    private sealed class ColourDraft(EditorDraft parent, PropertyPatchGroup group)
    {
        internal EditorDraft Parent { get; } = parent;
        internal PropertyPatchGroup Group { get; } = group;
        internal Dictionary<string, string> Values { get; } =
            group.FieldIds.ToDictionary(id => id, id => parent.Values[id], StringComparer.Ordinal);
        internal string? Error { get; set; }
        internal string Scheme => Values[BpmnAppearanceSettings.SchemeKey];
    }

    private ColourDraft? ColoursFor(EditorDraft draft) => ReferenceEquals(_colourDraft?.Parent, draft) ? _colourDraft : null;

    private void PrepareDocumentForm(EditorDraft draft)
    {
        if (draft.Sheet.Target is not PropertyTarget.Document || ReferenceEquals(draft, _preparedDraft)) return;
        _colourDraft = null;
        _returnToColoursButton = null;
        _preparedDraft = draft;
        _draftView = _model!.View;
        _initialChoices = _model.State.ProfileView.Value is { HasValue: true } profile ? profile.Value.Choices : null;
        var captured = _model.Session.Documents.Capture();
        foreach (var item in _profiles)
        {
            _availability[item.Id] = captured.Value.HasValue && captured.Value.Value.Document.SemanticModel.ModelProfiles.IsAvailable(item.Id);
            _visibility[item.Id] = _initialChoices?.Visibility.GetValueOrDefault(item.Id, true) ?? true;
        }
    }
    private void OpenColours(EditorDraft draft)
    {
        if (_applyingDocument || !ReferenceEquals(_model?.Draft, draft) || !SameDocument(draft.Sheet.Guard, _model.Document)) return;
        _colourDraft = new(draft, draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "appearance"));
    }

    private void CloseColours(ColourDraft colours)
    {
        if (_validatingColours || !ReferenceEquals(_colourDraft, colours)) return;
        _colourDraft = null;
        _returnToColoursButton = colours.Parent;
    }

    private async Task UseColours(ColourDraft colours)
    {
        if (_validatingColours || _model is not { } model || !ReferenceEquals(model.Draft, colours.Parent) ||
            !ReferenceEquals(_colourDraft, colours) || colours.Parent.Sheet.Edit is not { } edit ||
            !SameDocument(colours.Parent.Sheet.Guard, model.Document)) return;
        if (colours.Parent.Patch(colours.Group, colours.Values) is not { } patch) return;
        _validatingColours = true;
        try
        {
            var result = await model.Session.Properties.ValidateDraftAsync(edit, patch, _lifetime.Token);
            if (!ReferenceEquals(model.Draft, colours.Parent) || !ReferenceEquals(_colourDraft, colours)) return;
            if (!result.Value.HasValue || !result.Value.Value.IsValid)
            {
                var diagnostics = result.Value.HasValue ? result.Value.Value.Diagnostics : result.Diagnostics;
                colours.Error = diagnostics.IsEmpty ? result.Status.ToString() :
                    string.Join("; ", diagnostics.Select(d => d.Code + " — " + d.Message));
                return;
            }
            foreach (var (id, value) in colours.Values) colours.Parent.Values[id] = value;
        }
        finally { _validatingColours = false; }
        CloseColours(colours);
    }

    private static void SetColourValue(ColourDraft colours, string id, string value)
    {
        colours.Values[id] = value;
        colours.Error = null;
    }

    private static void RestoreColours(ColourDraft colours)
    {
        var scheme = colours.Scheme;
        foreach (var family in BpmnAppearanceSettings.Families)
            foreach (var channel in BpmnAppearanceSettings.Channels)
                colours.Values[BpmnAppearanceSettings.Key(scheme, family, channel)] = string.Empty;
        colours.Error = null;
    }

    private static string ColourFamilyLabel(string family) => family switch
    {
        "start-event" => "Start Event",
        "task" => "Task",
        "gateway" => "Gateway",
        "end-event" => "End Event",
        "pool-header" => "Standalone Pool header",
        "lane-header" => "Lane header",
        "participant-header" => "Participant header",
        _ => family
    };

    private static string? PresetColour(BpmnElementColours preset, string channel) => channel switch
    {
        "background" => preset.Background,
        "border" => preset.Border,
        _ => preset.Text
    };

    private static string PreviewColour(ColourDraft colours, string family, string channel)
    {
        var value = colours.Values[BpmnAppearanceSettings.Key(colours.Scheme, family, channel)];
        return BpmnAppearanceSettings.IsColour(value) ? value :
            PresetColour(BpmnAppearanceSettings.Preset(colours.Scheme, family), channel) ?? "none";
    }

    private async Task OpenPublicationDetails()
    {
        if (_model is not { Document: { } guard } model || ReadOnly) return;
        await model.Inspect(new PropertyTarget.Document(), guard);
        _publicationDraft = model.Draft;
    }

    private async Task ApplyDocumentForm()
    {
        if (_applyingDocument) return;
        _applyingDocument = true;
        try { await ApplyDocumentChanges(); }
        finally { _applyingDocument = false; }
    }

    private async Task ApplyDocumentChanges()
    {
        if (_model is not { Draft: { } draft } model || _draftView is not { } view) return;
        var guard = draft.Sheet.Guard;
        var captured = model.Session.Documents.Capture();
        if (!captured.Value.HasValue || !SameDocument(guard, captured.Value.Value.Guard) || model.View?.Generation != view.Generation)
        { model.Status = "The document changed. Close and inspect again."; return; }
        var document = captured.Value.Value.Document;
        var commands = new List<ICommand>();
        if (draft.Sheet.Edit is { } edit)
        {
            var patch = draft.Patch(draft.Sheet.SupportedPatchGroups.Single(g => g.Id == "appearance"));
            if (patch is null) return;
            if (!patch.Fields.IsEmpty)
            {
                var validation = await model.Session.Properties.ValidateDraftAsync(edit, patch, _lifetime.Token);
                model.Report(validation);
                if (!validation.Value.HasValue || !validation.Value.Value.IsValid) return;
                commands.Add(BpmnPropertyEditing.CreateAppearanceCommand(guard.DocumentId, guard.Revision,
                    patch.Fields.Select(pair => KeyValuePair.Create(pair.Key, pair.Value.TextValue.Length == 0 ? null : (PropertyValue?)pair.Value))));
            }
            var availability = _availability.Where(p => document.SemanticModel.ModelProfiles.IsAvailable(p.Key) != p.Value)
                .Select(p => new ModelProfileAvailabilityChange(p.Key, p.Value)).ToImmutableArray();
            if (!availability.IsEmpty) commands.Add(new SetModelProfileAvailabilityCommand(guard.DocumentId, guard.Revision, availability));
        }
        var revision = guard.Revision;
        if (commands.Count > 0)
        {
            var command = commands.Count == 1 ? commands[0] : new CompoundDocumentCommand(guard.DocumentId, guard.Revision, commands);
            var result = await model.Session.Commands.ExecuteAsync(command, guard, _lifetime.Token);
            model.Report(result);
            if (!result.Value.HasValue) return;
            revision = result.Value.Value.AfterRevision;
        }
        if (_initialChoices is { } original && _visibility.Any(v => original.Visibility.GetValueOrDefault(v.Key, true) != v.Value))
        {
            if (commands.Count > 0)
            {
                var ready = await model.Session.WaitForIdleAsync(new(guard.AttachmentId, Timeout: TimeSpan.FromSeconds(30),
                    Stages: IdleStages.Session | IdleStages.Runtime | IdleStages.Frame), _lifetime.Token);
                if (ready.Status != OperationStatus.Succeeded)
                { model.Report(ready); model.Status = "Document updated. " + model.Status; return; }
            }
            if (model.View is not { } current || current.Document.AttachmentId != guard.AttachmentId || current.Document.Revision != revision ||
                current.Generation != view.Generation || current.Context != view.Context)
            { model.Status = commands.Count > 0 ? "Document updated. View changed before visibility could be applied." : "View changed. Reopen properties."; return; }
            var result = await model.Session.Presentation.SetProfileVisibilityAsync(original with { Visibility = original.Visibility.SetItems(_visibility) }, current, _lifetime.Token);
            model.Report(result);
            if (!result.Value.HasValue) { if (commands.Count > 0) model.Status = "Document updated. " + model.Status; return; }
        }
        if (ReferenceEquals(model.Draft, draft)) await CloseDraft();
    }
}
