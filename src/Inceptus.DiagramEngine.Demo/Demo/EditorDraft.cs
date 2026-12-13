using System.Collections.Immutable;
using System.Globalization;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.Demo.Demo;

/// <summary>Application-owned text buffers; native schemas and tokens remain engine-issued.</summary>
internal sealed class EditorDraft(PropertySheet sheet, HostInputKind kind = HostInputKind.Properties, SemanticTypeId? originalType = null)
{
    internal PropertySheet Sheet { get; } = sheet;
    internal bool IsLabelEdit => kind == HostInputKind.LabelText;
    internal SemanticTypeId? OriginalType { get; } = originalType;
    internal string? SelectedType { get; set; } = originalType?.Value;
    internal string? OriginalName => Sheet.Fields.FirstOrDefault(f => f.Id == "name")?.Value?.TextValue;
    internal Dictionary<string, string> Values { get; } = sheet.Fields.ToDictionary(f => f.Id, f => Format(f.Value), StringComparer.Ordinal);
    internal string? Error { get; private set; }
    internal PropertyPatch? ElementPatch()
    {
        var changed = Sheet.Fields.Where(f => !f.ReadOnly && Values[f.Id] != Format(f.Value))
            .Select(f => f.Id).ToImmutableArray();
        var type = SelectedType != OriginalType?.Value ? Sheet.AllowedTypes.FirstOrDefault(t => t.Value == SelectedType) : null;
        if (changed.IsEmpty && type is null) return new(ImmutableDictionary<string, PropertyValue>.Empty);
        var group = Sheet.SupportedPatchGroups.FirstOrDefault(g => (type is null || g.AllowsTypeChange) && changed.All(g.FieldIds.Contains));
        if (group is null)
        {
            Error = "These changes must be applied separately. Keep one change and apply it first.";
            return null;
        }
        return Patch(group) is { } patch ? patch with { Type = type } : null;
    }
    internal static string Format(PropertyValue? value) => value?.Kind switch
    {
        PropertyValueKind.Text => value.TextValue,
        PropertyValueKind.Boolean => value.BooleanValue ? "true" : "false",
        PropertyValueKind.Integer => value.IntegerValue.ToString(CultureInfo.InvariantCulture),
        PropertyValueKind.Number => value.NumberValue.ToString("R", CultureInfo.InvariantCulture),
        _ => string.Empty
    };
    internal PropertyPatch? Patch(PropertyPatchGroup group, IReadOnlyDictionary<string, string>? values = null)
    {
        Error = null;
        var fields = ImmutableDictionary.CreateBuilder<string, PropertyValue>(StringComparer.Ordinal);
        foreach (var field in Sheet.Fields.Where(f => group.FieldIds.Contains(f.Id) && !f.ReadOnly))
        {
            var text = (values ?? Values)[field.Id];
            if (text == Format(field.Value)) continue;
            PropertyValue? value = field.Kind switch
            {
                PropertyValueKind.Text => PropertyValue.FromText(text),
                PropertyValueKind.Boolean when bool.TryParse(text, out var b) => PropertyValue.FromBoolean(b),
                PropertyValueKind.Integer when long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) => PropertyValue.FromInteger(i),
                PropertyValueKind.Number when double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) => PropertyValue.FromNumber(n),
                _ => null
            };
            if (value is null) { Error = field.Label + " requires a valid " + field.Kind + "."; return null; }
            fields.Add(field.Id, value);
        }
        return new(fields.ToImmutable());
    }
}
