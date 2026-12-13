using Inceptus.DiagramEngine.Contracts.Publishing;
using Inceptus.DiagramEngine.Contracts.Hosting;
using Inceptus.DiagramEngine.Bpmn.Publishing;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Contracts.Documents;
using System.Collections.Immutable;
using Inceptus.DiagramEngine.Bpmn.Semantics;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Properties;
using Inceptus.DiagramEngine.Organizational.Semantics;
using Inceptus.DiagramEngine.Contracts.Presentation;

namespace Inceptus.Bpmn.Integration;

/// <summary>
/// Generates the existing static ZIP from a document and its immutable presentation data.
/// The presentation carries active-scope and visibility choices which are intentionally not
/// persisted in the document. No editor instance, browser or publishing workflow is required.
/// </summary>
internal sealed class BpmnPublicationCompiler
{
    private readonly PublishedProcessPackageBuilder _builder;

    internal BpmnPublicationCompiler(PublishedShellAssets shell) : this(new PublishedProcessPackageBuilder(
        new BpmnPublishedTokenRoleClassifier(), shell, new BpmnPublishedNodeDataMapper()))
    { }

    internal BpmnPublicationCompiler(PublishedProcessPackageBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _builder = builder;
    }

    public BpmnPublishingPackageResult Generate(DocumentSnapshot document, EditingSessionPresentationCapture presentation) =>
        Generate(document, presentation, new BpmnPublishingOptions());

    public BpmnPublishingPackageResult Generate(DocumentSnapshot document, EditingSessionPresentationCapture presentation,
        BpmnPublishingOptions options)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(presentation);
        ArgumentNullException.ThrowIfNull(options);
        if (!document.Equals(presentation.Document))
            throw new ArgumentException("The presentation must describe the exact supplied document.", nameof(presentation));
        PublishedInitialView? initialView = null;
        if (!Enum.IsDefined(options.InitialViewMode))
            return InvalidInitialView("Select a supported initial view mode before publishing.");
        if (options.InitialViewMode == BpmnPublishingInitialViewMode.CurrentEditorView)
        {
            if (options.EditorView is not { } view || view.VisibleRegion.IsEmpty ||
                view.DocumentId != document.DocumentId || view.Revision != document.Revision ||
                presentation.PresentationContext is not ProcessScopePresentationContext process || process.ScopeId != view.ScopeId)
                return InvalidInitialView("Capture a valid current Editor view for this document revision and process scope, then retry publishing.");
            initialView = new(new(view.VisibleRegion.X, view.VisibleRegion.Y, view.VisibleRegion.Width, view.VisibleRegion.Height));
        }
        var containers = options.IncludePools
            ? presentation.ProjectedGraph.Nodes.Where(static node => node.RegionEnvelope is not null &&
                (node.Source.SemanticTypeId == OrganizationalSemanticTypes.Pool || node.Source.SemanticTypeId == BpmnSemanticTypes.Participant))
                .Select(static node => node.Source.SemanticElementId).ToImmutableHashSet()
            : ImmutableHashSet<SemanticElementId>.Empty;
        var result = _builder.Build(presentation, containers, initialView);
        return Enrich(document, result);
    }

    internal BpmnPublishingPackageResult Generate(PresentationCapture capture, bool includePools, PublishedInitialView? initialView)
    {
        var containers = includePools
            ? capture.Data.Graph.Nodes.Where(static node => node.RegionEnvelope is not null &&
                (node.Source.SemanticTypeId == OrganizationalSemanticTypes.Pool || node.Source.SemanticTypeId == BpmnSemanticTypes.Participant))
                .Select(static node => node.Source.SemanticElementId).ToImmutableHashSet()
            : ImmutableHashSet<SemanticElementId>.Empty;
        return Enrich(capture.Document, _builder.Build(capture, containers, initialView));
    }

    private static BpmnPublishingPackageResult Enrich(DocumentSnapshot document, PublishedProcessPackageBuildResult result)
    {
        var diagnostics = result.Diagnostics.Select(diagnostic =>
        {
            if (!diagnostic.Context.TryGetValue("ElementId", out var elementId) ||
                string.IsNullOrWhiteSpace(elementId) ||
                !document.SemanticModel.TryGetElement(new SemanticElementId(elementId), out var element))
                return diagnostic;
            var context = diagnostic.Context.SetItem("ElementId", element!.Id.Value)
                .SetItem("ElementType", element.TypeId.Value);
            if (element.Properties.TryGetValue(BpmnSemanticProperties.Name, out var name) && name.Kind == PropertyValueKind.Text)
                context = context.SetItem("ElementName", name.TextValue);
            return new Diagnostic(diagnostic.Code, diagnostic.Severity, diagnostic.Message, diagnostic.SourceIdentity, context);
        }).ToImmutableArray();
        return new(result.Package, diagnostics);
    }

    private static BpmnPublishingPackageResult InvalidInitialView(string message) =>
        new(null, [new Diagnostic("PUBLISH_INITIAL_VIEW_INVALID", DiagnosticSeverity.Error, message)]);
}

internal sealed record BpmnPublishingPackageResult(PublishedProcessPackage? Package, ImmutableArray<Diagnostic> Diagnostics)
{
    public bool Succeeded => Package is not null;
}
