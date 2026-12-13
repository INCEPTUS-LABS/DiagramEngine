using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseL55ConnectorPropertiesAndLabelArchitectureTests
{


    [Fact]
    public void ConnectorPlacementIsRouteRelativeVisualStateOwnedAndCommandDriven()
    {
        var placement = typeof(ConnectorLabelPlacement);
        var command = typeof(MoveLabelCommand);
        var handler = ReadProductionFile(
            "Inceptus.DiagramEngine.Runtime",
            "Commands",
            "MoveLabelCommandHandler.cs");

        Assert.Equal(typeof(double), placement.GetProperty("PathPosition")!.PropertyType);
        Assert.Equal(
            "Inceptus.DiagramEngine.Contracts.Geometry.VectorD",
            placement.GetProperty("Offset")!.PropertyType.FullName);
        Assert.Null(placement.GetProperty("X"));
        Assert.Null(placement.GetProperty("Y"));
        Assert.Equal(0.5d, ConnectorLabelPlacement.Default.PathPosition);
        Assert.Equal(-12d, ConnectorLabelPlacement.Default.Offset.Y);
        Assert.Equal(CommandCategory.Visual,
            new MoveLabelCommand(
                new("test:l5-5"),
                default,
                new("test:connector"),
                ConnectorLabelPlacement.Default).Category);
        Assert.Contains("existing.Properties", handler, StringComparison.Ordinal);
        Assert.Contains("ConnectorLabelPlacement.UpdateProperties", handler,
            StringComparison.Ordinal);
        Assert.Contains("document.SemanticModel", handler, StringComparison.Ordinal);
        Assert.DoesNotContain("new SemanticRelationshipSnapshot", handler,
            StringComparison.Ordinal);
    }



    [Fact]
    public void LabelDragIsSceneOnlyUntilOneMoveLabelCommandCompletes()
    {
        var interaction = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Interaction",
            "Canvas2DInteractionController.cs");
        var gestures = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Scene",
            "Canvas2DSceneBuilder.Gestures.cs");
        var pointerMove = Between(
            interaction,
            "private async ValueTask<Canvas2DInteractionResult> ExecuteNormalizedPointerMoveAsync(",
            "private async ValueTask<Canvas2DInteractionResult> ExecutePendingPointerMoveUnderGateAsync(");
        var pointerRelease = Between(
            interaction,
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointerReleasedAsync(",
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointerCancelledAsync(");

        Assert.Contains("PersistentGestureKind.LabelMove", interaction,
            StringComparison.Ordinal);
        Assert.Contains("Canvas2DConnectorPathGeometry.FindNearest", interaction,
            StringComparison.Ordinal);
        Assert.Contains("ApplyEditorStateAsync", pointerMove, StringComparison.Ordinal);
        Assert.DoesNotContain("MoveLabelCommand", pointerMove, StringComparison.Ordinal);
        Assert.Contains("new MoveLabelCommand(", pointerRelease, StringComparison.Ordinal);
        Assert.Contains("CompletePersistentGestureAsync", pointerRelease,
            StringComparison.Ordinal);
        Assert.Contains("ComposeConnectorLabelGesturePreview", gestures,
            StringComparison.Ordinal);
        Assert.DoesNotContain("CommandProcessor", gestures, StringComparison.Ordinal);
        Assert.DoesNotContain("Routing", Between(
            gestures,
            "private static bool ComposeConnectorLabelGesturePreview(",
            "private static IEnumerable<KeyValuePair<string, PropertyValue>> CreateRouteProperties("),
            StringComparison.Ordinal);
    }



    [Fact]
    public void PhaseAddsNoBpmnSerializationDocumentationOrDependencyChanges()
    {
        var phaseSources = ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Visuals",
                "ConnectorLabelPlacement.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Contracts",
                "Commands",
                "MoveLabelCommand.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Canvas2D",
                "Scene",
                "Canvas2DConnectorPathGeometry.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Canvas2D",
                "Scene",
                "Canvas2DConnectorLabelLayoutConfiguration.cs");

        Assert.DoesNotContain("Bpmn", phaseSources, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Json", phaseSources, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Serialize", phaseSources, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            ChangedPaths().Where(static path =>
                !path.StartsWith("docs/", StringComparison.OrdinalIgnoreCase)),
            static path =>
                path.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) &&
                    !ApprovedOrganizationalProjectChanges.IsApproved(path) &&
                    !ApprovedN104Changes.IsApprovedProjectPath(path) &&
                    !ApprovedP11PackageFoundationChanges.IsApprovedProjectPath(path) &&
                    // A3.2 embeds its XML compatibility profile and XSD in the existing integration package.
                    !string.Equals(path, "src/Inceptus.Bpmn.Integration/Inceptus.Bpmn.Integration.csproj", StringComparison.OrdinalIgnoreCase) &&
                    !ApprovedP12ReusableBpmnBlazorChanges.IsApprovedProjectPath(path) ||
                path.EndsWith("packages.lock.json", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("Serialization", StringComparison.OrdinalIgnoreCase) &&
                    !ApprovedN102Changes.IsApprovedSerializationPath(path));
    }

    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Could not isolate '{startMarker}'.");
        return source[start..end];
    }

    private static int CountOccurrences(string source, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = source.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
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

    private static string[] ChangedPaths() =>
        RunGit("status --short")
            .Split(
                ['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries)
            .Where(static line => !ApprovedLocalInvestigationSeparation.IsIndexOnlyRemoval(line))
            .Select(static line => line.Length > 3
                ? line[3..].Trim().Replace('\\', '/')
                : line.Trim())
            .ToArray();

    private static string RunGit(string arguments)
    {
        using var process = new System.Diagnostics.Process
        {
            StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = "git",
                Arguments = arguments,
                WorkingDirectory = RepositoryRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            },
        };
        process.Start();
        var output = process.StandardOutput.ReadToEnd();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == 0, error);
        return output;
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
