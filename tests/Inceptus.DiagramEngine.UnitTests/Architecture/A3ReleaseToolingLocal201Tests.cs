using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace Inceptus.DiagramEngine.UnitTests.Architecture;

public sealed partial class A3ReleaseToolingTests
{
    private const string LocalCandidate = "2.0.1";
    private static readonly string CorrectedSource = new('a', 40);
    private static readonly string LocalPredecessorSource = new('b', 40);
    private static readonly string LocalManifestHash = new('c', 64);
    private static readonly string LocalReadbackHash = new('d', 64);
    private static readonly string[] LocalArchiveKinds = ["nupkg", "snupkg"];

    [Theory]
    [InlineData("editable", true)]
    [InlineData("blazor-crlf", true)]
    [InlineData("schema", false)]
    [InlineData("non-local", false)]
    [InlineData("wrong-predecessor", false)]
    [InlineData("wrong-source", false)]
    [InlineData("wrong-candidate", false)]
    [InlineData("wrong-manifest", false)]
    [InlineData("archive-missing", false)]
    [InlineData("archive-duplicate", false)]
    [InlineData("archive-extra-field", false)]
    [InlineData("archive-hash", false)]
    [InlineData("wrong-index", false)]
    [InlineData("timestamp", false)]
    [InlineData("doctype", false)]
    [InlineData("utf16", false)]
    [InlineData("xml", false)]
    [InlineData("tampered", false)]
    [InlineData("path-only", false)]
    [InlineData("hash-only", false)]
    [InlineData("missing-candidate-notes", false)]
    [InlineData("empty-notes", false)]
    [InlineData("duplicate-notes", false)]
    [InlineData("malformed-heading", false)]
    [InlineData("oversized-notes", false)]
    public async Task LocalReceiptAndNotesAgreeBetweenMsBuildAndInspector(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var (receipt, digest) = WriteLocalReceipt(fixture, scenario);
        const string expected = "## 2.0.1\n\n- Accents: żółć. XML: <tag> & \"quotes\".\n\n### Detail\n- Keep this content.";
        var candidateNotes = scenario switch
        {
            "missing-candidate-notes" => "",
            "empty-notes" => "## 2.0.1\n\n",
            "duplicate-notes" => expected + "\n\n## 2.0.1\n- Duplicate.\n\n",
            "malformed-heading" => expected + "\n\n## 2.0.invalid\n- Invalid.\n\n",
            "oversized-notes" => "## 2.0.1\n\n" + new string('x', 35001) + "\n\n",
            _ => expected + "\n\n",
        };
        var fullNotes = "# Release notes\n\n" + candidateNotes + "## 2.0.0\n\n- LOCAL predecessor.\n\n## 1.2.0\n\n- Official history.\n";
        if (scenario == "blazor-crlf") fullNotes = fullNotes.Replace("\n", "\r\n", StringComparison.Ordinal);
        var notesPath = Path.Combine(fixture.Directory, "RELEASE-NOTES.md");
        File.WriteAllText(notesPath, fullNotes);
        var notesBytes = File.ReadAllBytes(notesPath);
        var packageId = scenario == "blazor-crlf" ? LiveBlazor : LiveFamily[0];
        var project = WriteLocalNotesProject(fixture, packageId, LocalCandidate);
        var run = await RunLocalNotesTargetAsync(project, scenario, receipt, digest);
        var inspection = await RunInspectorFunctionsAsync($$"""
            $receipt = Get-InspectionLocalQualification {{Quote(scenario == "hash-only" ? "" : receipt)}} {{Quote(scenario == "path-only" ? "" : digest)}} '{{LocalCandidate}}' $false
            $notes = Select-ReleaseNotesSections ([IO.File]::ReadAllText({{Quote(notesPath)}})) ([version]'{{LocalCandidate}}') ([version]$receipt.Predecessor.Version)
            [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes($notes))
            """, historical: false, localPolicy: true);
        Assert.True((run.ExitCode == 0) == accepted, run.Output);
        Assert.True((inspection.ExitCode == 0) == accepted, inspection.Output);
        if (accepted)
        {
            Assert.Equal(expected, run.Output.TrimEnd().Replace("\r\n", "\n", StringComparison.Ordinal));
            Assert.Equal(expected, Encoding.UTF8.GetString(Convert.FromBase64String(inspection.Output.Trim())));
        }
        Assert.Equal(notesBytes, File.ReadAllBytes(notesPath));
    }

