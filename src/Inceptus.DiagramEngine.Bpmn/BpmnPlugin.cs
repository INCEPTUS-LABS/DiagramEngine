using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Bpmn;

public sealed record BpmnPluginOptions;
/// <summary>Frozen native BPMN contributions for the public session composition.</summary>
public static class BpmnPlugin
{
    public static DiagramContributions CreateContributions(BpmnPluginOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var native = BpmnPluginRegistration.N101;
        var eligibility = new Inceptus.DiagramEngine.Organizational.Semantics.OrganizationalElementEligibilityPolicy(Semantics.BpmnSemanticTypes.IsFlowNode);
        var organizational = Inceptus.DiagramEngine.Organizational.OrganizationalPluginRegistration.Create(eligibility,
            Inceptus.DiagramEngine.Organizational.Scene.OrganizationalPoolSceneContributor.CreateRegistration(eligibility, new Appearance.BpmnPoolHeaderPaintProvider()));
        var organizationalActions = new Inceptus.DiagramEngine.Organizational.ContextMenus.OrganizationalNativeActionPolicy();
        return new DiagramContributions(native.CommandHandlers.AddRange(organizational.CommandHandlers), native.CommandValidators.AddRange(organizational.CommandValidators), native.HistoryPolicies.AddRange(organizational.HistoryPolicies),
            new ElementConnectorAnchorPolicyRegistry(native.ConnectorAnchorPolicies), [new DocumentTemplateRegistration(new EmptyBpmnTemplate())], native.ModelValidationRules.AddRange(organizational.ModelValidationRules),
            nativeActions: [new NativeActionRegistration("bpmn:native-actions", 0, new ContextMenus.BpmnNativeActionPolicy(native, organizational)),
                new NativeActionRegistration("organizational:native-actions", 100, organizationalActions)],
            nativeProperties: [new NativePropertyRegistration("bpmn:properties", new Properties.BpmnNativePropertyPolicy(native.PropertiesSchemas.AddRange(organizational.PropertiesSchemas)))],
            toolbox: native.ToolboxContributions, placement: native.ToolboxPlacementRegistrations,
            deletion: native.DiagramDeletionRegistrations.AddRange(organizational.DiagramDeletionRegistrations), navigation: native.ScopeNavigationRegistrations,
            reconnection: native.ConnectorEndpointReconnectionRegistrations, connections: native.AnchorConnectionCreationRegistrations,
            presentationViews: native.PresentationViewProviders, profiles: native.ModelProfileDefinitions, spatialEdits: organizational.SpatialEditPlannerRegistrations,
            profileViews: [new(Inceptus.DiagramEngine.Organizational.Profiles.OrganizationalModelProfile.Id, organizationalActions)],
            pipeline: new(native.ProjectionRules.AddRange(organizational.ProjectionRules), native.LayoutAlgorithms, BpmnAlgorithmIds.DefaultLayout,
                native.RoutingAlgorithms, BpmnAlgorithmIds.DefaultRouting, native.SceneContributors.AddRange(organizational.SceneContributors), organizational.RoutingInputPreparer,
                Visuals.BpmnGridPolicy.Supports));
    }
    private sealed class EmptyBpmnTemplate : INativeDocumentTemplate
    {
        public DocumentTemplateDescriptor Descriptor { get; } = new("bpmn:empty", "Empty BPMN document");
        public DocumentTemplateResult Create(ActionArguments arguments, IDocumentCreationIdentityProvider identities)
        {
            ArgumentNullException.ThrowIfNull(arguments);
            ArgumentNullException.ThrowIfNull(identities);
            if (!arguments.Fields.IsEmpty) return new DocumentTemplateResult.Rejected([]);
            var id = new DocumentId(identities.CreateDocumentScopeId().Value);
            return new DocumentTemplateResult.Created(new DocumentSnapshot(new SemanticModelSnapshot(id, DocumentRevision.Zero),
                new VisualModelSnapshot(id, DocumentRevision.Zero), new DocumentMetadataSnapshot(id, DocumentRevision.Zero)));
        }
    }
}
