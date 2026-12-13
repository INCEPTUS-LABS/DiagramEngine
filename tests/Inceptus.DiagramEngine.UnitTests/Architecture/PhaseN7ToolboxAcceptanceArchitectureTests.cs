using System.Reflection;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.EditorState;
using Inceptus.DiagramEngine.Contracts.History;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Toolbox;
using Inceptus.DiagramEngine.Contracts.Visuals;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseN7ToolboxAcceptanceArchitectureTests
{


    [Fact]
    public void SectionExtensionIsOneLevelGenericDataWithOptionalGroupIcons()
    {
        Assert.Equal(
            typeof(ToolboxSectionId),
            typeof(ToolboxSectionDefinition)
                .GetProperty(nameof(ToolboxSectionDefinition.SectionId))!
                .PropertyType);
        Assert.Equal(
            typeof(ToolboxSectionId),
            typeof(ToolboxGroupDefinition)
                .GetProperty(nameof(ToolboxGroupDefinition.SectionId))!
                .PropertyType);
        Assert.Equal(
            typeof(ToolboxIconDescriptor),
            typeof(ToolboxGroupDefinition)
                .GetProperty(nameof(ToolboxGroupDefinition.Icon))!
                .PropertyType);
        Assert.DoesNotContain(
            typeof(ToolboxSectionDefinition).GetProperties(),
            static property => property.PropertyType.IsGenericType ||
                property.PropertyType.IsArray);

        var contracts = ReadProductionFiles(
            "Inceptus.DiagramEngine.Contracts",
            "Toolbox",
            "*.cs");
        Assert.DoesNotContain("Bpmn", contracts, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("RenderFragment", contracts, StringComparison.Ordinal);
    }





    private static MemberInfo[] PublicMembers(Type type) =>
        type.GetMembers(
            BindingFlags.Public | BindingFlags.Instance |
            BindingFlags.Static | BindingFlags.DeclaredOnly);

    private static Type? MemberType(MemberInfo member) => member switch
    {
        PropertyInfo property => property.PropertyType,
        FieldInfo field => field.FieldType,
        MethodInfo method => method.ReturnType,
        EventInfo @event => @event.EventHandlerType,
        _ => null,
    };

    private static string ReadProductionFiles(
        string project,
        string directory,
        string pattern) =>
        string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(
                    Path.Combine(RepositoryRoot, "src", project, directory),
                    pattern,
                    SearchOption.AllDirectories)
                .Where(path => !path.Contains(
                    $"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}",
                    StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText));

    private static string ReadProductionFile(
        string project,
        string directory,
        string fileName) =>
        SurfaceArchitectureSource.Read(Path.Combine(RepositoryRoot, "src", project, directory, fileName));

    private static int Count(string source, string value)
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
