using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.ScopeNavigation;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN82ScopeNavigationArchitectureTests
{
    [Fact]
    public void ScopeNavigationContributionIsSmallTypedAndNotationNeutral()
    {
        Assert.Equal(
            typeof(SemanticTypeId),
            typeof(ScopeNavigationRegistration)
                .GetProperty(nameof(ScopeNavigationRegistration.SemanticTypeId))?.PropertyType);
        Assert.Equal(
            typeof(IScopeNavigationContribution),
            typeof(ScopeNavigationRegistration)
                .GetProperty(nameof(ScopeNavigationRegistration.Contribution))?.PropertyType);
        Assert.Single(typeof(IScopeNavigationContribution).GetMethods(), method =>
            method.Name == nameof(IScopeNavigationContribution.TryResolveTargetScope));
        Assert.Single(typeof(IScopeNavigationContribution).GetMethods(), method =>
            method.Name == nameof(IScopeNavigationContribution.ResolveBreadcrumbLabel));

        var source = ReadProductionFile(
            "Inceptus.DiagramEngine.Contracts",
            "ScopeNavigation",
            "IScopeNavigationContribution.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "ScopeNavigation",
                "ScopeNavigationRegistration.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "ScopeNavigation",
                "ScopeNavigationCatalog.cs");
        Assert.DoesNotContain("Bpmn", source, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SubProcess", source, StringComparison.OrdinalIgnoreCase);
    }





    [Fact]
    public void ActiveScopeAndViewportCacheStayOutOfPersistentSnapshots()
    {
        var persistentSnapshots = string.Concat(
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Documents",
                "DocumentSnapshot.cs"),
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Semantics",
                "SemanticModelSnapshot.cs"),
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Visuals",
                "VisualModelSnapshot.cs"));
        var session = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "EditingSession",
            "EditingSession.cs");

        Assert.DoesNotContain("ActiveScope", persistentSnapshots,
            StringComparison.Ordinal);
        Assert.DoesNotContain("ViewportSnapshot", persistentSnapshots,
            StringComparison.Ordinal);
        Assert.DoesNotContain("inactiveScopeViewports", persistentSnapshots,
            StringComparison.Ordinal);
        Assert.Contains(
            "Dictionary<DocumentScopeId, ScopeViewRuntimeState>",
            session,
            StringComparison.Ordinal);
    }

    private static string ReadProductionFile(
        string project,
        string directory,
        string fileName) =>
        SurfaceArchitectureSource.Read(Path.Combine(RepositoryRoot, "src", project, directory, fileName));

    private static string RepositoryRoot
    {
        get
        {
            var directory = new DirectoryInfo(AppContext.BaseDirectory);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName,
                        "Inceptus.DiagramEngine.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }

            throw new DirectoryNotFoundException("Could not locate the repository root.");
        }
    }
}
