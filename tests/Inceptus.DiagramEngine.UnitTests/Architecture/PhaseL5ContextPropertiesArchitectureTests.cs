using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Inceptus.DiagramEngine.Canvas2D.EditingSession;
using Inceptus.DiagramEngine.Contracts.Commands;
using Inceptus.DiagramEngine.Contracts.Documents;
using Inceptus.DiagramEngine.Contracts.Primitives;
using Inceptus.DiagramEngine.Contracts.Properties;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed class PhaseL5ContextPropertiesArchitectureTests
{
    private const string LaunchSettingsPath = "src/Inceptus.DiagramEngine.Demo/Properties/launchSettings.json";
    private const string LaunchSettingsFixture = """
        {"profiles":{"Inceptus.DiagramEngine.Demo":{"commandName":"Project","launchBrowser":true,
        "environmentVariables":{"ASPNETCORE_ENVIRONMENT":"Development"},
        "applicationUrl":"https://localhost:50730;http://localhost:50731"}}}
        """;













    [Fact]
    public void TypedSemanticPropertyCommandHasOnlyImmutableSemanticDescriptionData()
    {
        var type = typeof(UpdateSemanticElementPropertyCommand);
        var expected = new Dictionary<string, Type>(StringComparer.Ordinal)
        {
            [nameof(UpdateSemanticElementPropertyCommand.TypeId)] = typeof(CommandTypeId),
            [nameof(UpdateSemanticElementPropertyCommand.TargetDocumentId)] = typeof(DocumentId),
            [nameof(UpdateSemanticElementPropertyCommand.ExpectedRevision)] =
                typeof(DocumentRevision),
            [nameof(UpdateSemanticElementPropertyCommand.Category)] = typeof(CommandCategory),
            [nameof(UpdateSemanticElementPropertyCommand.AffectedComponents)] =
                typeof(AuthoritativeDocumentComponent),
            [nameof(UpdateSemanticElementPropertyCommand.TargetSemanticElementId)] =
                typeof(SemanticElementId),
            [nameof(UpdateSemanticElementPropertyCommand.PropertyKey)] = typeof(string),
            [nameof(UpdateSemanticElementPropertyCommand.TargetValue)] = typeof(PropertyValue),
        };
        var properties = type.GetProperties(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);

        Assert.True(type.IsSealed);
        Assert.Contains(typeof(ICommand), type.GetInterfaces());
        Assert.Equal(
            expected.OrderBy(static pair => pair.Key, StringComparer.Ordinal),
            properties.ToDictionary(
                    static property => property.Name,
                    static property => property.PropertyType,
                    StringComparer.Ordinal)
                .OrderBy(static pair => pair.Key, StringComparer.Ordinal));
        Assert.All(properties, static property => Assert.Null(property.SetMethod));
        Assert.Equal(
            [
                typeof(DocumentId),
                typeof(DocumentRevision),
                typeof(SemanticElementId),
                typeof(string),
                typeof(PropertyValue),
            ],
            Assert.Single(type.GetConstructors()).GetParameters()
                .Select(static parameter => parameter.ParameterType));
        var command = new UpdateSemanticElementPropertyCommand(
            new DocumentId("test:l5-3"),
            DocumentRevision.Zero,
            new SemanticElementId("test:element"),
            "test:property",
            PropertyValue.FromInteger(7));
        Assert.Equal(CommandCategory.Semantic, command.Category);
        Assert.Equal(
            AuthoritativeDocumentComponent.SemanticModel,
            command.AffectedComponents);
    }



    [Fact]
    public void SceneRendererAndPersistentModelsContainNoPropertiesUiSemantics()
    {
        var scene = ReadProductionDirectory(
            "Inceptus.DiagramEngine.Canvas2D",
            "Scene");
        var renderer = ReadProductionDirectory(
            "Inceptus.DiagramEngine.Canvas2D",
            "Rendering");
        var contracts = ReadProductionDirectory(
            "Inceptus.DiagramEngine.Contracts",
            "Canvas2D");
        string[] forbidden =
        [
            "DocumentCanvasProperties",
            "PropertiesFormOpen",
            "PropertiesApply",
            "PropertiesDraft",
            "inceptus-properties-form",
            "inceptus-properties-element-number",
            "inceptus-properties-description",
            "demo:element-number",
            "demo:description",
            "object-context-menu",
        ];

        Assert.DoesNotContain(forbidden, fragment =>
            scene.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(forbidden, fragment =>
            renderer.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(forbidden, fragment =>
            contracts.Contains(fragment, StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(
            typeof(EditingSession).Assembly.GetExportedTypes(),
            static type => type.Name.Contains("PropertiesForm", StringComparison.OrdinalIgnoreCase));
    }





    private static bool IsApprovedStage4DemoRelocation(string path)
    {
        const string oldRoot = "src/Inceptus.DiagramEngine.Blazor/";
        const string newRoot = "src/Inceptus.DiagramEngine.Demo/";
        var relative = path.StartsWith(oldRoot, StringComparison.Ordinal) ? path[oldRoot.Length..] :
            path.StartsWith(newRoot, StringComparison.Ordinal) ? path[newRoot.Length..] : null;
        if (relative is not ("Demo/bpmn-demo.inceptus.json" or "Demo/diagonal-message.inceptus.json" or
            "wwwroot/demo/application-action-catalog.json" or "Properties/launchSettings.json")) return false;
        var source = RunGit($"show HEAD:{oldRoot}{relative}");
        var destination = File.ReadAllText(Path.Combine(RepositoryRoot, newRoot + relative));
        if (relative == "Properties/launchSettings.json") source = source.Replace("Inceptus.DiagramEngine.Blazor", "Inceptus.DiagramEngine.Demo", StringComparison.Ordinal);
        return source.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() == destination.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd();
    }

    [Fact]
    public void DataChangeGuardAllowsOnlyValidatedLaunchPorts()
    {
        var updated = LaunchSettingsFixture.Replace("50730", "4730", StringComparison.Ordinal)
            .Replace("50731", "4731", StringComparison.Ordinal);

        Assert.True(IsLaunchPortOnlyChange(LaunchSettingsFixture, updated));
        Assert.False(IsForbiddenDataChange(LaunchSettingsPath, approvedLaunchPorts: true));
        Assert.True(IsForbiddenDataChange(LaunchSettingsPath, approvedLaunchPorts: false));
    }

    [Theory]
    [InlineData("src/Inceptus.DiagramEngine.Demo/appsettings.json")]
    [InlineData("src/Other/Properties/launchSettings.json")]
    [InlineData("src/Inceptus.DiagramEngine.Demo/Properties/extra.json")]
    [InlineData("src/Inceptus.DiagramEngine.Runtime/Serialization/Other.cs")]
    public void ApprovedLaunchPortsDoNotExemptOtherDataChanges(string path) =>
        Assert.True(IsForbiddenDataChange(path, approvedLaunchPorts: true));

    [Theory]
    [InlineData("http://localhost:4730;http://localhost:4731")]
    [InlineData("https://example.com:4730;http://localhost:4731")]
    [InlineData("https://localhost:4730/path;http://localhost:4731")]
    [InlineData("https://localhost:4730/?setting=1;http://localhost:4731")]
    [InlineData("https://localhost:4730/#fragment;http://localhost:4731")]
    [InlineData("https://user@localhost:4730;http://localhost:4731")]
    [InlineData("https://localhost:4730")]
    [InlineData("https://localhost:4730;http://localhost:4731;http://localhost:4732")]
    [InlineData("https://localhost:4730;http://localhost:4730")]
    [InlineData("https://localhost:0;http://localhost:4731")]
    [InlineData("https://localhost:65536;http://localhost:4731")]
    [InlineData("not-a-url;http://localhost:4731")]
    public void LaunchPortApprovalRejectsInvalidOrChangedEndpoints(string urls)
    {
        var updated = LaunchSettingsFixture.Replace(
            "https://localhost:50730;http://localhost:50731", urls, StringComparison.Ordinal);

        Assert.False(IsLaunchPortOnlyChange(LaunchSettingsFixture, updated));
    }

    [Theory]
    [InlineData("\"launchBrowser\":true", "\"launchBrowser\":false")]
    [InlineData("\"Development\"", "\"Production\"")]
    [InlineData("\"Project\"", "\"Executable\"")]
    [InlineData("\"launchBrowser\":true", "\"launchBrowser\":true,\"extra\":true")]
    [InlineData("\"Inceptus.DiagramEngine.Demo\"", "\"OtherProfile\"")]
    public void LaunchPortApprovalPreservesAllOtherConfiguration(string original, string replacement) =>
        Assert.False(IsLaunchPortOnlyChange(LaunchSettingsFixture,
            LaunchSettingsFixture.Replace(original, replacement, StringComparison.Ordinal)));

    [Theory]
    [InlineData("{")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{\"profiles\":{}}")]
    public void LaunchPortApprovalFailsClosedForMalformedOrMissingProfiles(string candidate) =>
        Assert.False(IsLaunchPortOnlyChange(LaunchSettingsFixture, candidate));

    private static bool IsForbiddenDataChange(string path, bool approvedLaunchPorts) =>
        path.Contains("Serialization", StringComparison.OrdinalIgnoreCase) &&
            !ApprovedN102Changes.IsApprovedSerializationPath(path) ||
        path.EndsWith(".json", StringComparison.OrdinalIgnoreCase) &&
            !path.Equals("global.json", StringComparison.OrdinalIgnoreCase) &&
            !path.Equals("src/Inceptus.DiagramEngine.Demo/Demo/bpmn-demo.inceptus.json", StringComparison.OrdinalIgnoreCase) &&
            !(approvedLaunchPorts && path.Equals(LaunchSettingsPath, StringComparison.OrdinalIgnoreCase));

    private static bool IsLaunchPortOnlyChange(string original, string candidate)
    {
        try
        {
            var originalJson = JsonNode.Parse(original);
            var candidateJson = JsonNode.Parse(candidate);
            var originalProfile = LaunchProfile(originalJson);
            var candidateProfile = LaunchProfile(candidateJson);
            if (originalProfile?["applicationUrl"] is not JsonValue originalValue ||
                candidateProfile?["applicationUrl"] is not JsonValue candidateValue ||
                !originalValue.TryGetValue<string>(out var originalUrls) ||
                !candidateValue.TryGetValue<string>(out var candidateUrls)) return false;

            var originalEndpoints = originalUrls.Split(';');
            var candidateEndpoints = candidateUrls.Split(';');
            if (originalEndpoints.Length != candidateEndpoints.Length) return false;
            var ports = new HashSet<int>();
            for (var index = 0; index < originalEndpoints.Length; index++)
            {
                if (!Uri.TryCreate(originalEndpoints[index], UriKind.Absolute, out var originalEndpoint) ||
                    !Uri.TryCreate(candidateEndpoints[index], UriKind.Absolute, out var candidateEndpoint) ||
                    originalEndpoint.Scheme is not ("http" or "https") ||
                    !originalEndpoint.IsLoopback || !candidateEndpoint.IsLoopback ||
                    candidateEndpoint.Port <= 0 || !ports.Add(candidateEndpoint.Port) ||
                    !string.Equals(new UriBuilder(candidateEndpoint) { Port = originalEndpoint.Port }.Uri.AbsoluteUri,
                        originalEndpoint.AbsoluteUri, StringComparison.Ordinal))
                    return false;
            }

            candidateProfile["applicationUrl"] = originalValue.DeepClone();
            return JsonNode.DeepEquals(originalJson, candidateJson);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException or ArgumentException)
        {
            return false;
        }
    }

    private static JsonObject? LaunchProfile(JsonNode? json) =>
        json is JsonObject root && root["profiles"] is JsonObject profiles
            ? profiles["Inceptus.DiagramEngine.Demo"] as JsonObject
            : null;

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

    private static string[] ChangedPaths()
    {
        var output = RunGit("status --short");
        return output.Split(
                ['\r', '\n'],
                StringSplitOptions.RemoveEmptyEntries)
            .Where(static line => !ApprovedLocalInvestigationSeparation.IsIndexOnlyRemoval(line))
            .Select(static line => line.Length > 3
                ? line[3..].Trim().Replace('\\', '/')
                : line.Trim())
            .ToArray();
    }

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