    [Theory]
    [InlineData("official-transition", true)]
    [InlineData("official-blocked", false)]
    [InlineData("source-override", false)]
    [InlineData("package-override", false)]
    [InlineData("official-later", true)]
    public async Task MsBuildRetainsVersionAuthorityAndOfficialRules(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var (receipt, digest) = WriteLocalReceipt(fixture, "valid");
        var path = Path.Combine(fixture.Directory, "RELEASE-NOTES.md");
        File.WriteAllText(path, "## 2.0.1\n\n- Patch.\n\n## 2.0.0\n\n- Transition.\n");
        var recordedVersion = scenario is "official-transition" or "source-override" ? "2.0.0" : LocalCandidate;
        var project = WriteLocalNotesProject(fixture, LiveBlazor, recordedVersion,
            publishedFamily: scenario == "official-later", historicalPolicy: scenario == "official-blocked");
        var run = await RunLocalNotesTargetAsync(project, scenario, receipt, digest);
        Assert.True((run.ExitCode == 0) == accepted, run.Output);
        if (accepted) Assert.Contains(scenario == "official-transition" ? "- Transition." : "- Patch.", run.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("preparation", true)]
    [InlineData("local", true)]
    [InlineData("public", false)]
    [InlineData("conflicting", false)]
    [InlineData("dirty-local", false)]
    [InlineData("wrong-head", false)]
    [InlineData("unrelated", false)]
    public async Task LocalInspectionKeepsTheSourceAndModeGuards(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var (receipt, digest) = WriteLocalReceipt(fixture, "valid");
        var result = await RunInspectorFunctionsAsync($$"""
            $scenario = '{{scenario}}'
            function git {
                if (($args -join ' ') -cne 'merge-base --is-ancestor {{CorrectedSource}} candidate') { throw 'Incorrect ancestry request.' }
                $global:LASTEXITCODE = if ($scenario -eq 'unrelated') { 1 } else { 0 }
            }
            $publicMode = $scenario -in @('public','conflicting')
            $localMode = $scenario -in @('local','conflicting','dirty-local')
            $receipt = Get-InspectionLocalQualification {{Quote(receipt)}} '{{digest}}' '{{LocalCandidate}}' $publicMode
            $status = if ($scenario -eq 'dirty-local') { @(' M README.md') } else { @() }
            $head = if ($scenario -eq 'wrong-head') { 'different' } else { 'candidate' }
            Assert-ArtifactSource 'candidate' $head $status $localMode $publicMode
            Assert-LocalQualificationSource $receipt $head
            $kind = if ($localMode) {'LOCAL'} else {'Preparation'}
            $sourceState = [ordered]@{ ArtifactKind = $kind }
            $publication = [pscustomobject]@{ State='Published'; PublishedVersion='1.2.0' }
            $package = [ordered]@{ ArtifactKind = $kind; PublicationBaseline = $publication }
            Add-LocalQualificationProvenance $sourceState $receipt
            Add-LocalQualificationProvenance $package $receipt -IncludePredecessor
            if ($sourceState.ArtifactKind -cne $kind -or $package.ArtifactKind -cne $kind -or
                $sourceState.LocalQualificationReceiptSha256 -cne '{{digest}}' -or
                $package.LocalQualificationReceiptSha256 -cne $sourceState.LocalQualificationReceiptSha256 -or
                $sourceState.ReleaseNotesBasis -cne 'LocalPredecessor' -or $package.ReleaseNotesBasis -cne 'LocalPredecessor' -or
                $null -ne $sourceState.LocalPredecessor -or $package.LocalPredecessor.Version -cne '2.0.0' -or
                $package.PublicationBaseline.PublishedVersion -cne '1.2.0') { throw 'Incorrect provenance separation.' }
            """, historical: false, localPolicy: true);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    [Theory]
    [InlineData("accepted", true)]
    [InlineData("other-404", false)]
    [InlineData("auth", false)]
    [InlineData("server", false)]
    [InlineData("dns", false)]
    [InlineData("malformed", false)]
    [InlineData("empty", false)]
    [InlineData("divergent", false)]
    [InlineData("partial-2.0.0", false)]
    [InlineData("complete-2.0.0", false)]
    [InlineData("candidate-collision", false)]
    public async Task LocalPreflightRequiresTheExactOfficialSnapshot(string scenario, bool accepted)
    {
        var exercise = $$"""
            $scenario = '{{scenario}}'
            function Invoke-RestMethod($Uri, $StatusCodeVariable) {
                Set-Variable -Name $StatusCodeVariable -Value 200 -Scope 1
                $id = ($Uri -split '/')[-2]
                if ($scenario -eq 'dns') { throw [Net.Http.HttpRequestException]::new('DNS failure.') }
                if ($scenario -eq 'malformed') { return @{ unrelated = 'invalid' } }
                if ($scenario -eq 'empty') { return @{ versions = @() } }
                $status = switch ($scenario) { 'auth' { 403 } 'server' { 500 } default { 0 } }
                if ($scenario -eq 'other-404' -or ($id -eq $canvasBlazorId -and $scenario -ne 'complete-2.0.0')) { $status = 404 }
                if ($status) {
                    $response = [Net.Http.HttpResponseMessage]::new([Net.HttpStatusCode]$status)
                    throw [Microsoft.PowerShell.Commands.HttpResponseException]::new('HTTP failure.', $response)
                }
                $versions = if ($id -eq $canvasBlazorId) { @('2.0.0') } else { @('1.0.0','1.2.0') }
                if ($id -eq 'Inceptus.DiagramEngine.Contracts') {
                    if ($scenario -eq 'divergent') { $versions += '1.2.1' }
                    if ($scenario -eq 'partial-2.0.0') { $versions += '2.0.0' }
                    if ($scenario -eq 'candidate-collision') { $versions += '2.0.1' }
                }
                if ($scenario -eq 'complete-2.0.0' -and $id -ne $canvasBlazorId -and $id -ne $retiredBlazorId) { $versions += '2.0.0' }
                return @{ versions = $versions }
            }
            $indexes = @(Get-LocalQualificationOfficialIndexes $localQualification201)
            if ($indexes.Count -ne 8 -or ($indexes | Where-Object PackageId -ceq $canvasBlazorId).HttpStatus -cne '404') {
                throw 'Expected the scoped official snapshot.'
            }
            """;
        var result = await RunLocalPreflightFunctionsAsync(exercise);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    [Theory]
    [InlineData("verified", true)]
    [InlineData("manifest-missing", false)]
    [InlineData("manifest-duplicate", false)]
    [InlineData("manifest-preparation", false)]
    [InlineData("readback-extra", false)]
    [InlineData("readback-duplicate", false)]
    [InlineData("manifest-hash", false)]
    [InlineData("archive-hash", false)]
    [InlineData("archive-id", false)]
    [InlineData("archive-version", false)]
    [InlineData("archive-source", false)]
    [InlineData("archive-kind", false)]
    [InlineData("renamed-candidate", false)]
    [InlineData("partial-candidate", false)]
    public async Task LocalPreflightValidatesPredecessorAndCandidateDestination(string scenario, bool accepted)
    {
        using var fixture = new Fixture();
        var evidence = Path.Combine(fixture.Directory, "accepted.json");
        File.WriteAllText(evidence, "{\"accepted\":true}");
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(evidence))).ToLowerInvariant();
        var exercise = $$"""
            $scenario = '{{scenario}}'
            $expected = '{{hash}}'
            if ($scenario -eq 'manifest-hash') { $expected = '0' * 64 }
            if (-not (Read-AnchoredLocalEvidence {{Quote(evidence)}} $expected).accepted) { throw 'Accepted record was not read.' }
            $pins = $localQualification201
            $dir = {{Quote(fixture.Directory)}}
            $manifest = @(foreach ($id in $diagramEnginePackageIds) {
                [pscustomobject]@{ PackageId=$id; Version='2.0.0'; Commit=$pins.PredecessorCommit; ArtifactKind='LOCAL'
                    PreparationOnly=$false; WorkingTreeDirty=$false; NupkgSha256='a'*64; SnupkgSha256='a'*64 }
            })
            $readback = [pscustomobject]@{ head=$pins.PredecessorCommit; provenance='LOCAL'; feed=$dir
                archives=@(foreach ($id in $diagramEnginePackageIds) {
                    foreach ($kind in @('nupkg','snupkg')) {
                        [pscustomobject]@{ id=$id; kind=$kind; version='2.0.0'; file="$id.2.0.0.$kind"; feedEntry="$id.2.0.0.$kind"; sha256='a'*64 }
                    }
                })
            }
            switch ($scenario) {
                'manifest-missing' { $manifest = $manifest[0..5] }
                'manifest-duplicate' { $manifest[6] = $manifest[0] }
                'manifest-preparation' { $manifest[0].ArtifactKind = 'Preparation' }
                'readback-extra' { $readback.archives += $readback.archives[0] }
                'readback-duplicate' { $readback.archives[13] = $readback.archives[0] }
            }
            function Get-FileHash { [pscustomobject]@{ Hash = if ($scenario -eq 'archive-hash') {'b'*64} else {'a'*64} } }
            function Read-LocalArchiveIdentity($Path) {
                $name = [IO.Path]::GetFileName($Path)
                if ($name -eq 'renamed.nupkg' -or $name.EndsWith('.2.0.1.nupkg')) {
                    return [pscustomobject]@{ Id=$diagramEnginePackageIds[0]; Version='2.0.1'; Commit=$pins.CorrectedSourceCommit; IsSymbol=$false }
                }
                [pscustomobject]@{
                    Id = if($scenario -eq 'archive-id') {'Wrong.Id'} else {$name -replace '\.2\.0\.0\.[^.]+$',''}
                    Version = if($scenario -eq 'archive-version') {'2.0.1'} else {'2.0.0'}
                    Commit = if($scenario -eq 'archive-source') {'wrong'} else {$pins.PredecessorCommit}
                    IsSymbol = $scenario -ne 'archive-kind' -and $name.EndsWith('.snupkg')
                }
            }
            function Get-ChildItem {
                $name = switch ($scenario) {
                    'renamed-candidate' { 'renamed.nupkg' }
                    'partial-candidate' { "$($diagramEnginePackageIds[0]).2.0.1.nupkg" }
                    default { 'ordinary.2.0.0.nupkg' }
                }
                [pscustomobject]@{ Name=$name; FullName=(Join-Path $dir $name); Extension='.nupkg' }
            }
            $rows = @(Get-VerifiedLocalPredecessor $manifest $readback $dir $dir $pins)
            if ($rows.Count -ne 14) { throw 'Expected fourteen verified predecessors.' }
            Assert-EmptyLocalCandidateDestination $dir $pins
            $indexes = @(foreach ($id in $diagramEnginePackageIds + $retiredBlazorId) {
                [pscustomobject]@{ PackageId=$id; HttpStatus=if ($id -ceq $canvasBlazorId) {'404'} else {'200'}
                    LatestStableVersion=if ($id -ceq $canvasBlazorId) {''} else {'1.2.0'} }
            })
            $xml = New-LocalQualificationDocument $pins $rows $indexes '2026-12-12T20:40:02Z'
            $receiptFile = Join-Path $PSScriptRoot 'qualification.xml'
            [IO.File]::WriteAllText($receiptFile, $xml)
            $sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([IO.File]::ReadAllBytes($receiptFile))).ToLowerInvariant()
            $receipt = Read-LocalQualificationReceipt $receiptFile $sha256 '2.0.1'
            if ($receipt.Predecessor.Commit -cne $pins.PredecessorCommit) { throw 'Incorrect predecessor receipt.' }
            """;
        var result = await RunLocalPreflightFunctionsAsync(exercise);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
        Assert.Single(Directory.GetFiles(fixture.Directory));
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("primary-historical", false)]
    [InlineData("symbols-merged", false)]
    [InlineData("symbols-truncated", false)]
    [InlineData("primary-changed", false)]
    public async Task LocalInspectionRequiresExactNotesForBothNuspecs(string scenario, bool accepted)
    {
        var result = await RunInspectorFunctionsAsync($$"""
            $expected = "## 2.0.1`n`n- Accepted correction."
            $primary = if ('{{scenario}}' -eq 'primary-historical') { '## 2.0.0' }
                elseif ('{{scenario}}' -eq 'primary-changed') { $expected.Replace('Accepted', 'Changed') } else { $expected }
            $symbols = if ('{{scenario}}' -eq 'symbols-merged') { $expected + "`n## 2.0.0" }
                elseif ('{{scenario}}' -eq 'symbols-truncated') { '## 2.0.1' } else { $expected }
            Assert-PackageReleaseNotes 'primary' $primary $expected
            Assert-PackageReleaseNotes 'symbols' $symbols $expected
            """, historical: false);
        Assert.True((result.ExitCode == 0) == accepted, result.Output);
    }

    private static Task<(int ExitCode, string Output)> RunLocalPreflightFunctionsAsync(string exercise)
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, ".github/scripts/New-LocalQualificationReceipt.ps1"));
        var start = source.IndexOf("function Read-AnchoredLocalEvidence", StringComparison.Ordinal);
        var end = source.IndexOf("$pins = Read-LocalQualificationPolicy", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start);
        return RunInspectorFunctionsAsync(source[start..end] + Environment.NewLine +
            "$localQualification201 = Read-LocalQualificationPolicy" + Environment.NewLine + exercise,
            historical: false, localPolicy: true);
    }

    private static void WriteSyntheticLocalPolicy(Fixture fixture)
    {
        var directory = Path.Combine(fixture.Directory, "eng", "development");
        Directory.CreateDirectory(directory);
        new XElement("LocalQualification201",
            new XAttribute("CandidateVersion", LocalCandidate),
            new XAttribute("CorrectedSourceCommit", CorrectedSource),
            new XAttribute("PredecessorVersion", "2.0.0"),
            new XAttribute("PredecessorCommit", LocalPredecessorSource),
            new XAttribute("ManifestSha256", LocalManifestHash),
            new XAttribute("FeedReadbackSha256", LocalReadbackHash))
            .Save(Path.Combine(directory, "LocalQualification201.xml"));
    }

    private static (string Path, string Digest) WriteLocalReceipt(Fixture fixture, string scenario)
    {
        var predecessor = new XElement("Predecessor", new XAttribute("Version", "2.0.0"), new XAttribute("ArtifactKind", "LOCAL"),
            new XAttribute("Commit", LocalPredecessorSource),
            new XAttribute("ManifestSha256", LocalManifestHash),
            new XAttribute("FeedReadbackSha256", LocalReadbackHash),
            from id in LiveFamily
            from kind in LocalArchiveKinds
            select new XElement("Archive", new XAttribute("PackageId", id), new XAttribute("Kind", kind), new XAttribute("Sha256", new string('a', 64))));
        var preflight = new XElement("Preflight", new XAttribute("VerifiedUtc", "2026-12-12T20:40:02Z"),
            new XAttribute("OfficialCandidateBoundary", "2.0.0"), new XAttribute("LocalCandidateArchiveCount", "0"),
            LiveFamily.Append(RetiredBlazor).Select(id =>
                new XElement("OfficialIndex", new XAttribute("PackageId", id), new XAttribute("HttpStatus", id == LiveBlazor ? "404" : "200"),
                    new XAttribute("LatestStableVersion", id == LiveBlazor ? "" : "1.2.0"))));
        var root = new XElement("LocalQualificationReceipt", new XAttribute("SchemaVersion", "1"), new XAttribute("Kind", "LOCAL"),
            new XAttribute("CandidateVersion", LocalCandidate), new XAttribute("CorrectedSourceCommit", CorrectedSource), predecessor, preflight);
        var firstArchive = predecessor.Elements("Archive").First();
        switch (scenario)
        {
            case "schema": root.SetAttributeValue("SchemaVersion", "2"); break;
            case "non-local": root.SetAttributeValue("Kind", "PUBLIC"); break;
            case "wrong-predecessor": predecessor.SetAttributeValue("Commit", CorrectedSource); break;
            case "wrong-source": root.SetAttributeValue("CorrectedSourceCommit", LocalPredecessorSource); break;
            case "wrong-candidate": root.SetAttributeValue("CandidateVersion", "2.0.2"); break;
            case "wrong-manifest": predecessor.SetAttributeValue("ManifestSha256", new string('b', 64)); break;
            case "archive-missing": firstArchive.Remove(); break;
            case "archive-duplicate":
                predecessor.Elements("Archive").Last().ReplaceWith(new XElement(firstArchive));
                break;
            case "archive-extra-field": firstArchive.SetAttributeValue("Unexpected", "field"); break;
            case "archive-hash": firstArchive.SetAttributeValue("Sha256", "bad"); break;
            case "wrong-index": preflight.Elements().Last().SetAttributeValue("HttpStatus", "404"); break;
            case "timestamp": preflight.SetAttributeValue("VerifiedUtc", "invalid"); break;
        }
        var path = Path.Combine(fixture.Directory, "qualification.xml");
        var xml = root.ToString();
        if (scenario == "doctype") xml = "<!DOCTYPE LocalQualificationReceipt [<!ENTITY x SYSTEM 'file:///unread'>]>" + xml;
        if (scenario == "xml") xml = xml[..^1];
        File.WriteAllText(path, xml, scenario == "utf16" ? Encoding.Unicode : Encoding.UTF8);
        var digest = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        if (scenario == "tampered") File.AppendAllText(path, "\n");
        return (path, digest);
    }

    private static string WriteLocalNotesProject(
        Fixture fixture, string packageId, string version, bool publishedFamily = false, bool historicalPolicy = false)
    {
        var props = XDocument.Load(Path.Combine(RepositoryRoot, "Directory.Build.props"));
        props.Descendants("Version").Single().Value = version;
        if (version == "2.0.0" || publishedFamily || historicalPolicy)
            props.Descendants("Public2xFirstVersion").Single().Value = "2.0.0";
        WriteSyntheticLocalPolicy(fixture);
        if (publishedFamily)
        {
            foreach (var row in props.Descendants("PublicationBaselinePackage"))
            {
                row.SetAttributeValue("State", "Published");
                row.SetAttributeValue("PublishedVersion", "2.0.0");
            }
        }
        props.Save(Path.Combine(fixture.Directory, "Directory.Build.props"));
        File.Copy(Path.Combine(RepositoryRoot, "Directory.Build.targets"), Path.Combine(fixture.Directory, "Directory.Build.targets"));
        var project = new XElement("Project",
            new XElement("Import", new XAttribute("Project", "Directory.Build.props")),
            new XElement("PropertyGroup", new XElement("IsPackable", "true"), new XElement("PackageId", packageId), new XElement("PackageVersion", "$(Version)")),
            new XElement("Import", new XAttribute("Project", "Directory.Build.targets")));
        var path = Path.Combine(fixture.Directory, "notes.proj");
        project.Save(path);
        return path;
    }

    private static Task<(int ExitCode, string Output)> RunLocalNotesTargetAsync(string project, string scenario, string receipt, string digest)
    {
        var args = new List<string> { "msbuild", project, "-t:SetPackageReleaseNotes", "-getProperty:PackageReleaseNotes", "-nologo", "-v:quiet" };
        if (!scenario.StartsWith("official-", StringComparison.Ordinal))
        {
            if (scenario != "hash-only") args.Add("-p:LocalQualificationReceipt=" + receipt);
            if (scenario != "path-only") args.Add("-p:LocalQualificationReceiptSha256=" + digest);
            if (scenario == "source-override") args.Add("-p:Version=2.0.1");
            if (scenario == "package-override") args.Add("-p:PackageVersion=2.0.0");
        }
        return RunProcessAsync("dotnet", args.ToArray());
    }
}
