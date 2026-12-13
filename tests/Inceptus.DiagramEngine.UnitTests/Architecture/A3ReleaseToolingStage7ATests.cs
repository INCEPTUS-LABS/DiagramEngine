using System.IO.Compression;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed partial class A3ReleaseToolingTests
{
    private const string LiveBlazor = "Inceptus.DiagramEngine.Blazor";
    private const string RetiredBlazor = "Inceptus.DiagramEngine.Bpmn.Blazor";
    private static readonly string[] LiveFamily =
    [
        "Inceptus.DiagramEngine.Contracts", "Inceptus.DiagramEngine.Runtime", "Inceptus.DiagramEngine.Bpmn",
        "Inceptus.DiagramEngine.Organizational", "Inceptus.DiagramEngine.Canvas2D", LiveBlazor, "Inceptus.Bpmn.Integration",
    ];
    private static readonly string[] HistoricVersions = ["1.0.0", "1.1.2", "1.2.0"];

    [Fact]
    public async Task LiveSourcePackAndWorkflowInventoriesAgree()
    {
        var packable = Directory.EnumerateFiles(Path.Combine(RepositoryRoot, "src"), "*.csproj", SearchOption.AllDirectories)
            .Select(XDocument.Load)
            .Where(project => project.Descendants("IsPackable").Any(value => value.Value == "true"))
            .Select(project => project.Descendants("PackageId").Single().Value).Order(StringComparer.Ordinal);
        Assert.Equal(LiveFamily.Order(StringComparer.Ordinal), packable);
        Assert.False(File.Exists(Path.Combine(RepositoryRoot, "src", RetiredBlazor, RetiredBlazor + ".csproj")));

        foreach (var variable in new[] { "$family", "$diagramEnginePackageIds" })
        {
            var result = await RunInspectorFunctionsAsync($"{variable} | ConvertTo-Json -Compress", historical: false);
            Assert.True(result.ExitCode == 0, result.Output);
            Assert.Equal(LiveFamily, JsonSerializer.Deserialize<string[]>(result.Output.Trim()));
        }

        foreach (var workflow in new[] { "validate.yml", "publish.yml" })
        {
            var text = File.ReadAllText(Path.Combine(RepositoryRoot, ".github/workflows", workflow));
            var loop = Regex.Match(text, @"foreach \(\$id in @\(([^\r\n]+)\)\)", RegexOptions.CultureInvariant);
            Assert.True(loop.Success);
            Assert.Equal(LiveFamily, Regex.Matches(loop.Groups[1].Value, "'([^']+)'", RegexOptions.CultureInvariant).Select(match => match.Groups[1].Value));
            Assert.Contains("-RequireSourceLink", text, StringComparison.Ordinal);
            Assert.Contains($"dotnet build src/{LiveBlazor}/{LiveBlazor}.csproj", text, StringComparison.Ordinal);
            Assert.Contains("dotnet build src/Inceptus.DiagramEngine.Demo/", text, StringComparison.Ordinal);
            Assert.DoesNotContain(RetiredBlazor, text, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData("2.0.0", "exact", true)]
    [InlineData("2.0.0", "minimum", false)]
    [InlineData("2.0.0", "mixed", false)]
    [InlineData("2.0.0", "missing", false)]
    [InlineData("2.0.0", "extra", false)]
    [InlineData("2.0.0", "old-microsoft", false)]
    [InlineData("2.0.1", "exact", true)]
    [InlineData("2.0.1", "minimum", false)]
    [InlineData("2.0.1", "mixed", false)]
    [InlineData("2.0.1", "missing", false)]
    [InlineData("2.0.1", "extra", false)]
    [InlineData("2.0.1", "old-microsoft", false)]
    public async Task LivePackageGraphRequiresExactCoordinatedRanges(string version, string scenario, bool accepted)
    {
        var calls = new List<string>();
        var edgeCount = 0;
        foreach (var id in LiveFamily)
        {
            var project = XDocument.Load(Path.Combine(RepositoryRoot, "src", id, id + ".csproj"));
            var internalIds = project.Descendants("ProjectReference")
                .Select(reference => Path.GetFileNameWithoutExtension((string)reference.Attribute("Include")!));
            var dependencies = internalIds.Select(dep => Dependency(dep, $"[{version}]")).ToList();
            edgeCount += dependencies.Count;
            dependencies.AddRange(project.Descendants("PackageReference").Select(reference =>
                Dependency((string)reference.Attribute("Include")!, "10.0.16")));
            if (id == LiveBlazor)
            {
                if (scenario == "minimum") dependencies[0].SetAttributeValue("version", version);
                if (scenario == "mixed") dependencies[0].SetAttributeValue("version", version == "2.0.0" ? "[2.0.1]" : "[2.0.0]");
                if (scenario == "missing") dependencies.RemoveAt(0);
                if (scenario == "extra") dependencies.Add(Dependency(RetiredBlazor, $"[{version}]"));
                if (scenario == "old-microsoft") dependencies[^1].SetAttributeValue("version", "10.0.14");
            }
            var metadata = new XElement("metadata", new XElement("dependencies",
                new XElement("group", new XAttribute("targetFramework", "net10.0"), dependencies)));
            calls.Add($"[xml]$spec = {Quote(metadata.ToString())}; Assert-PackageDependencies {Quote(id)} $spec.metadata {Quote(version)}");
        }

        Assert.Equal(13, edgeCount);
        var result = await RunInspectorFunctionsAsync(string.Join(Environment.NewLine, calls), historical: false);
        Assert.Equal(accepted, result.ExitCode == 0);

        static XElement Dependency(string id, string version) =>
            new("dependency", new XAttribute("id", id), new XAttribute("version", version));
    }

    [Theory]
    [InlineData("transition", true)]
    [InlineData("later", true)]
    [InlineData("continuing-missing", false)]
    [InlineData("missing-witness", false)]
    [InlineData("partial-history", false)]
    [InlineData("partial-2x", false)]
    [InlineData("existing-2x", false)]
    [InlineData("retired-2x", false)]
    [InlineData("duplicate", false)]
    [InlineData("malformed", false)]
    public async Task LiveBaselineRequiresVerifiedCompleteCohorts(string scenario, bool accepted)
    {
        var versions = Family.ToDictionary(id => id, _ => HistoricVersions, StringComparer.Ordinal);
        versions[Family[^1]] = ["0.1.10", .. versions[Family[^1]]];
        versions[LiveBlazor] = [];
        var candidate = "2.0.0";
        if (scenario is "later" or "partial-2x")
        {
            candidate = "2.0.1";
            foreach (var id in LiveFamily) versions[id] = [.. versions[id], "2.0.0"];
            if (scenario == "partial-2x") versions[LiveFamily[0]] = HistoricVersions;
        }
        if (scenario == "continuing-missing") versions[LiveFamily[0]] = [];
        if (scenario == "missing-witness") versions.Remove(RetiredBlazor);
        if (scenario == "partial-history") versions[RetiredBlazor] = ["1.0.0", "1.2.0"];
        if (scenario == "existing-2x") versions[LiveBlazor] = ["2.0.0"];
        if (scenario == "retired-2x") versions[RetiredBlazor] = [.. versions[RetiredBlazor], "2.0.0"];
        if (scenario == "duplicate") versions[Family[0]] = [.. versions[Family[0]], "1.2.0"];
        if (scenario == "malformed") versions[Family[0]] = ["1.0.0", "bad"];

        var result = await RunInspectorFunctionsAsync($"""
            $versions = {Quote(JsonSerializer.Serialize(versions))} | ConvertFrom-Json -AsHashtable
            $baseline = @(Resolve-PublicationBaseline $versions '{candidate}')
            Assert-PublicationBaseline '{candidate}' $baseline
            $baseline | ConvertTo-Json -Compress
            """, historical: false);
        Assert.Equal(accepted, result.ExitCode == 0);
        if (!accepted) return;
        using var receipt = JsonDocument.Parse(result.Output);
        var entries = receipt.RootElement.EnumerateArray().ToArray();
        Assert.Equal(LiveFamily, entries.Select(r => r.GetProperty("PackageId").GetString()));
        Assert.Equal(scenario == "later" ? "Published" : "NeverPublished", entries[^2].GetProperty("State").GetString());
        Assert.Equal(scenario == "later" ? "2.0.0" : "", entries[^2].GetProperty("PublishedVersion").GetString());
    }

    [Theory]
    [InlineData("preparation-dirty", true)]
    [InlineData("local-clean", true)]
    [InlineData("local-dirty", false)]
    [InlineData("public-dirty", false)]
    [InlineData("conflicting-modes", false)]
    [InlineData("wrong-commit", false)]
    public async Task InspectorRequiresCorrectSourceAndCleanDistribution(string scenario, bool accepted)
    {
        var status = scenario.EndsWith("-dirty", StringComparison.Ordinal) ? "@(' M README.md')" : "@()";
        var local = scenario is "local-clean" or "local-dirty" or "conflicting-modes" ? "$true" : "$false";
        var publicMode = scenario is "public-dirty" or "conflicting-modes" ? "$true" : "$false";
        var head = scenario == "wrong-commit" ? "other" : "candidate";
        var result = await RunInspectorFunctionsAsync(
            $"Assert-ArtifactSource 'candidate' '{head}' {status} {local} {publicMode}", historical: false);
        Assert.Equal(accepted, result.ExitCode == 0);
    }

    [Theory]
    [InlineData("clean", true)]
    [InlineData("missing", false)]
    [InlineData("changed", false)]
    [InlineData("legacy", false)]
    public async Task InspectorRequiresCurrentCanvasAssetBytes(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var zip = Path.Combine(fixture.Directory, "assets.zip");
        using (var stream = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            foreach (var asset in new[] { "inceptus.diagramCanvas.js", "fonts/DejaVuSans-2.37.ttf", "fonts/DejaVuSans-LICENSE.txt" })
            {
                var source = Path.Combine(RepositoryRoot, "src", LiveBlazor, "wwwroot", asset);
                if (scenario == "missing" && asset.StartsWith("fonts/", StringComparison.Ordinal)) continue;
                if (scenario == "changed" && asset.EndsWith(".js", StringComparison.Ordinal)) stream.CreateEntry("staticwebassets/" + asset);
                else stream.CreateEntryFromFile(source, "staticwebassets/" + asset);
            }
            if (scenario == "legacy") stream.CreateEntry("staticwebassets/inceptus.presentation.js");
        }
        var result = await RunInspectorFunctionsAsync($$"""
            $zip = [IO.Compression.ZipFile]::OpenRead({{Quote(zip)}})
            try { Assert-StaticWebAssets '{{LiveBlazor}}' $zip } finally { $zip.Dispose() }
            """, historical: false);
        Assert.Equal(accepted, result.ExitCode == 0);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task InspectorTestsPortablePdbAgainstItsAssembly(bool substituteAssembly, bool accepted)
    {
        var testAssembly = typeof(A3ReleaseToolingTests).Assembly.Location;
        var assembly = substituteAssembly
            ? Path.Combine(Path.GetDirectoryName(testAssembly)!, "Inceptus.DiagramEngine.Contracts.dll")
            : testAssembly;
        var result = await RunInspectorFunctionsAsync($"""
            $pdb = [IO.File]::ReadAllBytes({Quote(Path.ChangeExtension(testAssembly, ".pdb"))})
            $dll = [IO.File]::ReadAllBytes({Quote(assembly)})
            [ReleaseSymbols]::Inspect($pdb, $dll)
            """, historical: false);
        Assert.Equal(accepted, result.ExitCode == 0);
    }
}
