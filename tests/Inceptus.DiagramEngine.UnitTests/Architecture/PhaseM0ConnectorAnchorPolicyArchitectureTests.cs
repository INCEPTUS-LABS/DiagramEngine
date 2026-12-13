using Inceptus.DiagramEngine.Contracts.Semantics;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseM0ConnectorAnchorPolicyArchitectureTests
{
    [Fact]
    public void PolicyIsTypeConfigurationAndNotSemanticOrVisualInstanceState()
    {
        Assert.Equal(
            "Inceptus.DiagramEngine.Contracts.Visuals",
            typeof(ElementConnectorAnchorPolicy).Namespace);
        Assert.Equal(
            "Inceptus.DiagramEngine.Contracts.Visuals",
            typeof(IElementConnectorAnchorPolicyProvider).Namespace);
        Assert.DoesNotContain(
            typeof(SemanticElementSnapshot).GetProperties(),
            property => property.PropertyType == typeof(ElementConnectorAnchorPolicy) ||
                property.Name.Contains("AnchorPolicy", StringComparison.Ordinal));
        Assert.DoesNotContain(
            typeof(VisualStateSnapshot).GetProperties(),
            property => property.PropertyType == typeof(ElementConnectorAnchorPolicy) ||
                property.PropertyType == typeof(PredefinedConnectorAnchorDefinition) ||
                property.Name.Contains("AnchorPolicy", StringComparison.Ordinal));
        Assert.Equal(
            typeof(Inceptus.DiagramEngine.Contracts.Primitives.SemanticTypeId),
            typeof(ElementConnectorAnchorPolicyRegistration)
                .GetProperty(nameof(ElementConnectorAnchorPolicyRegistration.ElementTypeId))!
                .PropertyType);
    }

    [Fact]
    public void CommandAndDocumentLayersIndependentlyEvaluateTheRegisteredPolicy()
    {
        var addHandler = ReadProductionFile(
            "Inceptus.DiagramEngine.Runtime",
            "Commands",
            "AddConnectorAnchorCommandHandler.cs");
        var removeHandler = ReadProductionFile(
            "Inceptus.DiagramEngine.Runtime",
            "Commands",
            "RemoveConnectorAnchorCommandHandler.cs");
        var invariant = ReadProductionFile(
            "Inceptus.DiagramEngine.Runtime",
            "Documents",
            "DocumentInvariantValidator.cs");

        Assert.Contains("ElementConnectorAnchorPolicyEvaluator.CanAdd", addHandler,
            StringComparison.Ordinal);
        Assert.Contains("ElementConnectorAnchorPolicyEvaluator.CanRemove", removeHandler,
            StringComparison.Ordinal);
        Assert.Contains("ElementConnectorAnchorResolver.Resolve", invariant,
            StringComparison.Ordinal);
        Assert.Contains("VisualConnectorAnchorPolicyInvalidCode", invariant,
            StringComparison.Ordinal);
    }

    [Fact]
    public void PredefinedDefinitionsRemainTypeLevelAndResolveToStableReferences()
    {
        var definitionProperties = typeof(PredefinedConnectorAnchorDefinition)
            .GetProperties()
            .Select(static property => property.Name)
            .Order(StringComparer.Ordinal);
        var dynamicProperties = typeof(ConnectorAnchor)
            .GetProperties()
            .Select(static property => property.Name)
            .Order(StringComparer.Ordinal);

        Assert.Equal(["Id", "Order", "RoleCapability", "Side"], definitionProperties);
        Assert.Equal(["Id", "NormalizedPosition", "Order", "Role", "Side"], dynamicProperties);
        Assert.DoesNotContain(
            typeof(VisualStateSnapshot).GetProperties(),
            property => property.Name.Contains("Predefined", StringComparison.Ordinal));
        Assert.NotNull(typeof(ConnectorAnchorReferenceIdentity).GetMethod(
            nameof(ConnectorAnchorReferenceIdentity.ForPredefined)));
    }

    [Fact]
    public void FrameworkPolicyContractsContainNoBpmnRendererOrBrowserDependency()
    {
        var policy = ReadProductionFile(
            "Inceptus.DiagramEngine.Contracts",
            "Visuals",
            "ElementConnectorAnchorPolicy.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Visuals",
                "ElementConnectorAnchorPolicyRegistry.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Visuals",
                "ResolvedConnectorAnchor.cs");

        Assert.DoesNotContain("Bpmn", policy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Renderer", policy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("JavaScript", policy, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Canvas", policy, StringComparison.OrdinalIgnoreCase);
    }





    private static string ReadProductionFile(
        string project,
        string directory,
        string fileName) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, "src", project, directory, fileName));

    private static string ReadProductionFiles(
        string project,
        string directory,
        string searchPattern)
    {
        var root = Path.Combine(RepositoryRoot, "src", project, directory);
        return Directory.Exists(root)
            ? string.Concat(
                Directory.GetFiles(root, searchPattern, SearchOption.AllDirectories)
                    .Order(StringComparer.Ordinal)
                    .Select(File.ReadAllText))
            : string.Empty;
    }

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "Inceptus.DiagramEngine.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate the repository root.");
        }
    }
}
