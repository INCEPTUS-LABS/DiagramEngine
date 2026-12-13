using Inceptus.DiagramEngine.Bpmn;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Contracts.Metadata;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.Demo.Demo;

// Host-supplied native templates exercise public composition without live engine access.
internal static partial class CanvasSurfaceTemplates
{
    internal static DiagramContributions Contributions()
    {
        var c = BpmnPlugin.CreateContributions(new());
        return new(c.CommandHandlers, c.CommandValidators, c.HistoryPolicies, c.AnchorPolicies,
            c.DocumentTemplates.Add(new(new Sample(12))).Add(new(new Sample(1000))).Add(new(new Representative())), c.ModelValidation.Rules,
            c.NativeActions, c.NativeProperties, [new(c.Toolbox.Groups, c.Toolbox.Items, c.Toolbox.Sections, c.Toolbox.ConnectionItems)], c.Placement.Registrations,
            c.Deletion.Registrations, c.Navigation.Registrations, c.Reconnection.Registrations,
            c.Connections.Registrations, c.PresentationViews, c.Profiles.Definitions, c.SpatialEdits.Registrations,
            c.ProfileViews, c.Pipeline);
    }
    private sealed class Sample(int count) : INativeDocumentTemplate
    {
        public DocumentTemplateDescriptor Descriptor { get; } = new("sample:" + count, count + " tasks");
        public DocumentTemplateResult Create(ActionArguments arguments, IDocumentCreationIdentityProvider identities)
        {
            if (!arguments.Fields.IsEmpty) return new DocumentTemplateResult.Rejected([]);
            var id = new DocumentId(identities.CreateDocumentScopeId().Value);
            var pairs = Enumerable.Range(0, count).Select(i => (Index: i, Identity: identities.CreateIdentity())).ToArray();
            return new DocumentTemplateResult.Created(new(new SemanticModelSnapshot(id, DocumentRevision.Zero,
                pairs.Select(p => BpmnSemanticFactory.CreateTask(p.Identity.SemanticElementId, "T" + p.Index, "Task " + (p.Index + 1), p.Index))),
                new VisualModelSnapshot(id, DocumentRevision.Zero, pairs.Select(p => new VisualStateSnapshot(
                    p.Identity.VisualStateId, p.Identity.SemanticElementId, new(40 + p.Index % 10 * 180, 40 + p.Index / 10 * 120),
                    new(140, 80), VisualPlacementMode.Pinned))), new DocumentMetadataSnapshot(id, DocumentRevision.Zero)));
        }
    }
}
