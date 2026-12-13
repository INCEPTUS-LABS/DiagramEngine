[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$AcceptedManifestPath,
    [Parameter(Mandatory)][string]$AcceptedFeedReadbackPath,
    [Parameter(Mandatory)][string]$RetainedArchiveDirectory,
    [Parameter(Mandatory)][string]$LocalFeedDirectory
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'ReleaseNotes.ps1')

function Read-AnchoredLocalEvidence([string]$Path, [string]$ExpectedSha256) {
    $bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath $Path).FullName)
    if ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant() -cne $ExpectedSha256) {
        throw "Accepted evidence SHA-256 mismatch: $Path."
    }
    return [Text.Encoding]::UTF8.GetString($bytes).TrimStart([char]0xFEFF) | ConvertFrom-Json
}

function Read-LocalArchiveIdentity([string]$Path) {
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $entries = @($zip.Entries | Where-Object { $_.FullName -match '^[^/\\]+\.nuspec$' })
        if ($entries.Count -ne 1) { throw "Expected one root nuspec in $Path." }
        $settings = [Xml.XmlReaderSettings]::new()
        $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
        $settings.XmlResolver = $null
        $stream = $entries[0].Open()
        try {
            $reader = [Xml.XmlReader]::Create($stream, $settings)
            try {
                $document = [Xml.XmlDocument]::new()
                $document.XmlResolver = $null
                $document.Load($reader)
            } finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
        $metadata = $document.package.metadata
        if ($metadata.id -isnot [string] -or $metadata.version -isnot [string] -or
            [string]::IsNullOrWhiteSpace($metadata.id) -or [string]::IsNullOrWhiteSpace($metadata.version)) {
            throw "Invalid nuspec identity in $Path."
        }
        return [pscustomobject]@{
            Id = $metadata.id
            Version = $metadata.version
            Commit = [string]$metadata.repository.commit
            IsSymbol = @($metadata.packageTypes.packageType.name) -ccontains 'SymbolsPackage'
        }
    } finally { $zip.Dispose() }
}

function Assert-LocalPredecessorArchive($Identity, [string]$Id, [string]$Kind, $Pins) {
    if ($Identity.Id -cne $Id -or $Identity.Version -cne $Pins.PredecessorVersion -or
        $Identity.Commit -cne $Pins.PredecessorCommit -or $Identity.IsSymbol -ne ($Kind -ceq 'snupkg')) {
        throw "Invalid LOCAL predecessor archive identity: $Id/$Kind."
    }
}

