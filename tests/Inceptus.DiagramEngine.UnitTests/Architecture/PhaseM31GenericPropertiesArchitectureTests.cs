using System.Reflection;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseM31GenericPropertiesArchitectureTests
{




    [Fact]
    public void SchemaContractsContainOnlyImmutableDeclarativeData()
    {
        Type[] contractTypes =
        [
            typeof(ElementPropertyFieldId),
            typeof(ElementPropertyFieldDefinition),
            typeof(ElementPropertiesSchema),
            typeof(ElementPropertiesSchemaCatalog),
        ];

        foreach (var contractType in contractTypes)
        {
            Assert.All(
                contractType.GetProperties(BindingFlags.Public | BindingFlags.Instance),
                property =>
                {
                    Assert.Null(property.SetMethod);
                    Assert.False(IsExecutableType(property.PropertyType));
                    Assert.DoesNotContain("Command", property.Name,
                        StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("Callback", property.Name,
                        StringComparison.OrdinalIgnoreCase);
                });
            Assert.All(
                contractType.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                    .SelectMany(static constructor => constructor.GetParameters()),
                parameter => Assert.False(IsExecutableType(parameter.ParameterType)));
        }
    }



    private static bool IsExecutableType(Type type) =>
        typeof(Delegate).IsAssignableFrom(type) ||
        typeof(ICommand).IsAssignableFrom(type) ||
        type.FullName?.Contains("RenderFragment", StringComparison.Ordinal) == true;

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

    private static string Between(string source, string startMarker, string endMarker)
    {
        var start = source.IndexOf(startMarker, StringComparison.Ordinal);
        var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, $"Could not isolate '{startMarker}'.");
        return source[start..end];
    }

    private static string ReadProductionDirectory(
        string project,
        string directory,
        Func<string, bool>? excludedPath = null)
    {
        var path = Path.Combine(RepositoryRoot, "src", project, directory);
        return string.Join(
            Environment.NewLine,
            Directory.EnumerateFiles(path, "*.*", SearchOption.AllDirectories)
                .Where(static path =>
                    path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ||
                    path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase))
                .Where(candidate => excludedPath is null || !excludedPath(candidate))
                .Order(StringComparer.Ordinal)
                .Select(File.ReadAllText));
    }

    private static string ReadProductionFile(
        string project,
        string directory,
        string fileName) =>
        File.ReadAllText(Path.Combine(RepositoryRoot, "src", project, directory, fileName));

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
