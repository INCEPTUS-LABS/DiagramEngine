namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN51IssuesPresentationArchitectureTests
{


    [Fact]
    public void IssuesAreApplicationOwnedAndBoundToTheValidatedDocument()
    {
        var component = ReadProductionFile("Inceptus.DiagramEngine.Demo", "Demo", "Editor.razor");
        Assert.Contains("@if (_validation is { } validation)", component, StringComparison.Ordinal);
        Assert.Contains("SameDocument(validation.Guard, model.Document)", component, StringComparison.Ordinal);
        Assert.Contains("@issue.Message", component, StringComparison.Ordinal);
        Assert.DoesNotContain("MarkupString", component, StringComparison.Ordinal);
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