function Get-VerifiedLocalPredecessor($Manifest, $Readback, [string]$RetainedDirectory, [string]$FeedDirectory, $Pins) {
    if ($Manifest.Count -ne 7 -or $Readback.archives.Count -ne 14 -or $Readback.head -cne $Pins.PredecessorCommit -or
        $Readback.provenance -cne 'LOCAL' -or
        (Get-Item -LiteralPath $Readback.feed).FullName -ne $FeedDirectory) {
        throw 'Invalid accepted LOCAL predecessor inventory or feed.'
    }
    foreach ($id in $diagramEnginePackageIds) {
        $entry = @($Manifest | Where-Object { $_.PackageId -ceq $id })
        if ($entry.Count -ne 1 -or $entry.Version -cne $Pins.PredecessorVersion -or $entry.Commit -cne $Pins.PredecessorCommit -or
            $entry.ArtifactKind -cne 'LOCAL' -or $entry.PreparationOnly -ne $false -or $entry.WorkingTreeDirty -ne $false) {
            throw "Invalid accepted LOCAL predecessor manifest entry: $id."
        }
        foreach ($kind in @('nupkg', 'snupkg')) {
            $file = "$id.$($Pins.PredecessorVersion).$kind"
            $expected = if ($kind -ceq 'nupkg') { $entry.NupkgSha256 } else { $entry.SnupkgSha256 }
            $archive = @($Readback.archives | Where-Object { $_.id -ceq $id -and $_.kind -ceq $kind })
            if ($archive.Count -ne 1 -or $archive.version -cne $Pins.PredecessorVersion -or $archive.file -cne $file -or
                $archive.feedEntry -cne $file -or $expected -cnotmatch '^[0-9a-f]{64}$' -or $archive.sha256 -cne $expected) {
                throw "Invalid accepted LOCAL feed readback entry: $file."
            }
            foreach ($directory in @($RetainedDirectory, $FeedDirectory)) {
                $path = Join-Path $directory $file
                if ((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ine $expected) {
                    throw "LOCAL predecessor archive SHA-256 mismatch: $path."
                }
                Assert-LocalPredecessorArchive (Read-LocalArchiveIdentity $path) $id $kind $Pins
            }
            [pscustomobject]@{ PackageId = $id; Kind = $kind; Sha256 = $expected }
        }
    }
}

function Assert-EmptyLocalCandidateDestination([string]$FeedDirectory, $Pins) {
    $target = [version]$Pins.CandidateVersion
    $destinationNames = @($diagramEnginePackageIds | ForEach-Object { "$_.$target.nupkg"; "$_.$target.snupkg" })
    foreach ($file in (Get-ChildItem -LiteralPath $FeedDirectory -File -Recurse -Force)) {
        if ($file.Extension -notin @('.nupkg', '.snupkg')) { continue }
        $identity = Read-LocalArchiveIdentity $file.FullName
        # Ignore build metadata and the optionally written zero revision in a stable NuGet identity.
        $version = $null
        $candidate = [version]::TryParse(($identity.Version -split '\+', 2)[0], [ref]$version) -and
            $version.Major -eq $target.Major -and $version.Minor -eq $target.Minor -and
            $version.Build -eq $target.Build -and $version.Revision -in @(-1, 0)
        if ($destinationNames -contains $file.Name -or ($diagramEnginePackageIds -contains $identity.Id -and $candidate)) {
            throw "LOCAL candidate destination already contains $($file.FullName)."
        }
    }
}

function Get-LocalQualificationOfficialIndexes($Pins) {
    $versions = @{}
    $ids = $diagramEnginePackageIds + $retiredBlazorId
    foreach ($id in $ids) { $versions[$id] = @(Get-PublishedPackageVersions $id $Pins.PredecessorVersion) }
    Assert-LocalQualificationOfficialBaseline @(Resolve-PublicationBaseline $versions $Pins.PredecessorVersion)
    foreach ($id in $ids) {
        $latest = $versions[$id] | ForEach-Object { ConvertTo-ReleaseVersion $_ } | Sort-Object -Descending | Select-Object -First 1
        if ($id -ceq $retiredBlazorId -and [string]$latest -cne '1.2.0') { throw 'Unexpected retired Blazor publication history.' }
        [pscustomobject]@{
            PackageId = $id
            HttpStatus = if ($null -eq $latest) { '404' } else { '200' }
            LatestStableVersion = [string]$latest
        }
    }
}

function Add-LocalReceiptElement($Parent, [string]$Name, $Attributes) {
    $document = if ($Parent -is [Xml.XmlDocument]) { $Parent } else { $Parent.OwnerDocument }
    $element = $document.CreateElement($Name)
    foreach ($key in $Attributes.Keys) { $element.SetAttribute($key, $Attributes[$key]) }
    return $Parent.AppendChild($element)
}

function New-LocalQualificationDocument($Pins, $Archives, $Indexes, [string]$VerifiedUtc) {
    $document = [Xml.XmlDocument]::new()
    $root = Add-LocalReceiptElement $document 'LocalQualificationReceipt' ([ordered]@{
        SchemaVersion = '1'; Kind = 'LOCAL'; CandidateVersion = $Pins.CandidateVersion; CorrectedSourceCommit = $Pins.CorrectedSourceCommit
    })
    $predecessor = Add-LocalReceiptElement $root 'Predecessor' ([ordered]@{
        Version = $Pins.PredecessorVersion; ArtifactKind = 'LOCAL'; Commit = $Pins.PredecessorCommit
        ManifestSha256 = $Pins.ManifestSha256; FeedReadbackSha256 = $Pins.FeedReadbackSha256
    })
    foreach ($archive in $Archives) {
        $null = Add-LocalReceiptElement $predecessor 'Archive' ([ordered]@{
            PackageId = $archive.PackageId; Kind = $archive.Kind; Sha256 = $archive.Sha256
        })
    }
    $preflight = Add-LocalReceiptElement $root 'Preflight' ([ordered]@{
        VerifiedUtc = $VerifiedUtc; OfficialCandidateBoundary = $Pins.PredecessorVersion; LocalCandidateArchiveCount = '0'
    })
    foreach ($index in $Indexes) {
        $null = Add-LocalReceiptElement $preflight 'OfficialIndex' ([ordered]@{
            PackageId = $index.PackageId; HttpStatus = $index.HttpStatus; LatestStableVersion = $index.LatestStableVersion
        })
    }
    return $document.OuterXml
}

$pins = Read-LocalQualificationPolicy
$manifest = @(Read-AnchoredLocalEvidence $AcceptedManifestPath $pins.ManifestSha256)
$readback = Read-AnchoredLocalEvidence $AcceptedFeedReadbackPath $pins.FeedReadbackSha256
$retained = (Get-Item -LiteralPath $RetainedArchiveDirectory).FullName
$feedDirectory = (Get-Item -LiteralPath $LocalFeedDirectory).FullName
$archives = @(Get-VerifiedLocalPredecessor $manifest $readback $retained $feedDirectory $pins)
$indexes = @(Get-LocalQualificationOfficialIndexes $pins)
Assert-EmptyLocalCandidateDestination $feedDirectory $pins
New-LocalQualificationDocument $pins $archives $indexes ([DateTime]::UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture))
