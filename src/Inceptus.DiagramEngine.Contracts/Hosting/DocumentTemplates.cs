using System.Collections.Immutable;
using Inceptus.DiagramEngine.Contracts.Creation;
using Inceptus.DiagramEngine.Contracts.Diagnostics;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.Contracts.Hosting;

public sealed record ActionArguments(ImmutableDictionary<string, PropertyValue> Fields)
{
    public static ActionArguments Empty { get; } = new(ImmutableDictionary<string, PropertyValue>.Empty);
}
public interface INativeDocumentTemplate
{
    DocumentTemplateDescriptor Descriptor { get; }
    DocumentTemplateResult Create(ActionArguments arguments, IDocumentCreationIdentityProvider identities);
}
public sealed class DocumentTemplateRegistration
{
    public DocumentTemplateRegistration(INativeDocumentTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(template.Descriptor);
        if (string.IsNullOrWhiteSpace(template.Descriptor.TemplateId) || template.Descriptor.TemplateId.Length > 256)
            throw new ArgumentException("Template identity must contain 1-256 characters.", nameof(template));
        Template = template;
        Descriptor = template.Descriptor;
    }
    public DocumentTemplateDescriptor Descriptor { get; }
    public string TemplateId => Descriptor.TemplateId;
    public INativeDocumentTemplate Template { get; }
}
public abstract record DocumentTemplateResult
{
    private DocumentTemplateResult() { }
    public sealed record Created(DocumentSnapshot Document) : DocumentTemplateResult;
    public sealed record Rejected(ImmutableArray<Diagnostic> Diagnostics) : DocumentTemplateResult;
}
