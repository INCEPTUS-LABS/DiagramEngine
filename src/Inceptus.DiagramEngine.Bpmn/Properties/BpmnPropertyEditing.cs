using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Bpmn.Commands;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Organizational.Semantics;

namespace Inceptus.DiagramEngine.Bpmn.Properties;

/// <summary>
/// Native BPMN policy for concrete type switching and optional properties.
/// The generic property command retains its replacement-only contract.
/// </summary>
public static class BpmnPropertyEditing
{
    public const string AppearanceInvalidDiagnosticCode = "BPMN.APPEARANCE.INVALID";

    public static ICommand CreateAppearanceCommand(DocumentId documentId, DocumentRevision revision,
        IEnumerable<KeyValuePair<string, PropertyValue?>> changes) =>
        new SetBpmnDocumentAppearanceCommand(documentId, revision, changes);

    public static bool SupportsConnectorActions(DocumentSnapshot document, SemanticElementId semanticId) =>
        document.SemanticModel.Relationships.Any(flow => flow.Id == semanticId &&
            (flow.TypeId == BpmnSemanticTypes.SequenceFlow || flow.TypeId == BpmnSemanticTypes.MessageFlow));

    public static ImmutableArray<KeyValuePair<SemanticElementId, string>> CaptureParticipants(DocumentSnapshot document) =>
        [.. document.SemanticModel.Elements.Where(element => element.TypeId == BpmnSemanticTypes.Participant)
            .Select(element => KeyValuePair.Create(element.Id,
                element.Properties.TryGetValue(BpmnSemanticProperties.Name, out var name) && name.Kind == PropertyValueKind.Text
                    ? name.TextValue : string.Empty))
            .OrderBy(option => option.Value, StringComparer.Ordinal).ThenBy(option => option.Key.Value, StringComparer.Ordinal)];

    public static ICommand CreateTypeCommand(
        DocumentId documentId, DocumentRevision revision, SemanticElementId semanticId, SemanticTypeId targetType) =>
        new ChangeBpmnElementTypeCommand(documentId, revision,
            semanticId, targetType);

    public static bool CanEditMissingValue(
        SemanticTypeId typeId, ElementPropertyFieldDefinition field) =>
        (typeId == BpmnSemanticTypes.SequenceFlow || typeId == BpmnSemanticTypes.MessageFlow || SupportsEventName(typeId)) &&
        field.SemanticPropertyKey == BpmnSemanticProperties.Name || IsParticipantField(typeId, field) ||
        IsDescriptionField(typeId, field);

    public static bool SupportsEventName(SemanticTypeId typeId) =>
        BpmnSemanticTypes.IsEvent(typeId);

    public static bool IsVisibleDataField(SemanticTypeId typeId, ElementPropertyFieldDefinition field) =>
        !BpmnSemanticTypes.IsEvent(typeId) || field.SemanticPropertyKey == BpmnSemanticProperties.Name;

    private static bool IsDescriptionField(SemanticTypeId typeId, ElementPropertyFieldDefinition field) =>
        (BpmnActivitySemanticTypes.IsActivity(typeId) || BpmnGatewaySemanticTypes.IsGateway(typeId)) &&
        field.SemanticPropertyKey == BpmnSemanticProperties.Description;

    public static bool IsParticipantField(SemanticTypeId typeId, ElementPropertyFieldDefinition field) =>
        typeId == OrganizationalSemanticTypes.Pool && field.SemanticPropertyKey == OrganizationalSemanticProperties.ParticipantId;

    public static ICommand? CreateCommand(
        DocumentId documentId, DocumentRevision revision, SemanticElementId semanticId, SemanticTypeId typeId,
        ElementPropertyFieldDefinition field,
        PropertyValue value)
    {
        if (IsDescriptionField(typeId, field))
            return new UpdateBpmnElementDescriptionCommand(documentId, revision, semanticId,
                value.TextValue);
        if (IsParticipantField(typeId, field))
            return new SetBpmnPoolParticipantCommand(documentId, revision, semanticId,
                string.IsNullOrWhiteSpace(value.TextValue) ? null : new SemanticElementId(value.TextValue));
        if (!CanEditMissingValue(typeId, field)) return null;

        if (SupportsEventName(typeId))
            return new UpdateBpmnEventNameCommand(documentId, revision, semanticId,
                string.IsNullOrWhiteSpace(value.TextValue) ? null : value.TextValue);

        var name = value.TextValue.Length == 0 ? null : value.TextValue;
        return typeId == BpmnSemanticTypes.MessageFlow
            ? new UpdateBpmnMessageFlowNameCommand(documentId, revision, semanticId, name)
            : new UpdateBpmnSequenceFlowNameCommand(documentId, revision, semanticId, name);
    }
}
