[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDirectory,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$Commit,
    [switch]$RequireSourceLink,
    [switch]$ForLocalDistribution,
    [string]$LocalQualificationReceipt,
    [string]$LocalQualificationReceiptSha256
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseNotes.ps1')
# Release-artifact inspection only; canonical suites run separately in the workflows.
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
public sealed class EmbeddedSourceInspection
{
    public string Document { get; set; }
    public string RecordKind { get; set; }
    public bool Compressed { get; set; }
    public int Length { get; set; }
    public string ChecksumAlgorithm { get; set; }
    public string Checksum { get; set; }
    public string[] ForbiddenPaths { get; set; }
}
public static class ReleaseSymbols
{
    // Source directives contain file names, not application strings. Outside those directives,
    // inspect only absolute paths with source-file extensions; URLs and /_/ maps are not local paths.
    private static readonly Regex SourceDirective = new Regex(@"^\s*#\s*(?:line\b|pragma\s+checksum\b)");
    private static readonly Regex QuotedText = new Regex("\"(?<path>[^\"]*)\"");
    private static readonly Regex SourcePath = new Regex(
        @"(?<![\w:/\\])(?:file://|[A-Za-z]:[\\/]|\\\\(?=\S)|/(?=[^/\s]))[^\""'\r\n<>]*?\.(?:cshtml|razor|cs|vb|fs|fsx)(?=$|[\""'\s,;)\]])",
        RegexOptions.IgnoreCase);

    private static bool IsLocalAbsolutePath(string path)
    {
        // This is deliberately independent of the inspector host OS and checkout root.
        if (path.StartsWith("/_/", StringComparison.Ordinal)) return false;
        if (Regex.IsMatch(path, @"^[A-Za-z][A-Za-z0-9+.-]*://"))
            return path.StartsWith("file://", StringComparison.OrdinalIgnoreCase);
        return path.StartsWith("/", StringComparison.Ordinal) ||
            path.StartsWith(@"\\", StringComparison.Ordinal) || Regex.IsMatch(path, @"^[A-Za-z]:[\\/]");
    }

    public static string[] ForbiddenSourcePaths(string source)
    {
        var findings = new List<string>();
        using var lines = new StringReader(source);
        string line;
        var number = 0;
        while ((line = lines.ReadLine()) != null)
        {
            number++;
            var directive = SourceDirective.IsMatch(line);
            var matches = directive ? QuotedText.Matches(line) : SourcePath.Matches(line);
            foreach (Match match in matches)
            {
                var path = directive ? match.Groups["path"].Value : match.Value;
                if (IsLocalAbsolutePath(path))
                    findings.Add($"line {number}, {(directive ? "source directive" : "source-path literal/comment/attribute")}: {path}");
            }
        }
        return findings.ToArray();
    }

    public static byte[] DecodeEmbeddedSource(byte[] blob)
    {
        if (blob.Length < 4) throw new InvalidDataException("Truncated EmbeddedSource header.");
        var length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob);
        if (length < 0) throw new InvalidDataException("Negative EmbeddedSource length.");
        if (length == 0) return blob.Skip(4).ToArray();
        using var compressed = new MemoryStream(blob, 4, blob.Length - 4);
        using var inflater = new DeflateStream(compressed, CompressionMode.Decompress);
        using var result = new MemoryStream();
        inflater.CopyTo(result);
        if (result.Length != length) throw new InvalidDataException("EmbeddedSource decompressed length mismatch.");
        return result.ToArray();
    }

    public static EmbeddedSourceInspection[] EmbeddedSources(byte[] pdb)
    {
        var kind = new Guid("0e8a571b-6926-466e-b4ad-8ab04611f5fe");
        var sha1 = new Guid("ff1816ec-aa5e-4d10-87f7-6f4963833460");
        var sha256 = new Guid("8829d00f-11b8-4213-878b-770e8597ac16");
        using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb));
        var reader = provider.GetMetadataReader();
        var result = new List<EmbeddedSourceInspection>();
        foreach (var handle in reader.Documents)
        {
            var document = reader.GetDocument(handle);
            var name = reader.GetString(document.Name);
            var records = reader.GetCustomDebugInformation(handle)
                .Select(item => reader.GetCustomDebugInformation(item))
                .Where(item => reader.GetGuid(item.Kind) == kind).ToArray();
            if (records.Length > 1) throw new InvalidDataException($"Competing EmbeddedSource records: {name}");
            if (records.Length == 0) continue;
            var blob = reader.GetBlobBytes(records[0].Value);
            var bytes = DecodeEmbeddedSource(blob);
            var algorithm = reader.GetGuid(document.HashAlgorithm);
            var actual = algorithm == sha256 ? SHA256.HashData(bytes) : algorithm == sha1 ? SHA1.HashData(bytes) :
                throw new InvalidDataException($"Unsupported EmbeddedSource checksum algorithm: {name}");
            if (!actual.SequenceEqual(reader.GetBlobBytes(document.Hash)))
                throw new InvalidDataException($"EmbeddedSource checksum mismatch: {name}");
            using var textReader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true), true);
            result.Add(new EmbeddedSourceInspection {
                Document = name, RecordKind = kind.ToString(), Compressed = BitConverter.ToInt32(blob, 0) != 0,
                Length = bytes.Length, ChecksumAlgorithm = algorithm.ToString(), Checksum = Convert.ToHexString(actual).ToLowerInvariant(),
                ForbiddenPaths = ForbiddenSourcePaths(textReader.ReadToEnd())
            });
        }
        return result.ToArray();
    }

    public static string[] Documents(byte[] pdb)
    {
        using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb));
        var reader = provider.GetMetadataReader();
        return reader.Documents.Select(handle => reader.GetString(reader.GetDocument(handle).Name)).ToArray();
    }

    public static bool SourceMatches(byte[] pdb, string name, byte[] source)
    {
        using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb));
        var reader = provider.GetMetadataReader();
        var document = reader.Documents.Select(handle => reader.GetDocument(handle))
            .Single(item => reader.GetString(item.Name) == name);
        var algorithm = reader.GetGuid(document.HashAlgorithm);
        var actual = algorithm == new Guid("8829d00f-11b8-4213-878b-770e8597ac16") ? SHA256.HashData(source) :
            algorithm == new Guid("ff1816ec-aa5e-4d10-87f7-6f4963833460") ? SHA1.HashData(source) :
            throw new InvalidDataException($"Unsupported source checksum algorithm: {name}");
        return actual.SequenceEqual(reader.GetBlobBytes(document.Hash));
    }

    public static string[] ResourceNames(byte[] assembly)
    {
        using var pe = new PEReader(new MemoryStream(assembly));
        var reader = pe.GetMetadataReader();
        return reader.ManifestResources.Select(handle => reader.GetString(reader.GetManifestResource(handle).Name)).ToArray();
    }

    public static byte[] Resource(byte[] assembly, string name)
    {
        using var pe = new PEReader(new MemoryStream(assembly));
        var reader = pe.GetMetadataReader();
        var resource = reader.ManifestResources.Select(handle => reader.GetManifestResource(handle))
            .Single(entry => reader.GetString(entry.Name) == name);
        if (!resource.Implementation.IsNil) throw new InvalidDataException("Expected embedded resource.");
        var block = pe.GetSectionData(pe.PEHeaders.CorHeader.ResourcesDirectory.RelativeVirtualAddress)
            .GetReader((int)resource.Offset, pe.PEHeaders.CorHeader.ResourcesDirectory.Size - (int)resource.Offset);
        return block.ReadBytes(block.ReadInt32());
    }

    public static string Inspect(byte[] pdb, byte[] assembly)
    {
        using var provider = MetadataReaderProvider.FromPortablePdbStream(new MemoryStream(pdb));
        var reader = provider.GetMetadataReader();
        using var pe = new PEReader(new MemoryStream(assembly));
        var codeView = pe.ReadCodeViewDebugDirectoryData(pe.ReadDebugDirectory().Single(
            entry => entry.Type == DebugDirectoryEntryType.CodeView));
        if (new Guid(reader.DebugMetadataHeader.Id.Take(16).ToArray()) != codeView.Guid)
            throw new InvalidDataException("Portable PDB does not match its assembly.");
        var links = reader.GetCustomDebugInformation(EntityHandle.ModuleDefinition)
            .Where(handle => reader.GetGuid(reader.GetCustomDebugInformation(handle).Kind) ==
                new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A"))
            .Select(handle => Encoding.UTF8.GetString(
                reader.GetBlobBytes(reader.GetCustomDebugInformation(handle).Value))).ToArray();
        if (links.Length > 1) throw new InvalidDataException("Competing Source Link records.");
        return links.SingleOrDefault() ?? "";
    }

    public static void AssertAssemblyIdentity(byte[] assembly, string name, string version)
    {
        using var pe = new PEReader(new MemoryStream(assembly));
        var reader = pe.GetMetadataReader();
        var definition = reader.GetAssemblyDefinition();
        if (reader.GetString(definition.Name) != name || definition.Version != new Version(version + ".0"))
            throw new InvalidDataException("Unexpected assembly identity: " + name);
        foreach (var handle in reader.AssemblyReferences)
            if (reader.GetString(reader.GetAssemblyReference(handle).Name).StartsWith("Inceptus.DocumentEngine.", StringComparison.Ordinal))
                throw new InvalidDataException("Legacy engine assembly reference: " + name);
        foreach (var handle in reader.TypeDefinitions)
            if (reader.GetString(reader.GetTypeDefinition(handle).Namespace).StartsWith("Inceptus.DocumentEngine.", StringComparison.Ordinal))
                throw new InvalidDataException("Legacy engine type namespace: " + name);
    }
}
'@ -ReferencedAssemblies @('System.Reflection.Metadata', 'System.Collections.Immutable', 'System.Collections', 'System.Linq', 'System.IO.Compression', 'System.Security.Cryptography', 'System.Text.RegularExpressions', 'System.Text.Encoding.Extensions', 'System.Memory')

