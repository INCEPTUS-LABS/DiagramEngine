using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Appearance;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Geometry;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Contracts.Routing;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Bpmn.Properties;

/// <summary>Immutable schemas and native plans shared by every external BPMN properties UI.</summary>
internal sealed class BpmnNativePropertyPolicy : INativePropertyPolicy
{
    private readonly ElementPropertiesSchemaCatalog _schemas;
    internal BpmnNativePropertyPolicy(IEnumerable<ElementPropertiesSchema> schemas) => _schemas = new(schemas);
    private static PropertyField Field(string id, string label, PropertyValueKind kind, PropertyValue? value,
        bool readOnly = false, ImmutableArray<PropertyValue> allowed = default) =>
        new(id, label, kind, value, false, readOnly, readOnly ? "DIAGRAM_PROPERTY_UNAVAILABLE" : null, allowed.IsDefault ? [] : allowed);
    private static NativeActionPlanResult.Rejected Invalid(string message) => new(
        [new("BPMN.PROPERTIES.INVALID", DiagnosticSeverity.Error, DiagnosticPhase.Planning, message)]);
    private static SemanticElementId? Owner(TargetRef target) => target switch
    {
        TargetRef.SemanticElement element => element.Id,
        TargetRef.Relationship relationship => relationship.Id,
        TargetRef.Visual visual => visual.OwnerId,
        TargetRef.SpatialRegion region => region.Id,
        _ => null
    };
    private static bool Resolve(NativeActionContext context, TargetRef target, out SemanticTypeId? type,
        out PropertyMap? properties, out VisualStateSnapshot? visual)
    {
        var id = Owner(target);
        visual = target is TargetRef.Visual v && context.Document.VisualModel.TryGetVisualState(v.Id, out var found) ? found : null;
        type = null; properties = null;
        if (id is null) return false;
        if (context.Document.SemanticModel.TryGetElement(id, out var element) && element is not null) { type = element.TypeId; properties = element.Properties; }
        else if (context.Document.SemanticModel.TryGetRelationship(id, out var relationship) && relationship is not null) { type = relationship.TypeId; properties = relationship.Properties; }
        return type is not null;
    }
    public NativePropertyDefinition? Inspect(NativeActionContext context, PropertyTarget target)
    {
        if (target is PropertyTarget.Document) return DocumentDefinition(context.Document);
        if (target is PropertyTarget.Model { Target: null } model)
            return Profiles.BpmnModelProfiles.Definitions.Any(p => p.Id == model.Profile)
                ? new("bpmn:profile/" + model.Profile.Value, 1,
                    [Field("model:available", "Available", PropertyValueKind.Boolean, PropertyValue.FromBoolean(context.Document.SemanticModel.ModelProfiles.IsAvailable(model.Profile)))],
                    [new("availability", ["model:available"])], []) : null;
        if (target is PropertyTarget.Many many)
        {
            var sheets = many.Targets.Select(t => Inspect(context, new PropertyTarget.Native(t, many.Geometry))).ToArray();
            if (sheets.Length == 0 || sheets.Any(s => s is null)) return null;
            var common = sheets[0]!.Fields.Where(f => sheets.All(s => s!.Fields.Any(other => other.Id == f.Id && other.Kind == f.Kind)))
                .Select(f =>
                {
                    var mixed = sheets.Any(s => s!.Fields.Single(other => other.Id == f.Id).Value != f.Value);
                    return f with { IsMixed = mixed, Value = mixed ? null : f.Value, ReadOnly = true, ReadOnlyReason = "BPMN_MULTI_EDIT_UNSUPPORTED" };
                }).ToImmutableArray();
            return new("bpmn:properties/multiple", 1, common, [], []);
        }
        if (target is not PropertyTarget.Native native || !Resolve(context, native.Target, out var type, out var values, out var visual)) return null;
        var fields = ImmutableArray.CreateBuilder<PropertyField>();
        var groups = ImmutableArray.CreateBuilder<PropertyPatchGroup>();
        if (_schemas.TryGetSchema(type!, out var schema))
            foreach (var field in schema.Fields.Where(f => BpmnPropertyEditing.IsVisibleDataField(type!, f)))
            {
                var kind = field.EditorKind switch
                {
                    ElementPropertyEditorKind.Integer => PropertyValueKind.Integer,
                    ElementPropertyEditorKind.Boolean => PropertyValueKind.Boolean,
                    _ => PropertyValueKind.Text
                };
                var value = values!.GetValueOrDefault(field.SemanticPropertyKey);
                if (value is null && kind == PropertyValueKind.Text && BpmnPropertyEditing.CanEditMissingValue(type!, field)) value = PropertyValue.FromText(string.Empty);
                var allowed = BpmnPropertyEditing.IsParticipantField(type!, field)
                    ? BpmnPropertyEditing.CaptureParticipants(context.Document).Select(p => PropertyValue.FromText(p.Key.Value)).Prepend(PropertyValue.FromText(string.Empty)).ToImmutableArray() : [];
                fields.Add(Field(field.FieldId.Value, field.DisplayName, kind, value,
                    !field.IsEditable || value is null || value.Kind != kind, allowed));
                groups.Add(new(field.FieldId.Value, [field.FieldId.Value]));
            }
        if (visual is not null)
        {
            var connector = context.Document.SemanticModel.TryGetRelationship(visual.SemanticElementId, out _);
            if (connector)
            {
                var route = (context.Document.VisualModel.RoutingScopes?.SelectMany(s => s.Connectors) ?? [])
                    .Concat(context.Document.VisualModel.DocumentRoutingStates.SelectMany(s => s.Connectors)).SingleOrDefault(r => r.VisualStateId == visual.Id);
                fields.Add(Field("visual:routing", "Routing", PropertyValueKind.Text,
                    route is null ? null : PropertyValue.FromText(route.RoutingType.ToString()), route is null,
                    [.. Enum.GetValues<ConnectorRoutingType>().Select(t => PropertyValue.FromText(t.ToString()))]));
                groups.Add(new("routing", ["visual:routing"]));
                var name = schema?.Fields.FirstOrDefault(f => f.SemanticPropertyKey == BpmnSemanticProperties.Name);
                if (name is not null) groups.Add(new("connector-name-routing", [name.FieldId.Value, "visual:routing"]));
            }
            else
            {
                var canEdit = native.Geometry is not null && context.Geometry?.Targets.Any(g => g.Target == native.Target && g.IsVisible && !g.IsClipped) == true &&
                    visual.BoundaryAttachment is null && visual.PlacementMode != VisualPlacementMode.Derived && !BpmnSemanticTypes.IsEvent(type!);
                fields.Add(Field("visual:x", "X", PropertyValueKind.Number, PropertyValue.FromNumber(visual.Position.X), !canEdit));
                fields.Add(Field("visual:y", "Y", PropertyValueKind.Number, PropertyValue.FromNumber(visual.Position.Y), !canEdit));
                fields.Add(Field("visual:width", "Width", PropertyValueKind.Number, PropertyValue.FromNumber(visual.Size.Width), !canEdit));
                fields.Add(Field("visual:height", "Height", PropertyValueKind.Number, PropertyValue.FromNumber(visual.Size.Height), !canEdit));
                groups.Add(new("bounds", ["visual:x", "visual:y", "visual:width", "visual:height"]));
            }
        }
        var types = BpmnElementTypeSwitching.GetSwitchableTypes(type!);
        if (!types.IsEmpty) groups.Add(new("type", [], true));
        return new("bpmn:properties/" + type!.Value, 1, fields.ToImmutable(), groups.ToImmutable(), types,
            schema?.Fields.SingleOrDefault(f => f.SemanticPropertyKey == BpmnSemanticProperties.Name)?.FieldId.Value);
    }
    private static NativePropertyDefinition DocumentDefinition(DocumentSnapshot document)
    {
        var fields = ImmutableArray.CreateBuilder<PropertyField>();
        var appearance = BpmnAppearanceSettings.Resolve(document.Metadata);
        fields.Add(Field(BpmnAppearanceSettings.SchemeKey, "Colour scheme", PropertyValueKind.Text,
            PropertyValue.FromText(appearance.Scheme), !appearance.CanEdit, [.. BpmnAppearanceSettings.Schemes.Select(PropertyValue.FromText)]));
        foreach (var scheme in BpmnAppearanceSettings.Schemes)
            foreach (var family in BpmnAppearanceSettings.Families)
                foreach (var channel in BpmnAppearanceSettings.Channels)
                {
                    var key = BpmnAppearanceSettings.Key(scheme, family, channel);
                    fields.Add(Field(key, scheme + " " + family + " " + channel, PropertyValueKind.Text,
                        document.Metadata.ExtensionProperties.GetValueOrDefault(key) ?? PropertyValue.FromText(string.Empty), !appearance.CanEdit));
                }
        var appearanceIds = fields.Select(f => f.Id).ToImmutableArray();
        fields.Add(Field("publication:code", "Code", PropertyValueKind.Text, PropertyValue.FromText(document.Publication?.Code ?? string.Empty)));
        fields.Add(Field("publication:title", "Title", PropertyValueKind.Text, PropertyValue.FromText(document.Publication?.Title ?? string.Empty)));
        fields.Add(Field("publication:description", "Description", PropertyValueKind.Text, PropertyValue.FromText(document.Publication?.Description ?? string.Empty)));
        return new("bpmn:document-properties", 1, fields.ToImmutable(),
            [new("appearance", appearanceIds), new("publication", ["publication:code", "publication:title", "publication:description"])], []);
    }
    public NativeActionPlanResult Plan(NativeActionContext context, PropertyTarget target, PropertyPatch patch)
    {
        if (patch.Fields.IsEmpty && patch.Type is null) return new NativeActionPlanResult.Ready(new NativeActionPlan.NoChange());
        var document = context.Document;
        if (target is PropertyTarget.Model { Target: null } model && Profiles.BpmnModelProfiles.Definitions.Any(p => p.Id == model.Profile) &&
            patch.Fields.Count == 1 && patch.Fields.TryGetValue("model:available", out var available) && available.Kind == PropertyValueKind.Boolean)
            return Ready(new SetModelProfileAvailabilityCommand(document.DocumentId, document.Revision, [new(model.Profile, available.BooleanValue)]));
        if (target is PropertyTarget.Document)
        {
            if (patch.Fields.Keys.All(k => k.StartsWith("publication:", StringComparison.Ordinal)))
            {
                string Read(string key, string? fallback) => patch.Fields.TryGetValue(key, out var value) ? value.TextValue : fallback ?? string.Empty;
                if (!DocumentPublicationSnapshot.TryCreate(Read("publication:code", document.Publication?.Code), Read("publication:title", document.Publication?.Title),
                    Read("publication:description", document.Publication?.Description), out var publication)) return Invalid("Publication requires a valid code and title.");
                return Ready(new UpdateDocumentPublicationCommand(document.DocumentId, document.Revision, publication));
            }
            return Ready(BpmnPropertyEditing.CreateAppearanceCommand(document.DocumentId, document.Revision,
                patch.Fields.Select(p => KeyValuePair.Create(p.Key, p.Value.TextValue.Length == 0 ? null : p.Value))));
        }
        if (target is not PropertyTarget.Native native || !Resolve(context, native.Target, out var type, out _, out var visual)) return Invalid("The native target is unavailable.");
        var id = Owner(native.Target)!;
        if (patch.Type is not null) return Ready(BpmnPropertyEditing.CreateTypeCommand(document.DocumentId, document.Revision, id, patch.Type));
        var commands = new List<ICommand>();
        if (patch.Fields.ContainsKey("visual:routing"))
        {
            if (visual is null || !Enum.TryParse<ConnectorRoutingType>(patch.Fields["visual:routing"].TextValue, out var routing)) return Invalid("The routing type is invalid.");
            commands.Add(new SetConnectorRoutingTypeCommand(document.DocumentId, document.Revision, visual.Id, routing));
        }
        if (patch.Fields.Keys.Any(k => k is "visual:x" or "visual:y" or "visual:width" or "visual:height"))
        {
            if (visual is null || native.Geometry is null) return Invalid("Bounds editing requires current geometry.");
            double Read(string key, double fallback) => patch.Fields.TryGetValue(key, out var value) ? value.NumberValue : fallback;
            var bounds = new RectD(Read("visual:x", visual.Position.X), Read("visual:y", visual.Position.Y), Read("visual:width", visual.Size.Width), Read("visual:height", visual.Size.Height));
            return Ready(bounds.Size == visual.Size ? new MoveVisualStateCommand(document.DocumentId, document.Revision, visual.Id, bounds.TopLeft, VisualPlacementMode.Pinned) :
                new ResizeVisualStateCommand(document.DocumentId, document.Revision, visual.Id, bounds, VisualPlacementMode.Pinned));
        }
        if (_schemas.TryGetSchema(type!, out var schema))
            foreach (var (key, value) in patch.Fields.Where(p => p.Key != "visual:routing").OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                var field = schema.Fields.SingleOrDefault(f => f.FieldId.Value == key);
                if (field is null) return Invalid("The property field is unknown.");
                var command = BpmnPropertyEditing.CreateCommand(document.DocumentId, document.Revision, id, type!, field, value) ??
                    (field.MutationKind == SemanticPropertyMutationKind.Name ? (ICommand)new UpdateSemanticElementNameCommand(document.DocumentId, document.Revision, id, field.SemanticPropertyKey, value.TextValue) :
                    new UpdateSemanticElementPropertyCommand(document.DocumentId, document.Revision, id, field.SemanticPropertyKey, value));
                commands.Insert(0, command);
            }
        return commands.Count == 0 ? Invalid("The property patch has no supported effect.") :
            Ready(commands.Count == 1 ? commands[0] : new CompoundDocumentCommand(document.DocumentId, document.Revision, commands));
    }
    private static NativeActionPlanResult.Ready Ready(ICommand command) => new(new NativeActionPlan.Command(command));
}
