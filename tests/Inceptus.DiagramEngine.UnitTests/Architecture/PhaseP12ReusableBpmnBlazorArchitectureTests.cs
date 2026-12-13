using System.Reflection;
using System.Xml.Linq;
using Inceptus.DiagramEngine.Runtime.Documents;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseP12ReusableBpmnBlazorArchitectureTests
{
    private static readonly string RepositoryRoot = LocateRepositoryRoot();

    [Fact]
    public void SourceHostDeclaresAnAvailableIconInsteadOfRequestingMissingFavicon()
    {
        var webRoot = Path.Combine(RepositoryRoot, "src", "Inceptus.DiagramEngine.Demo", "wwwroot");
        var page = XDocument.Load(Path.Combine(webRoot, "index.html"));
        var icons = page.Descendants("link").Where(link =>
            ((string?)link.Attribute("rel"))?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Contains("icon", StringComparer.OrdinalIgnoreCase) == true).ToArray();
        Assert.NotEmpty(icons);
        foreach (var icon in icons)
        {
            var href = (string?)icon.Attribute("href");
            Assert.False(string.IsNullOrWhiteSpace(href));
            if (href.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                Assert.Contains(",", href, StringComparison.Ordinal);
            else
                Assert.True(File.Exists(Path.Combine(webRoot, href)), $"Missing source-host icon: {href}");
        }
    }

    [Fact]
    public void SourceHostStartsWithInvariantDataCultureAndValidatedOptInUICulture()
    {
        var hostRoot = Path.Combine(RepositoryRoot, "src", "Inceptus.DiagramEngine.Demo");
        var program = SurfaceArchitectureSource.Read(Path.Combine(hostRoot, "Program.cs"));
        var runIndex = program.IndexOf("await host.RunAsync();", StringComparison.Ordinal);
        Assert.True(runIndex >= 0);
        string[] cultureStatements =
        [
            "var uiCulture = DemoUiCulture.Resolve(host.Services.GetRequiredService<NavigationManager>().Uri);",
            "CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;",
            "CultureInfo.DefaultThreadCurrentUICulture = uiCulture;",
            "CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;",
            "CultureInfo.CurrentUICulture = uiCulture;",
        ];
        var previousIndex = -1;
        foreach (var statement in cultureStatements)
        {
            var index = program.IndexOf(statement, StringComparison.Ordinal);
            Assert.True(index > previousIndex && index < runIndex,
                $"Source-host culture must be established before rendering the application: {statement}");
            previousIndex = index;
        }

        Assert.Equal("en", Inceptus.DiagramEngine.Demo.Demo.DemoUiCulture.Resolve("https://demo.invalid/").Name);
        var project = XDocument.Load(Path.Combine(hostRoot, "Inceptus.DiagramEngine.Demo.csproj"));
        Assert.Equal("true", Assert.Single(project.Descendants("BlazorWebAssemblyLoadAllGlobalizationData")).Value);

        Assert.Contains("<html lang=\"en\">", SurfaceArchitectureSource.Read(Path.Combine(hostRoot, "wwwroot", "index.html")),
            StringComparison.Ordinal);
    }





    [Fact]
    public void ProjectsIntroduceNoManualStaticAssetCopyTarget()
    {
        var projectFiles = Directory.GetFiles(
            RepositoryRoot,
            "*.csproj",
            SearchOption.AllDirectories);

        foreach (var projectFile in projectFiles)
        {
            var project = XDocument.Load(projectFile);
            Assert.DoesNotContain(project.Descendants(), element =>
                (element.Name.LocalName is "Target" or "Copy") &&
                (((string?)element.Attribute("Name"))?.Contains(
                     "asset",
                     StringComparison.OrdinalIgnoreCase) == true ||
                 ((string?)element.Attribute("SourceFiles"))?.Contains(
                     "wwwroot",
                     StringComparison.OrdinalIgnoreCase) == true));
        }
    }





    private static string LocateRepositoryRoot()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Inceptus.DiagramEngine.sln")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate the repository root.");
    }
}
