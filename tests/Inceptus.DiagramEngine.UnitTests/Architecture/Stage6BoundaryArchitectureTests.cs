using Inceptus.Bpmn.Integration;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Export;
using Inceptus.DiagramEngine.Canvas2D.Publishing;
using Inceptus.DiagramEngine.Contracts.Hosting;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class Stage6BoundaryArchitectureTests
{
    [Fact]
    public void PublicArtifactsRequireIssuedCoherentCaptures()
    {
        Assert.Empty(typeof(PresentationCapture).GetConstructors());
        Assert.Empty(typeof(DecorationGuard).GetConstructors());
        Assert.False(typeof(EditingSessionPresentationCapture).IsPublic);
        Assert.False(typeof(Canvas2DGraphicalExporter).IsPublic);
        Assert.False(typeof(BpmnPublicationCompiler).IsPublic);
        Assert.Null(typeof(EditingSession).GetMethod("CapturePresentationAsync"));
        Assert.Null(typeof(EditingSession).GetMethod("ReplaceDecorationsAsync"));
        Assert.Equal(typeof(PresentationCapture), Assert.Single(typeof(IDiagramGraphicalExporter).GetMethods()).GetParameters()[0].ParameterType);
        Assert.Equal(typeof(PresentationCapture), Assert.Single(typeof(IBpmnPublishingService).GetMethods()).GetParameters()[0].ParameterType);
        Assert.All(typeof(PublishedProcessPackageBuilder).GetMethods().Where(m => m.Name == "Build"),
            method => Assert.Equal(typeof(PresentationCapture), method.GetParameters()[0].ParameterType));
    }

    [Fact]
    public void PublishedRuntimeCannotDiscoverOrOwnApplicationControls()
    {
        var root = Root();
        var runtime = File.ReadAllText(Path.Combine(root, "src/Inceptus.DiagramEngine.Canvas2D/Publishing/Assets/inceptus.publish.js"));
        foreach (var forbidden in new[] { "getElementById", "querySelector", "createElement", "innerHTML", "start-process", "viewer-status" })
            Assert.DoesNotContain(forbidden, runtime, StringComparison.Ordinal);
        Assert.Contains("globalThis.InceptusPublishedProcess = Object.freeze({ mount })", runtime, StringComparison.Ordinal);
        var shell = File.ReadAllText(Path.Combine(root, "src/Inceptus.DiagramEngine.Demo/Publishing/published-shell.js"));
        Assert.Contains("InceptusPublishedProcess.mount({ canvas, process:", shell, StringComparison.Ordinal);
        Assert.Contains("surface.subscribe(present)", shell, StringComparison.Ordinal);
        Assert.Contains("surface.dispose()", shell, StringComparison.Ordinal);
        Assert.DoesNotContain("new PublishedTokenRuntime", shell, StringComparison.Ordinal);
    }

    [Fact]
    public void CanvasRclContainsNoApplicationControlsOrRetiredProjectReference()
    {
        var root = Root();
        var source = Path.Combine(root, "src/Inceptus.DiagramEngine.Blazor");
        var components = Directory.GetFiles(source, "*.razor", SearchOption.AllDirectories)
            .Where(p => !p.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            .Select(File.ReadAllText);
        foreach (var component in components)
            foreach (var forbidden in new[] { "<button", "<input", "<select", "<dialog", "<menu", "ToolboxPanel", "DocumentCanvasHost" })
                Assert.DoesNotContain(forbidden, component, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(root, "src/Inceptus.DiagramEngine.Bpmn.Blazor/Inceptus.DiagramEngine.Bpmn.Blazor.csproj")));
        var project = File.ReadAllText(Path.Combine(source, "Inceptus.DiagramEngine.Blazor.csproj"));
        Assert.DoesNotContain("Bpmn.Blazor", project, StringComparison.Ordinal);
        Assert.Contains("<IsPackable>true</IsPackable>", project, StringComparison.Ordinal);
        Assert.Contains("<PackageId>Inceptus.DiagramEngine.Blazor</PackageId>", project, StringComparison.Ordinal);
    }

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Inceptus.DiagramEngine.sln"))) return directory.FullName;
            directory = directory.Parent;
        }
        throw new DirectoryNotFoundException();
    }
}