function Read-EntryBytes($Zip, [string]$Name) {
    $entry = $Zip.GetEntry($Name)
    if ($null -eq $entry) { throw "Missing entry: $Name" }
    $stream = $entry.Open()
    $memory = [IO.MemoryStream]::new()
    try { $stream.CopyTo($memory); return ,$memory.ToArray() }
    finally { $stream.Dispose(); $memory.Dispose() }
}
function Read-EntryText($Zip, [string]$Name) {
    [Text.Encoding]::UTF8.GetString((Read-EntryBytes $Zip $Name))
}
function Require([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
$repository = 'https://github.com/INCEPTUS-LABS/DiagramEngine'
$edges = [ordered]@{
    'Inceptus.DiagramEngine.Contracts' = @()
    'Inceptus.DiagramEngine.Runtime' = @('Inceptus.DiagramEngine.Contracts')
    'Inceptus.DiagramEngine.Bpmn' = @('Inceptus.DiagramEngine.Contracts', 'Inceptus.DiagramEngine.Organizational')
    'Inceptus.DiagramEngine.Organizational' = @('Inceptus.DiagramEngine.Contracts')
    'Inceptus.DiagramEngine.Canvas2D' = @('Inceptus.DiagramEngine.Contracts', 'Inceptus.DiagramEngine.Runtime')
    'Inceptus.DiagramEngine.Blazor' = @('Inceptus.DiagramEngine.Contracts', 'Inceptus.DiagramEngine.Canvas2D')
    'Inceptus.Bpmn.Integration' = @('Inceptus.DiagramEngine.Bpmn', 'Inceptus.DiagramEngine.Canvas2D', 'Inceptus.DiagramEngine.Contracts', 'Inceptus.DiagramEngine.Organizational', 'Inceptus.DiagramEngine.Runtime')
}
$family = @($edges.Keys)
function Assert-PackageInventory([string]$Directory, [string]$ExpectedVersion) {
    foreach ($extension in @('nupkg', 'snupkg')) {
        $actual = @(Get-ChildItem -LiteralPath $Directory -File -Filter "*.$extension" | ForEach-Object Name | Sort-Object)
        $expected = @($family | ForEach-Object { "$_.$ExpectedVersion.$extension" } | Sort-Object)
        Require (($actual -join ',') -ceq ($expected -join ',')) "Expected exactly the seven $extension identities at version $ExpectedVersion; missing, unexpected, duplicate or mixed-version archive."
    }
}
function Assert-PackageDependencies([string]$Id, $Metadata, [string]$ExpectedVersion) {
    $groups = @($Metadata.dependencies.group)
    Require ($groups.Count -eq 1 -and $groups[0].targetFramework -ceq 'net10.0') "Framework: $Id"
    Require ($null -eq $Metadata.dependencies.dependency) "Ungrouped dependencies: $Id"
    $dependencies = @($groups[0].dependency | Where-Object { $null -ne $_ })
    $external = if ($Id -ceq 'Inceptus.DiagramEngine.Canvas2D') { @('Microsoft.JSInterop') } elseif ($Id -ceq 'Inceptus.DiagramEngine.Blazor') { @('Microsoft.JSInterop', 'Microsoft.AspNetCore.Components.Web') } else { @() }
    $expectedIds = @($edges[$Id]) + $external
    Require ((@($dependencies.id | Sort-Object) -join ',') -ceq (@($expectedIds | Sort-Object) -join ',')) "Dependency identities: $Id"
    foreach ($dependency in $dependencies) {
        $range = if ($family -ccontains $dependency.id) { "[$ExpectedVersion]" } else { '10.0.16' }
        Require ($dependency.version -ceq $range) "Dependency range: $Id -> $($dependency.id)"
    }
}
function Assert-PackageReleaseNotes([string]$Id, [string]$Actual, [string]$Expected) {
    Require (-not [string]::IsNullOrWhiteSpace($Actual) -and $Actual.Length -le 35000) "Release notes metadata length: $Id"
    Require ($Actual -ceq $Expected) "Cumulative release notes metadata: $Id"
}
function Assert-BundledReleaseNotes([string]$Id, $Zip, [byte[]]$Expected) {
    $notes = Read-EntryBytes $Zip 'RELEASE-NOTES.md'
    Require ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($notes)) -ceq
        [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Expected))) "Document bytes: $Id/RELEASE-NOTES.md"
}
function Assert-IntegrationResources([byte[]]$Assembly) {
    $resources = @('Bpmn202ImportProfile.xml', 'Bpmn202ImportProfile.xsd', 'Schemas/BPMN20.xsd', 'Schemas/Semantic.xsd', 'Schemas/BPMNDI.xsd', 'Schemas/DC.xsd', 'Schemas/DI.xsd')
    foreach ($resource in $resources) {
        $name = 'Inceptus.Bpmn.Integration.' + $resource.Replace('/', '.')
        $bytes = [ReleaseSymbols]::Resource($Assembly, $name)
        $expected = [IO.File]::ReadAllBytes((Join-Path $PWD "src/Inceptus.Bpmn.Integration/$resource"))
        Require ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ceq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($expected))) "Embedded Integration resource: $name"
    }
}
function Assert-ArtifactSource([string]$ExpectedCommit, [string]$ActualHead, [string[]]$Status, [bool]$Local, [bool]$Public) {
    Require (-not ($Local -and $Public)) 'LOCAL and PUBLIC inspection modes are mutually exclusive.'
    Require ($ActualHead -ceq $ExpectedCommit) 'Artifact source HEAD differs from the checkout.'
    Require (-not ($Local -or $Public) -or $Status.Count -eq 0) 'Distribution requires a clean checkout.'
}
function Get-InspectionLocalQualification([string]$Path, [string]$Sha256, [string]$Version, [bool]$Public) {
    Require (-not $Public) 'PUBLIC inspection does not accept LOCAL qualification inputs.'
    return Read-LocalQualificationReceipt $Path $Sha256 $Version
}
function Assert-LocalQualificationSource($Qualification, [string]$Head) {
    git merge-base --is-ancestor $Qualification.CorrectedSourceCommit $Head
    Require ($LASTEXITCODE -eq 0) 'LOCAL source HEAD does not descend from the corrected source base.'
}
function Add-LocalQualificationProvenance($Record, $Qualification, [switch]$IncludePredecessor) {
    if ($null -eq $Qualification) { return }
    $Record.ReleaseNotesBasis = 'LocalPredecessor'
    $Record.LocalQualificationReceiptSha256 = $Qualification.Sha256
    if ($IncludePredecessor) { $Record.LocalPredecessor = $Qualification.Predecessor }
}
function Assert-StaticWebAssets([string]$Id, $Zip) {
    $assets = switch -CaseSensitive ($Id) {
        'Inceptus.DiagramEngine.Canvas2D' { 'inceptus.canvas2d.js'; 'inceptus.surface.js' }
        'Inceptus.DiagramEngine.Blazor' { 'inceptus.diagramCanvas.js'; 'fonts/DejaVuSans-2.37.ttf'; 'fonts/DejaVuSans-LICENSE.txt' }
    }
    $expected = @($assets | ForEach-Object { "staticwebassets/$_" } | Sort-Object)
    $actual = @($Zip.Entries.FullName | Where-Object { $_ -clike 'staticwebassets/*' -and -not $_.EndsWith('/') } | Sort-Object)
    Require (($actual -join ',') -ceq ($expected -join ',')) "Static asset inventory: $Id"
    foreach ($asset in $assets) {
        $bytes = Read-EntryBytes $Zip "staticwebassets/$asset"
        $source = [IO.File]::ReadAllBytes((Join-Path $PWD "src/$Id/wwwroot/$asset"))
        Require ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ceq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($source))) "Static asset content: $Id/$asset"
    }
}
Require ($Commit -cmatch '^[0-9a-f]{40}$') 'Expected an actual full Git commit.'
$configuration = [xml][IO.File]::ReadAllText((Join-Path $PWD 'Directory.Build.props'))
$sourceVersion = $configuration.Project.PropertyGroup.Version
Require ($Version -ceq $sourceVersion) 'Package version differs from Directory.Build.props.'
$baselinePackages = @($configuration.Project.ItemGroup.PublicationBaselinePackage | ForEach-Object {
    [pscustomobject]@{ PackageId = $_.Include; State = $_.State; PublishedVersion = [string]$_.PublishedVersion }
})
$qualification = $null
if ($PSBoundParameters.ContainsKey('LocalQualificationReceipt') -or $PSBoundParameters.ContainsKey('LocalQualificationReceiptSha256')) {
    $qualification = Get-InspectionLocalQualification $LocalQualificationReceipt $LocalQualificationReceiptSha256 $Version ([bool]$RequireSourceLink)
}
$firstPublic = Get-RecordedPublicFirstVersion $configuration
if ($null -eq $qualification) { Assert-PublicationBaseline $Version $baselinePackages $firstPublic }
else { Assert-LocalQualificationOfficialBaseline $baselinePackages }
$isFirstPublicPatch = $null -eq $qualification -and $Version -ceq '2.0.1' -and $firstPublic -eq [version]'2.0.1'
$actualHead = git rev-parse HEAD
Require ($LASTEXITCODE -eq 0) 'Could not resolve source HEAD.'
$workingTreeStatus = @(git status --porcelain=v1 --untracked-files=all)
Require ($LASTEXITCODE -eq 0) 'Could not inspect working-tree state.'
Assert-ArtifactSource $Commit $actualHead $workingTreeStatus ([bool]$ForLocalDistribution) ([bool]$RequireSourceLink)
if ($null -ne $qualification) { Assert-LocalQualificationSource $qualification $actualHead }
$artifactKind = if ($RequireSourceLink) { 'PUBLIC' } elseif ($ForLocalDistribution) { 'LOCAL' } else { 'Preparation' }
$sourceFiles = @(git -c core.quotepath=false ls-files --cached --others --exclude-standard | Sort-Object -Unique)
Require ($LASTEXITCODE -eq 0) 'Could not enumerate source inventory.'
$sourceInventory = @($sourceFiles | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | ForEach-Object {
    [ordered]@{ Path = $_; Sha256 = (Get-FileHash -LiteralPath $_ -Algorithm SHA256).Hash.ToLowerInvariant() }
})
Assert-PackageInventory $PackageDirectory $Version
$sourceManifest = Join-Path $PackageDirectory 'source-state.json'
$sourceState = [ordered]@{ ArtifactKind = $artifactKind; SourceHead = $Commit; WorkingTreeDirty = $workingTreeStatus.Count -gt 0; GitStatus = $workingTreeStatus; Files = $sourceInventory }
if ($isFirstPublicPatch) {
    $sourceState.Public2xFirstVersion = $firstPublic.ToString()
    $sourceState.ReleaseNotesBasis = 'PublicFirst2x'
}
Add-LocalQualificationProvenance $sourceState $qualification
$sourceState | ConvertTo-Json -Depth 5 | Set-Content $sourceManifest
$sourceManifestHash = (Get-FileHash $sourceManifest -Algorithm SHA256).Hash.ToLowerInvariant()
if ($RequireSourceLink) {
    $trackedSources = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    git -c core.quotepath=false ls-files | ForEach-Object { [void]$trackedSources.Add($_) }
    Require ($LASTEXITCODE -eq 0) 'Could not enumerate committed source files.'
}
Assert-PackageInventory $PackageDirectory $Version
$releaseNotesPath = Join-Path $PWD 'RELEASE-NOTES.md'
$releaseNotesText = [IO.File]::ReadAllText($releaseNotesPath)
$releaseNotesBytes = [IO.File]::ReadAllBytes($releaseNotesPath)
$records = foreach ($id in $family) {
    $baseline = $baselinePackages | Where-Object { $_.PackageId -ceq $id }
    $expectedReleaseNotes = if ($null -eq $qualification) {
        Get-CumulativeReleaseNotes $releaseNotesText $Version $baseline $firstPublic
    } else {
        Select-ReleaseNotesSections $releaseNotesText ([version]$Version) ([version]$qualification.Predecessor.Version)
    }
    $archive = Join-Path $PackageDirectory "$id.$Version.nupkg"
    $symbolArchive = Join-Path $PackageDirectory "$id.$Version.snupkg"
    $zip = [IO.Compression.ZipFile]::OpenRead($archive)
    $symbolZip = [IO.Compression.ZipFile]::OpenRead($symbolArchive)
    try {
        [xml]$nuspec = (Read-EntryText $zip "$id.nuspec").TrimStart([char]0xFEFF)
        [xml]$symbolSpec = (Read-EntryText $symbolZip "$id.nuspec").TrimStart([char]0xFEFF)
        $metadata = $nuspec.package.metadata
        Require ($metadata.id -ceq $id -and $metadata.version -ceq $Version) "Package identity: $id"
        Require ($symbolSpec.package.metadata.id -ceq $id -and $symbolSpec.package.metadata.version -ceq $Version) "Symbol identity: $id"
        Require ($symbolSpec.package.metadata.packageTypes.packageType.name -ceq 'SymbolsPackage') "Symbol type: $id"
        Require ($metadata.repository.url -ceq $repository -and $metadata.repository.type -ceq 'git' -and $metadata.repository.commit -ceq $Commit) "Repository provenance: $id"
        Require ($symbolSpec.package.metadata.repository.url -ceq $repository -and $symbolSpec.package.metadata.repository.type -ceq 'git' -and $symbolSpec.package.metadata.repository.commit -ceq $Commit) "Symbol repository provenance: $id"
        Require ($metadata.license.type -ceq 'expression' -and $metadata.license.InnerText -ceq 'MIT') "MIT metadata: $id"
        Require ($metadata.copyright -ceq 'Copyright (c) 2026 Inceptus Robert Prokopczuk') "Copyright: $id"
        Require ($metadata.projectUrl -ceq 'https://inceptus.online/bpmn/editor/') "Project URL: $id"
        Require ($symbolSpec.package.metadata.projectUrl -ceq 'https://inceptus.online/bpmn/editor/') "Symbol project URL: $id"
        Require ($metadata.readme -ceq 'README.md') "README metadata: $id"
        Assert-PackageReleaseNotes $id $metadata.releaseNotes $expectedReleaseNotes
        Assert-PackageReleaseNotes "$id symbols" $symbolSpec.package.metadata.releaseNotes $expectedReleaseNotes
        Assert-BundledReleaseNotes $id $zip $releaseNotesBytes
        foreach ($document in @('README.md', 'LICENSE', 'THIRD-PARTY-NOTICES.md')) {
            $actual = Read-EntryText $zip $document
            Require ($actual -ceq [IO.File]::ReadAllText((Join-Path $PWD $document))) "Document content: $id/$document"
        }
        Require ((Read-EntryText $zip 'README.md').Contains('https://bpmn-editor.inceptus.online')) "Application URL: $id"
        Assert-PackageDependencies $id $metadata $Version
        $dependencies = @($metadata.dependencies.group.dependency | Where-Object { $null -ne $_ })
        $dllName = "lib/net10.0/$id.dll"
        $pdbName = "lib/net10.0/$id.pdb"
        $dll = Read-EntryBytes $zip $dllName
        $pdb = Read-EntryBytes $symbolZip $pdbName
        [ReleaseSymbols]::AssertAssemblyIdentity($dll, $id, $Version)
        Require (@($zip.Entries.FullName | Where-Object { $_ -match '(?i)\.pdb$' }).Count -eq 0) "PDB leaked into primary package: $id"
        $sourceLinkText = [ReleaseSymbols]::Inspect($pdb, $dll)
        $embeddedSources = [ReleaseSymbols]::EmbeddedSources($pdb)
        $leaks = @($embeddedSources | Where-Object { $_.ForbiddenPaths.Length -gt 0 })
        if ($leaks.Count -gt 0) {
            $details = $leaks | ForEach-Object { "$($_.Document): $($_.ForbiddenPaths.Length) occurrence(s); $($_.ForbiddenPaths[0])" }
            throw "EmbeddedSource contains machine-specific source paths: $id`n$($details -join "`n")"
        }
        $documents = [ReleaseSymbols]::Documents($pdb)
        $unmapped = @($documents | Where-Object { -not $_.StartsWith('/_/', [StringComparison]::Ordinal) })
        Require ($unmapped.Count -eq 0) "Unmapped PDB document paths: $id $($unmapped -join ', ')"
        Require (@($documents | Where-Object { $_.StartsWith("/_/src/$id/") }).Count -gt 0) "Missing package source documents: $id"
        foreach ($document in $documents) {
            if ($embeddedSources.Document -ccontains $document) { continue }
            $relative = $document.Substring(3)
            Require (Test-Path -LiteralPath $relative -PathType Leaf) "PDB source is missing from the inspected working tree: $id $document"
            $source = [IO.File]::ReadAllBytes((Join-Path $PWD $relative))
            Require ([ReleaseSymbols]::SourceMatches($pdb, $document, $source)) "Authored source checksum mismatch: $id $document"
        }
        if ($RequireSourceLink) {
            Require (-not [string]::IsNullOrWhiteSpace($sourceLinkText)) "Missing Source Link: $id"
            $links = ($sourceLinkText | ConvertFrom-Json -AsHashtable).documents
            Require ($links.ContainsKey('/_/*')) "Source Link does not cover deterministic source paths: $id"
            $documents = [ReleaseSymbols]::Documents($pdb)
            $unmapped = @($documents | Where-Object { -not $_.StartsWith('/_/', [StringComparison]::Ordinal) })
            Require ($unmapped.Count -eq 0) "Unmapped PDB document paths: $id $($unmapped -join ', ')"
            Require (@($documents | Where-Object { $_.StartsWith("/_/src/$id/") }).Count -gt 0) "Missing package source documents: $id"
            foreach ($url in $links.Values) {
                Require ($url -ceq "https://raw.githubusercontent.com/INCEPTUS-LABS/DiagramEngine/$Commit/*") "Unexpected Source Link target: $id"
            }
            foreach ($document in $documents) {
                if ($embeddedSources.Document -ccontains $document) { continue }
                $relative = $document.Substring(3)
                Require ($trackedSources.Contains($relative)) "Non-embedded PDB source is not in the committed tree: $id $document"
                $source = [IO.File]::ReadAllBytes((Join-Path $PWD $relative))
                Require ([ReleaseSymbols]::SourceMatches($pdb, $document, $source)) "Authored source checksum mismatch: $id $document"
            }
        }
        $entries = @($zip.Entries.FullName)
        Require (@($entries | Where-Object { $_ -match '(?i)(^|/)(bin|obj|tests|demo|\.git)/|\.csproj$|\.user$|UnitTests|IntegrationTests|Inceptus\.DocumentEngine\.Blazor\.(dll|pdb)' }).Count -eq 0) "Unexpected package content: $id"
        $actualAssemblies = @($entries | Where-Object { $_ -match '(?i)\.dll$' })
        Require ($actualAssemblies.Count -eq 1 -and $actualAssemblies[0] -ceq $dllName) "Unexpected assembly set: $id"
        Require (@($symbolZip.Entries.FullName | Where-Object { $_ -match '(?i)\.(dll|pdb)$' }).Count -eq 1) "Unexpected symbol assembly set: $id"
        Require (@($entries | Where-Object {
            $_ -match '(?i)Bpmn\.Blazor|ModelerStrings|Inceptus\.DiagramEngine\.Demo|\.bundle\.scp\.css$|(?:inceptus\.presentation|inceptus\.documents|editorWorkspace|published-shell)\.js$'
        }).Count -eq 0) "Retired or application-owned assets: $id"
        $retiredResources = @([ReleaseSymbols]::ResourceNames($dll) | Where-Object {
            $_ -match '(?i)ModelerStrings|\.Publishing\.(index\.html|styles\.css)$|published-shell'
        })
        Require ($retiredResources.Count -eq 0) "Retired embedded application resources: $id"
        Assert-StaticWebAssets $id $zip
        if ($id -ceq 'Inceptus.Bpmn.Integration') { Assert-IntegrationResources $dll }
        if ($id -ceq 'Inceptus.DiagramEngine.Canvas2D') {
            $asset = 'inceptus.publish.js'
            $bytes = [ReleaseSymbols]::Resource($dll, "Inceptus.DiagramEngine.Canvas2D.Publishing.$asset")
            $expected = [IO.File]::ReadAllBytes((Join-Path $PWD "src/$id/Publishing/Assets/$asset"))
            Require ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)) -ceq [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($expected))) "Embedded Publish asset: $asset"
        }
        $record = [ordered]@{
            PackageId = $id; Version = $Version; Commit = $Commit
            ArtifactKind = $artifactKind
            PreparationOnly = $artifactKind -ceq 'Preparation'
            WorkingTreeDirty = $workingTreeStatus.Count -gt 0
            SourceStateSha256 = $sourceManifestHash
            RemoteSourceRetrievalVerified = $false
            ReleaseNotesCharacters = $expectedReleaseNotes.Length
            PublicationBaseline = $baseline
            NupkgSha256 = (Get-FileHash $archive -Algorithm SHA256).Hash.ToLowerInvariant()
            SnupkgSha256 = (Get-FileHash $symbolArchive -Algorithm SHA256).Hash.ToLowerInvariant()
            DllSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($dll)).ToLowerInvariant()
            PdbSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($pdb)).ToLowerInvariant()
            SourceLink = $sourceLinkText
            EmbeddedSources = @($embeddedSources)
            Dependencies = @($dependencies | ForEach-Object { "$($_.id) $($_.version)" })
        }
        if ($isFirstPublicPatch) {
            $record.Public2xFirstVersion = $firstPublic.ToString()
            $record.ReleaseNotesBasis = 'PublicFirst2x'
        }
        Add-LocalQualificationProvenance $record $qualification -IncludePredecessor
        $record
    } finally { $zip.Dispose(); $symbolZip.Dispose() }
}
$records | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $PackageDirectory 'provenance.json')
Write-Output 'Seven package/symbol pairs passed release artifact inspection.'
