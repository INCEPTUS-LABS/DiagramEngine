using System.Reflection;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseL4EditorToolbarArchitectureTests
{
    [Fact]
    public void EditingSessionExposesOneTargetedTransientViewportOperationAndNoZoomCommand()
    {
        var method = Assert.Single(
            typeof(EditingSession).GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly),
            static candidate => candidate.Name == nameof(EditingSession.UpdateViewportAsync));

        Assert.Equal(
            typeof(ValueTask<EditingSessionOperationResult>),
            method.ReturnType);
        Assert.Equal(
            [typeof(ViewportSnapshot), typeof(CancellationToken)],
            method.GetParameters().Select(static parameter => parameter.ParameterType));

        var commandTypes = typeof(ICommand).Assembly.GetExportedTypes()
            .Where(type => typeof(ICommand).IsAssignableFrom(type))
            .ToArray();
        Assert.DoesNotContain(commandTypes, static type =>
            type.Name.Contains("Zoom", StringComparison.OrdinalIgnoreCase) ||
            type.Name.Contains("Viewport", StringComparison.OrdinalIgnoreCase));
    }





    [Fact]
    public void ViewportUpdateCopiesOnlyEditorStateAndRunsTheCompatibleScenePath()
    {
        var source = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "EditingSession",
            "EditingSession.Viewport.cs");

        Assert.Contains("CopyEditorStateWithViewport", source, StringComparison.Ordinal);
        Assert.Contains("EditorState.TryUpdate", source, StringComparison.Ordinal);
        Assert.Contains("_artifacts", source, StringComparison.Ordinal);
        Assert.Contains("artifacts.IsCompatibleWith", source, StringComparison.Ordinal);
        Assert.Contains("BeginRun(", source, StringComparison.Ordinal);
        Assert.Contains("source.Selection", source, StringComparison.Ordinal);
        Assert.Contains("source.HoveredObjectId", source, StringComparison.Ordinal);
        Assert.Contains("source.ActiveToolId", source, StringComparison.Ordinal);
        Assert.Contains("source.FocusTargetId", source, StringComparison.Ordinal);
        Assert.Contains("source.TemporaryFeedback", source, StringComparison.Ordinal);
        Assert.Contains("source.ToolState", source, StringComparison.Ordinal);

        string[] forbiddenViewportPath =
        [
            "History.",
            "HistoryManager",
            "HistoryStore",
            "CommandProcessor",
            "ICommand",
            "new MoveVisual",
            "new ResizeVisual",
            "new UpdateConnectionRoute",
            "ProjectionEngine",
            "LayoutEngine",
            "RoutingEngine",
            "RunFullAsync",
            "VisualModel.",
            "SemanticModel.",
            "RenderCurrentAsync",
            "Canvas2DRenderer",
        ];
        Assert.DoesNotContain(forbiddenViewportPath, fragment =>
            source.Contains(fragment, StringComparison.Ordinal));
    }







    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Could not isolate '{startMarker}'.");
        return source[start..end];
    }

    private static string ReadProductionDirectory(string project, string directory)
    {
        var path = Path.Combine(RepositoryRoot, "src", project, directory);
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(path, "*.cs", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText));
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
