using System.Text.RegularExpressions;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Geometry;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN41InteractiveViewportPanningArchitectureTests
{
    [Fact]
    public void PanIsOneGenericRuntimeOnlyEditingSessionOperationAndNotACommand()
    {
        var method = typeof(EditingSession).GetMethod(nameof(EditingSession.PanViewportAsync));
        Assert.NotNull(method);
        Assert.Equal(typeof(VectorD), method!.GetParameters()[0].ParameterType);
        Assert.DoesNotContain(method.GetParameters(), parameter =>
            typeof(ICommand).IsAssignableFrom(parameter.ParameterType));

        var viewport = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "EditingSession",
            "EditingSession.Viewport.cs");
        Assert.Contains("current.Pan + canvasTranslation", viewport, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandProcessor", viewport, StringComparison.Ordinal);
        Assert.DoesNotContain("AttachedDocument.Replace", viewport, StringComparison.Ordinal);
        Assert.DoesNotContain("History", viewport, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(DocumentSnapshot), viewport, StringComparison.Ordinal);
    }









    [Fact]
    public void ViewportRemainsOutsidePersistentDocumentContracts()
    {
        var contracts = ReadProductionProject("Inceptus.DiagramEngine.Contracts");
        var persistent = string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(
                    Path.Combine(RepositoryRoot, "src", "Inceptus.DiagramEngine.Contracts"),
                    "*.cs",
                    SearchOption.AllDirectories)
                .Where(path =>
                    path.Contains($"{Path.DirectorySeparatorChar}Documents{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal) ||
                    path.Contains($"{Path.DirectorySeparatorChar}Visuals{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal) ||
                    path.Contains($"{Path.DirectorySeparatorChar}Semantics{Path.DirectorySeparatorChar}",
                        StringComparison.Ordinal))
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText));

        Assert.Contains(nameof(ViewportSnapshot), contracts, StringComparison.Ordinal);
        Assert.DoesNotContain(nameof(ViewportSnapshot), persistent, StringComparison.Ordinal);
        Assert.DoesNotContain("PanViewport", persistent, StringComparison.Ordinal);
    }

    private static string ReadProductionProject(string project) =>
        string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(
                    Path.Combine(RepositoryRoot, "src", project),
                    "*.cs",
                    SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText));

    private static string ReadProductionFile(
        string project,
        string directory,
        string fileName) =>
        SurfaceArchitectureSource.Read(Path.Combine(RepositoryRoot, "src", project, directory, fileName));

    private static string Between(string source, string start, string end)
    {
        var startIndex = source.IndexOf(start, StringComparison.Ordinal);
        var endIndex = source.IndexOf(end, startIndex, StringComparison.Ordinal);
        Assert.True(startIndex >= 0 && endIndex > startIndex);
        return source[startIndex..endIndex];
    }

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
