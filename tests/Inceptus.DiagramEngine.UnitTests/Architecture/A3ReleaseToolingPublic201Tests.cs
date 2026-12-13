using System.IO.Compression;
using System.Text.Json;
using System.Xml.Linq;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed partial class A3ReleaseToolingTests
{
    [Theory]
    [InlineData("first", true)]
    [InlineData("later", true)]
    [InlineData("old-public-2x", false)]
    [InlineData("partial", false)]
    [InlineData("collision", false)]
    [InlineData("late-start", false)]
    [InlineData("retired", false)]
    [InlineData("duplicate", false)]
    [InlineData("prerelease", false)]
    [InlineData("divergent", false)]
    public async Task Public201RequiresTheApprovedOfficialCohorts(string scenario, bool accepted)
    {
        var versions = Family.ToDictionary(id => id, _ => HistoricVersions, StringComparer.Ordinal);
        versions["Inceptus.Bpmn.Integration"] = ["0.1.10", .. HistoricVersions];
        versions[LiveBlazor] = [];
        var candidate = scenario is "later" or "partial" ? "2.0.2" : scenario == "late-start" ? "2.0.3" : "2.0.1";
        if (scenario is "later" or "partial" or "late-start" or "old-public-2x")
        {
            var first = scenario == "late-start" ? "2.0.2" : scenario == "old-public-2x" ? "2.0.0" : "2.0.1";
            foreach (var id in LiveFamily) versions[id] = [.. versions[id], first];
            if (scenario == "partial") versions[LiveFamily[0]] = HistoricVersions;
        }
        if (scenario == "collision") versions[LiveFamily[0]] = [.. HistoricVersions, "2.0.1"];
        if (scenario == "retired") versions[RetiredBlazor] = [.. HistoricVersions, "2.0.0"];
        if (scenario == "duplicate") versions[LiveFamily[0]] = [.. HistoricVersions, "1.2.0"];
        if (scenario == "prerelease") versions[LiveBlazor] = ["2.0.1-preview.1"];
        if (scenario == "divergent") versions[RetiredBlazor] = ["1.0.0", "1.1.2"];

        var result = await RunInspectorFunctionsAsync($"""
            $versions = {Quote(JsonSerializer.Serialize(versions))} | ConvertFrom-Json -AsHashtable
            $baseline = @(Resolve-PublicationBaseline $versions '{candidate}' ([version]'2.0.1'))
            Assert-PublicationBaseline '{candidate}' $baseline ([version]'2.0.1')
            """, historical: false);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    [Theory]
    [InlineData("matching", true)]
    [InlineData("other-404", false)]
    [InlineData("generic-200-empty", false)]
    [InlineData("partial-http-content", false)]
    [InlineData("unauthorized", false)]
    [InlineData("server-error", false)]
    [InlineData("network-error", false)]
    [InlineData("stale", false)]
    [InlineData("conflicting", false)]
    public async Task PublicPreflightIsReadOnlyAndRequiresLiveCommittedAgreement(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var scripts = Path.Combine(fixture.Directory, ".github", "scripts");
        Directory.CreateDirectory(scripts);
        foreach (var name in new[] { "ReleaseNotes.ps1", "Update-PublicationBaseline.ps1" })
            File.Copy(Path.Combine(RepositoryRoot, ".github", "scripts", name), Path.Combine(scripts, name));
        var props = XDocument.Load(Path.Combine(RepositoryRoot, "Directory.Build.props"));
        if (scenario == "stale")
            props.Descendants("PublicationBaselinePackage").First().SetAttributeValue("PublishedVersion", "1.1.2");
        var path = Path.Combine(fixture.Directory, "Directory.Build.props");
        props.Save(path);
        var before = File.ReadAllBytes(path);
        var exercise = Path.Combine(fixture.Directory, "exercise.ps1");
        File.WriteAllText(exercise, $$"""
            $ErrorActionPreference = 'Stop'
            function Invoke-RestMethod($Uri, $StatusCodeVariable) {
                $id = ($Uri -split '/')[-2]
                $generic = $id -eq 'inceptus.diagramengine.blazor'
                $status = if ($generic) { 404 } else { 200 }
                switch ('{{scenario}}') {
                    'other-404' { $status = 404 }
                    'generic-200-empty' {
                        if ($generic) {
                            Set-Variable -Name $StatusCodeVariable -Value 200 -Scope 1
                            return @{ versions = @() }
                        }
                    }
                    'partial-http-content' {
                        Set-Variable -Name $StatusCodeVariable -Value 206 -Scope 1
                        return @{ versions = @('1.0.0', '1.1.2', '1.2.0') }
                    }
                    'unauthorized' { $status = 401 }
                    'server-error' { $status = 503 }
                    'network-error' { throw 'Synthetic network error.' }
                }
                if ($status -ne 200) {
                    $response = [Net.Http.HttpResponseMessage]::new([Net.HttpStatusCode]$status)
                    throw [Microsoft.PowerShell.Commands.HttpResponseException]::new('Synthetic status', $response)
                }
                Set-Variable -Name $StatusCodeVariable -Value $status -Scope 1
                return @{ versions = @('1.0.0', '1.1.2', '1.2.0') }
            }
            & {{Quote(Path.Combine(scripts, "Update-PublicationBaseline.ps1"))}} -RequireCommittedBaseline {{(scenario == "conflicting" ? "-Persist" : "")}}
            """);
        var result = await RunProcessAsync("pwsh", ["-NoProfile", "-NonInteractive", "-File", exercise]);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
        Assert.Equal(before, File.ReadAllBytes(path));
        if (accepted)
        {
            using var receipt = JsonDocument.Parse(result.Output);
            Assert.Equal(8, receipt.RootElement.GetProperty("Indexes").GetArrayLength());
            Assert.Contains(receipt.RootElement.GetProperty("Indexes").EnumerateArray(),
                row => row.GetProperty("HttpStatus").GetInt32() == 404 && row.GetProperty("PackageId").GetString() == LiveBlazor);
        }
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("missing-major", false)]
    [InlineData("empty-major", false)]
    [InlineData("duplicate", false)]
    [InlineData("out-of-order", false)]
    [InlineData("extra", false)]
    [InlineData("oversized", false)]
    [InlineData("override-version", false)]
    [InlineData("override-package-version", false)]
    public async Task PublicNotesAgreeBetweenPackTargetAndInspectorWithoutPrivatePolicy(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        const string patch = "## 2.0.1\n\n- Patch.";
        const string major = "## 2.0.0\n\n- Architecture.";
        var notes = scenario switch
        {
            "missing-major" => patch,
            "empty-major" => patch + "\n\n## 2.0.0",
            "duplicate" => patch + "\n\n" + major + "\n\n" + major,
            "out-of-order" => major + "\n\n" + patch,
            "extra" => patch + "\n\n" + major + "\n\n## 1.2.1\n- Extra.",
            "oversized" => patch + "\n\n" + major + new string('x', 35001),
            _ => patch + "\n\n" + major,
        };
        var path = Path.Combine(fixture.Directory, "RELEASE-NOTES.md");
        File.WriteAllText(path, notes + "\n\n## 1.2.0\n- History.\n");
        var ids = scenario == "valid" ? LiveFamily : [LiveBlazor];
        var project = WriteLocalNotesProject(fixture, ids[0], LocalCandidate);
        File.Delete(Path.Combine(fixture.Directory, "eng", "development", "LocalQualification201.xml"));
        var inspector = await RunInspectorFunctionsAsync($$"""
            $text = [IO.File]::ReadAllText({{Quote(path)}})
            $ids = @({{string.Join(", ", ids.Select(Quote))}})
            foreach ($id in $ids) {
                $row = if ($id -ceq $canvasBlazorId) {
                    [pscustomobject]@{ PackageId = $id; State = 'NeverPublished'; PublishedVersion = '' }
                } else {
                    [pscustomobject]@{ PackageId = $id; State = 'Published'; PublishedVersion = '1.2.0' }
                }
                Get-CumulativeReleaseNotes $text '2.0.1' $row ([version]'2.0.1')
            }
            """, historical: false);
        var overridden = scenario.StartsWith("override-", StringComparison.Ordinal);
        Assert.True((inspector.ExitCode == 0) == (accepted || overridden), inspector.Output);
        foreach (var id in ids)
        {
            var args = new List<string> { "msbuild", project, "-t:SetPackageReleaseNotes", "-getProperty:PackageReleaseNotes", "-nologo", "-v:quiet", "-p:PackageId=" + id };
            if (scenario == "override-version") args.Add("-p:Version=2.0.2");
            if (scenario == "override-package-version") args.Add("-p:PackageVersion=2.0.0");
            var result = await RunProcessAsync("dotnet", args.ToArray());
            Assert.True((result.ExitCode == 0) == accepted, result.Output);
            if (accepted) Assert.Equal(notes, result.Output.TrimEnd().Replace("\r\n", "\n", StringComparison.Ordinal));
        }
        if (accepted)
            Assert.Equal(string.Join("\n", ids.Select(_ => notes)), inspector.Output.TrimEnd().Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PublicInspectorRejectsLocalInputsBeforeReadingPrivatePolicy()
    {
        var result = await RunInspectorFunctionsAsync(
            "Get-InspectionLocalQualification 'absent.xml' '' '2.0.1' $true", historical: false);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("PUBLIC inspection does not accept LOCAL qualification inputs.", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SyntheticPublic201PacksCarryBothSectionsInBothNuspecs()
    {
        using var fixture = new Fixture();
        foreach (var file in new[] { "Directory.Build.props", "Directory.Build.targets", "README.md", "LICENSE", "THIRD-PARTY-NOTICES.md", "branding/inceptus-nuget-icon.png" })
        {
            var destination = Path.Combine(fixture.Directory, file);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            File.Copy(Path.Combine(RepositoryRoot, file), destination);
        }
        const string expected = "## 2.0.1\n\n- Patch.\n\n## 2.0.0\n\n- Architecture.";
        var history = expected + "\n\n## 1.2.0\n- History.\n";
        File.WriteAllText(Path.Combine(fixture.Directory, "RELEASE-NOTES.md"), history);
        File.WriteAllText(Path.Combine(fixture.Directory, "Fixture.cs"), "namespace SyntheticPackage;\ninternal sealed class Fixture { }\n");
        var project = Path.Combine(fixture.Directory, "SyntheticPackage.csproj");
        File.WriteAllText(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <IsPackable>true</IsPackable>
              </PropertyGroup>
            </Project>
            """);
        var config = Path.Combine(fixture.Directory, "NuGet.Config");
        File.WriteAllText(config, "<configuration><packageSources><clear /></packageSources></configuration>");
        var restore = await RunProcessAsync("dotnet", ["restore", project, "--configfile", config]);
        Assert.True(restore.ExitCode == 0, restore.Output);
        var build = await RunProcessAsync("dotnet", ["build", project, "-c", "Release", "--no-restore"]);
        Assert.True(build.ExitCode == 0, build.Output);
        var packages = Path.Combine(fixture.Directory, "packages");
        foreach (var id in LiveFamily)
        {
            var packed = await RunProcessAsync("dotnet",
                ["pack", project, "-c", "Release", "--no-build", "--no-restore", "-o", packages, "-p:PackageId=" + id]);
            Assert.True(packed.ExitCode == 0, packed.Output);
            foreach (var kind in new[] { "nupkg", "snupkg" })
            {
                using var archive = ZipFile.OpenRead(Path.Combine(packages, $"{id}.2.0.1.{kind}"));
                using var entry = archive.GetEntry(id + ".nuspec")!.Open();
                var notes = XDocument.Load(entry).Descendants().Single(element => element.Name.LocalName == "releaseNotes");
                Assert.Equal(expected, notes.Value);
                if (kind == "nupkg")
                {
                    using var entryStream = archive.GetEntry("RELEASE-NOTES.md")!.Open();
                    using var bundledBytes = new MemoryStream();
                    await entryStream.CopyToAsync(bundledBytes);
                    Assert.Equal(File.ReadAllBytes(Path.Combine(fixture.Directory, "RELEASE-NOTES.md")), bundledBytes.ToArray());
                }
            }
        }
        Assert.Equal(14, Directory.EnumerateFiles(packages).Count(file => Path.GetExtension(file) is ".nupkg" or ".snupkg"));

        // Run initialization, selection and both provenance branches in the dot-sourced helper's scope.
        var inspected = await RunInitializedPublicInspectorAsync(fixture.Directory, $$"""
            $PackageDirectory = {{Quote(packages)}}
            Assert-PackageInventory $PackageDirectory $Version
            {{InspectorSection("$sourceState = [ordered]", "$sourceState | ConvertTo-Json")}}
            Require ($sourceState.Public2xFirstVersion -ceq '2.0.1' -and $sourceState.ReleaseNotesBasis -ceq 'PublicFirst2x') 'Source provenance'

            {{InspectorSection("$releaseNotesPath = Join-Path", "Require ($metadata.repository.url")}}
                    {{InspectorSection("Assert-PackageReleaseNotes $id ", "foreach ($document in @(")}}
                    $truncated = $expectedReleaseNotes.Substring(0, $expectedReleaseNotes.Length - 1)
                    $altered = $expectedReleaseNotes.Replace('Patch.', 'Other.')
                    foreach ($label in @($id, "$id symbols")) {
                        foreach ($invalid in @('', $truncated, $altered)) {
                            try { Assert-PackageReleaseNotes $label $invalid $expectedReleaseNotes }
                            catch {
                                $reason = if ($invalid.Length) { 'Cumulative release notes metadata' } else { 'Release notes metadata length' }
                                if ($_.Exception.Message -cne "$($reason): $label") { throw }
                                continue
                            }
                            throw "Accepted missing, truncated or altered notes for $label"
                        }
                    }
                    $record = [ordered]@{ PackageId = $id }
                    {{InspectorSection("if (", "$records | ConvertTo-Json")}}
            $records | ConvertTo-Json -Compress
            """);
        Assert.True(inspected.ExitCode == 0, inspected.Output);
        using var records = JsonDocument.Parse(inspected.Output);
        Assert.Equal(LiveFamily, records.RootElement.EnumerateArray().Select(row => row.GetProperty("PackageId").GetString()));
        Assert.All(records.RootElement.EnumerateArray(), row =>
        {
            Assert.Equal("2.0.1", row.GetProperty("Public2xFirstVersion").GetString());
            Assert.Equal("PublicFirst2x", row.GetProperty("ReleaseNotesBasis").GetString());
        });
    }

    [Theory]
    [InlineData(LiveBlazor, false)]
    [InlineData(LiveBlazor, true)]
    [InlineData("Inceptus.DiagramEngine.Contracts", false)]
    [InlineData("Inceptus.DiagramEngine.Contracts", true)]
    public async Task InitializedPublicInspectorRejectsMissingOrReversedSections(string id, bool reversed)
    {
        const string patch = "## 2.0.1\n\n- Patch.";
        var text = reversed ? "## 2.0.0\n\n- Architecture.\n\n" + patch : patch;
        var result = await RunInitializedPublicInspectorAsync(RepositoryRoot, $$"""
            $id = {{Quote(id)}}
            $releaseNotesText = {{Quote(text)}}
            {{InspectorSection("$baseline = $baselinePackages", "$archive = Join-Path $PackageDirectory")}}
            """);
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("The first PUBLIC 2.x notes must contain exactly sections", result.Output, StringComparison.Ordinal);
    }

    private static Task<(int ExitCode, string Output)> RunInitializedPublicInspectorAsync(string directory, string exercise) =>
        RunInspectorFunctionsAsync($$"""
            Set-Location -LiteralPath {{Quote(directory)}}
            $Version = '2.0.1'
            $Commit = 'a' * 40
            $RequireSourceLink = $true
            {{InspectorSection("Require ($Commit -cmatch", "$actualHead = git rev-parse HEAD")}}
            {{exercise}}
            """, historical: false);

    // Reuse live statements without invoking the unrelated Git, Source Link and distribution checks on synthetic packages.
    private static string InspectorSection(string startMarker, string endMarker)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, ".github/scripts/Inspect-Packages.ps1"));
        var end = source.IndexOf(endMarker, StringComparison.Ordinal);
        Assert.True(end > 0, endMarker);
        var start = source.LastIndexOf(startMarker, end, StringComparison.Ordinal);
        Assert.True(start >= 0, startMarker);
        return source[start..end];
    }

    [Theory]
    [InlineData("original", true)]
    [InlineData("different-line-endings", false)]
    [InlineData("unexpected-bom", false)]
    public async Task PublicBundledHistoryRequiresExactBytes(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var archivePath = Path.Combine(fixture.Directory, "notes.zip");
        var result = await RunInspectorFunctionsAsync($$"""
            $expected = [Text.Encoding]::UTF8.GetBytes("## 2.0.1`n- Original text.`n")
            $actual = switch ('{{scenario}}') {
                'different-line-endings' { [Text.Encoding]::UTF8.GetBytes([Text.Encoding]::UTF8.GetString($expected).Replace("`n", "`r`n")) }
                'unexpected-bom' { [Text.Encoding]::UTF8.GetPreamble() + $expected }
                default { $expected }
            }
            $archive = [IO.Compression.ZipFile]::Open({{Quote(archivePath)}}, 'Create')
            try {
                $entry = $archive.CreateEntry('RELEASE-NOTES.md').Open()
                try { $entry.Write([byte[]]$actual, 0, $actual.Length) } finally { $entry.Dispose() }
            } finally { $archive.Dispose() }
            $archive = [IO.Compression.ZipFile]::OpenRead({{Quote(archivePath)}})
            try { Assert-BundledReleaseNotes 'SyntheticPackage' $archive $expected } finally { $archive.Dispose() }
            """, historical: false);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    [Theory]
    [InlineData("annotated", true)]
    [InlineData("lightweight", true)]
    [InlineData("branch", false)]
    [InlineData("wrong-tag", false)]
    [InlineData("bad-input", false)]
    [InlineData("selected-sha", false)]
    [InlineData("checkout-sha", false)]
    [InlineData("origin", false)]
    [InlineData("remote-tag", false)]
    [InlineData("remote-main", false)]
    public async Task PublishTagGuardRequiresTheApprovedLivePublicCommit(string scenario, bool accepted)
    {
        var workflow = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "publish.yml"));
        var start = workflow.IndexOf("[xml]$props = Get-Content Directory.Build.props", StringComparison.Ordinal);
        var end = workflow.IndexOf("      - name: Check SDK", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        using var fixture = new Fixture();
        var script = Path.Combine(fixture.Directory, "tag-guard.ps1");
        File.WriteAllText(script, $$"""
            $ErrorActionPreference = 'Stop'
            $scenario = '{{scenario}}'
            $approved = 'a' * 40
            $other = 'b' * 40
            $env:SELECTED_REF = switch ($scenario) {
                'branch' { 'refs/heads/main' }
                'wrong-tag' { 'refs/tags/v2.0.0' }
                default { 'refs/tags/v2.0.1' }
            }
            $env:EXPECTED_PUBLIC_COMMIT = if ($scenario -eq 'bad-input') { 'invalid' } else { $approved }
            $env:SELECTED_SHA = if ($scenario -eq 'selected-sha') { $other } else { $approved }
            function git {
                $global:LASTEXITCODE = 0
                $arguments = $args -join ' '
                switch -Wildcard ($arguments) {
                    'rev-parse HEAD' { if ($scenario -eq 'checkout-sha') { $other } else { $approved } }
                    'rev-parse refs/tags/*' { $approved }
                    'remote get-url origin' {
                        if ($scenario -eq 'origin') { 'https://github.com/example/other.git' }
                        else { 'https://github.com/INCEPTUS-LABS/DiagramEngine.git' }
                    }
                    'ls-remote origin*' {
                        $main = if ($scenario -eq 'remote-main') { $other } else { $approved }
                        $tag = if ($scenario -eq 'remote-tag') { $other } else { $approved }
                        "$main`trefs/heads/main"
                        if ($scenario -eq 'annotated') {
                            "$other`trefs/tags/v2.0.1"
                            "$tag`trefs/tags/v2.0.1^{}"
                        } else { "$tag`trefs/tags/v2.0.1" }
                    }
                    default { throw "Unexpected git call: $arguments" }
                }
            }
            """ + Environment.NewLine + workflow[start..end]);
        var result = await RunProcessAsync("pwsh", ["-NoProfile", "-NonInteractive", "-File", script]);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    [Theory]
    [InlineData("matching", true)]
    [InlineData("missing-manifest", false)]
    [InlineData("missing-symbols", false)]
    [InlineData("changed-archive", false)]
    [InlineData("mixed-source-state", false)]
    [InlineData("mixed-commit", false)]
    [InlineData("mixed-provenance", false)]
    [InlineData("wrong-notes", false)]
    public async Task PublishUploadGuardRequiresTheExactInspectedPublicBytes(string scenario, bool accepted)
    {
        var workflow = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "publish.yml"));
        var gate = workflow.IndexOf("      - name: Verify the exact inspected PUBLIC upload set", StringComparison.Ordinal);
        Assert.True(gate >= 0);
        var start = workflow.IndexOf("          . ./.github/scripts/ReleaseNotes.ps1", gate, StringComparison.Ordinal);
        var end = workflow.IndexOf("      - name: Recheck official publication baseline and collisions", StringComparison.Ordinal);
        Assert.True(start > gate && end > start);
        using var fixture = new Fixture();
        var script = Path.Combine(fixture.Directory, "upload-guard.ps1");
        File.WriteAllText(script, $$"""
            $ErrorActionPreference = 'Stop'
            Set-Location -LiteralPath {{Quote(RepositoryRoot)}}
            . ./.github/scripts/ReleaseNotes.ps1
            $scenario = '{{scenario}}'
            $env:RUNNER_TEMP = {{Quote(fixture.Directory)}}
            $directory = New-Item -ItemType Directory -Path (Join-Path $env:RUNNER_TEMP 'release-packages')
            $sourceState = Join-Path $directory 'source-state.json'
            Set-Content -LiteralPath $sourceState '{}'
            $sourceHash = (Get-FileHash -LiteralPath $sourceState).Hash
            $approved = 'a' * 40
            function git {
                if (($args -join ' ') -ne 'rev-parse HEAD') { throw 'Unexpected git call.' }
                $global:LASTEXITCODE = 0
                $approved
            }
            $records = @(foreach ($id in $diagramEnginePackageIds) {
                $primary = Join-Path $directory "$id.2.0.1.nupkg"
                $symbols = Join-Path $directory "$id.2.0.1.snupkg"
                Set-Content -LiteralPath $primary "$id primary fixture"
                Set-Content -LiteralPath $symbols "$id symbols fixture"
                [pscustomobject]@{
                    PackageId = $id; Version = '2.0.1'; Commit = $approved; ArtifactKind = 'PUBLIC'; WorkingTreeDirty = $false
                    SourceStateSha256 = $sourceHash; Public2xFirstVersion = '2.0.1'; ReleaseNotesBasis = 'PublicFirst2x'
                    NupkgSha256 = (Get-FileHash -LiteralPath $primary).Hash
                    SnupkgSha256 = (Get-FileHash -LiteralPath $symbols).Hash
                }
            })
            switch ($scenario) {
                'missing-symbols' { Remove-Item -LiteralPath $symbols }
                'changed-archive' { Add-Content -LiteralPath $primary 'changed' }
                'mixed-source-state' { Set-Content -LiteralPath $sourceState '{"changed":true}' }
                'mixed-commit' { $records[0].Commit = 'b' * 40 }
                'mixed-provenance' { $records[0].ArtifactKind = 'LOCAL' }
                'wrong-notes' { $records[0].ReleaseNotesBasis = 'Cumulative' }
            }
            if ($scenario -ne 'missing-manifest') {
                $records | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'provenance.json')
            }
            """ + Environment.NewLine + workflow[start..end]);
        var result = await RunProcessAsync("pwsh", ["-NoProfile", "-NonInteractive", "-File", script]);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    [Fact]
    public void PublishingWorkflowBindsTheApprovedCommitAndRechecksBeforeLogin()
    {
        var workflow = File.ReadAllText(Path.Combine(RepositoryRoot, ".github", "workflows", "publish.yml"));
        Assert.Contains("expected_public_commit:", workflow, StringComparison.Ordinal);
        Assert.Contains("$head -cne $env:EXPECTED_PUBLIC_COMMIT", workflow, StringComparison.Ordinal);
        Assert.Contains("$remoteTag -cne $head", workflow, StringComparison.Ordinal);
        Assert.Contains("environment: release", workflow, StringComparison.Ordinal);
        Assert.Contains("cancel-in-progress: false", workflow, StringComparison.Ordinal);
        Assert.Contains("id-token: write", workflow, StringComparison.Ordinal);
        var inventory = workflow.IndexOf("Verify the exact inspected PUBLIC upload set", StringComparison.Ordinal);
        var preflight = workflow.IndexOf("Update-PublicationBaseline.ps1 -RequireCommittedBaseline", StringComparison.Ordinal);
        var login = workflow.IndexOf("uses: NuGet/login@v1", StringComparison.Ordinal);
        Assert.True(inventory >= 0 && inventory < preflight && preflight < login);
        Assert.DoesNotContain("--skip-duplicate", workflow, StringComparison.OrdinalIgnoreCase);
    }
}
