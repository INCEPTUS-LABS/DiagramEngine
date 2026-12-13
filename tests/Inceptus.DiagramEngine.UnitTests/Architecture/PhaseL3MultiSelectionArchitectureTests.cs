using System.Collections.Immutable;
using System.Reflection;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Canvas2D.Interaction;
using Inceptus.DiagramEngine.Canvas2D.Rendering;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Runtime.Commands;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseL3MultiSelectionArchitectureTests
{
    [Fact]
    public void SelectionHasOneImmutableVisualStateIdentitySourceAndRemainsTransient()
    {
        var selection = Assert.Single(typeof(EditorStateSnapshot).GetProperties(),
            static property => property.Name == nameof(EditorStateSnapshot.Selection));
        Assert.Equal(typeof(ImmutableArray<VisualStateId>), selection.PropertyType);

        var documentContracts = ReadProductionDirectory("Inceptus.DiagramEngine.Contracts", "Documents") +
            ReadProductionDirectory("Inceptus.DiagramEngine.Contracts", "Semantics") +
            ReadProductionDirectory("Inceptus.DiagramEngine.Contracts", "Visuals") +
            ReadProductionDirectory("Inceptus.DiagramEngine.Contracts", "Metadata");
        Assert.DoesNotContain("EditorStateSnapshot", documentContracts, StringComparison.Ordinal);
        Assert.DoesNotContain("Selection", documentContracts, StringComparison.Ordinal);

        var editorStateSource = ReadProductionFile(
            "Inceptus.DiagramEngine.Contracts",
            "EditorState",
            "EditorStateSnapshot.cs");
        Assert.Contains("ImmutableArray<VisualStateId>", editorStateSource, StringComparison.Ordinal);
        Assert.Contains("duplicate", editorStateSource, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(
            "ImmutableArray<SceneObjectId> Selection",
            editorStateSource,
            StringComparison.Ordinal);
    }





    [Fact]
    public void GroupPreviewIsCommandFreeAndCompletionUsesOneTopLevelSessionOperation()
    {
        var source = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Interaction",
            "Canvas2DInteractionController.cs");
        var moveBody = Between(
            source,
            "private async ValueTask<Canvas2DInteractionResult> ExecuteNormalizedPointerMoveAsync(",
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointerReleasedAsync(");
        var releaseBody = Between(
            source,
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointerReleasedAsync(",
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointerCancelledAsync(");

        Assert.DoesNotContain("MoveVisualStatesCommand", moveBody, StringComparison.Ordinal);
        Assert.DoesNotContain("History.ExecuteAsync", moveBody, StringComparison.Ordinal);
        Assert.DoesNotContain("CommandProcessor", moveBody, StringComparison.Ordinal);
        Assert.Contains("ApplyEditorStateAsync(", moveBody, StringComparison.Ordinal);
        Assert.Equal(1, Count(releaseBody, "new MoveVisualStatesCommand("));
        Assert.Equal(1, Count(releaseBody, "CompletePersistentGestureAsync("));
        Assert.DoesNotContain("new CommandProcessor(", source, StringComparison.Ordinal);

        var controllerFields = typeof(Canvas2DInteractionController).GetFields(
            BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly);
        Assert.Single(controllerFields, field => field.FieldType == typeof(EditingSession));
        Assert.DoesNotContain(controllerFields, field => field.FieldType == typeof(CommandProcessor));
    }

    [Fact]
    public void CtrlClickAndHoverCursorAreTransientInteractionOnly()
    {
        var source = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Interaction",
            "Canvas2DInteractionController.cs");
        var clickBody = Between(
            source,
            "private async ValueTask<Canvas2DInteractionResult> CompletePendingPointerClickUnderGateAsync(",
            "private static bool ShouldActivatePendingMove(");
        var hoverBody = Between(
            source,
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointInteractionUnderGateAsync(",
            "private async ValueTask<Canvas2DInteractionResult> ExecutePointerLeaveAsync(");

        Assert.Contains("WithToggledSelection(", clickBody, StringComparison.Ordinal);
        Assert.Contains("WithPlainSelection(", clickBody, StringComparison.Ordinal);
        Assert.Contains("CssCursor(", clickBody, StringComparison.Ordinal);
        foreach (var body in new[] { clickBody, hoverBody })
        {
            Assert.DoesNotContain("new Move", body, StringComparison.Ordinal);
            Assert.DoesNotContain("ExecuteAsync(", body, StringComparison.Ordinal);
            Assert.DoesNotContain("History", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Projection", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Layout", body, StringComparison.Ordinal);
            Assert.DoesNotContain("Routing", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AtomicMultiMoveCommandUsesPersistentVisualIdentityAndNoCanvasState()
    {
        var command = typeof(MoveVisualStatesCommand);
        Assert.True(typeof(ICommand).IsAssignableFrom(command));
        Assert.Equal(
            typeof(ImmutableArray<VisualStateMove>),
            command.GetProperty(nameof(MoveVisualStatesCommand.Moves))?.PropertyType);
        Assert.Equal(
            typeof(VisualStateId),
            typeof(VisualStateMove).GetProperty(nameof(VisualStateMove.VisualStateId))?.PropertyType);

        var signatureTypes = GetPublicSignatureTypes(command)
            .Concat(GetPublicSignatureTypes(typeof(VisualStateMove)))
            .Distinct()
            .ToArray();
        Assert.DoesNotContain(typeof(SceneObjectId), signatureTypes);
        Assert.DoesNotContain(signatureTypes, type =>
            type.Namespace?.StartsWith("Inceptus.DiagramEngine.Canvas2D", StringComparison.Ordinal) == true ||
            type.Namespace?.StartsWith("Inceptus.DiagramEngine.Contracts.EditorState", StringComparison.Ordinal) == true ||
            type.Namespace?.StartsWith("Microsoft.JSInterop", StringComparison.Ordinal) == true);
    }

    [Fact]
    public void SceneOwnsSelectionFeedbackAndRendererHasNoMultiSelectionMeaning()
    {
        var sceneSource = ReadProductionFile(
            "Inceptus.DiagramEngine.Canvas2D",
            "Scene",
            "Canvas2DSceneBuilder.Composition.cs") +
            ReadProductionFile(
                "Inceptus.DiagramEngine.Canvas2D",
                "Scene",
                "Canvas2DSceneBuilder.Gestures.cs");
        var rendererSource = ReadProductionDirectory(
            "Inceptus.DiagramEngine.Canvas2D",
            "Rendering");
        var rendererMethods = typeof(Canvas2DRenderer).GetMethods(
                BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(static method => !method.IsSpecialName)
            .Select(static method => method.Name)
            .ToArray();

        Assert.Contains("editorState.Selection", sceneSource, StringComparison.Ordinal);
        Assert.Contains("selection", sceneSource, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(rendererMethods, name =>
            name.Contains("Selection", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("MultiMove", StringComparison.OrdinalIgnoreCase));
        string[] forbiddenRendererMeaning =
        [
            "MoveVisualStatesCommand",
            "EditorStateSnapshot",
            "multi-selection",
            "grabbing",
            "CssCursor",
        ];
        Assert.DoesNotContain(forbiddenRendererMeaning, fragment =>
            rendererSource.Contains(fragment, StringComparison.OrdinalIgnoreCase));
    }



    private static IEnumerable<Type> GetPublicSignatureTypes(Type type)
    {
        yield return type;
        foreach (var constructor in type.GetConstructors(BindingFlags.Public | BindingFlags.Instance))
        {
            foreach (var parameter in constructor.GetParameters())
            {
                foreach (var expanded in ExpandType(parameter.ParameterType))
                {
                    yield return expanded;
                }
            }
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            foreach (var expanded in ExpandType(property.PropertyType))
            {
                yield return expanded;
            }
        }
    }

    private static IEnumerable<Type> ExpandType(Type type)
    {
        yield return type;
        foreach (var argument in type.GetGenericArguments())
        {
            foreach (var expanded in ExpandType(argument))
            {
                yield return expanded;
            }
        }
    }

    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Could not isolate '{startMarker}'.");
        return source[start..end];
    }

    private static int Count(string source, string value)
    {
        var count = 0;
        var start = 0;
        while ((start = source.IndexOf(value, start, StringComparison.Ordinal)) >= 0)
        {
            count++;
            start += value.Length;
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
