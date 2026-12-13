namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class EditorStage5ArchitectureTests
{
    [Fact]
    public void DemoCompositionsUsePublicSessionAndCanvasWithoutOldHostOrReflection()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Inceptus.DiagramEngine.sln"))) root = root.Parent;
        Assert.NotNull(root);
        var application = Path.Combine(root.FullName, "src/Inceptus.DiagramEngine.Demo");
        var files = Directory.GetFiles(Path.Combine(application, "Demo"), "Editor*")
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".razor", StringComparison.Ordinal)).ToArray();
        Assert.NotEmpty(files);
        foreach (var file in files)
        {
            var source = File.ReadAllText(file);
            foreach (var forbidden in new[] { "Bpmn.Blazor", "DemoBpmnImportPreparation.RendererConfiguration", "IBpmnDocumentEditor", "InceptusBpmnModeler", "DocumentCanvasHost", "DiagramSessionFactory.Resolve", "System.Reflection", "BindingFlags", "GetField(", "GetProperty(" })
                Assert.DoesNotContain(forbidden, source, StringComparison.Ordinal);
        }
        var editor = File.ReadAllText(Path.Combine(application, "Demo/Editor.razor"));
        Assert.Contains("<DiagramCanvas Session=", editor, StringComparison.Ordinal);
        Assert.Contains("Mode=\"DemoWorkspaceMode.Editable\"", File.ReadAllText(Path.Combine(application, "Pages/Editable.razor")), StringComparison.Ordinal);
        Assert.Contains("Mode=\"DemoWorkspaceMode.ReadOnly\"", File.ReadAllText(Path.Combine(application, "Pages/ReadOnly.razor")), StringComparison.Ordinal);
        Assert.Contains("Mode=\"DemoWorkspaceMode.Simulation\"", File.ReadAllText(Path.Combine(application, "Pages/Simulation.razor")), StringComparison.Ordinal);
        var bridge = File.ReadAllText(Path.Combine(application, "wwwroot/inceptus.documents.js"));
        Assert.DoesNotContain("getElementById", bridge, StringComparison.Ordinal);
        Assert.DoesNotContain("invokeMethodAsync", bridge, StringComparison.Ordinal);
    }
}
