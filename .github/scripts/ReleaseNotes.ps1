# Shared release-preparation and inspection functions. Loading this file performs no network access.
$diagramEnginePackageIds = @(
    'Inceptus.DiagramEngine.Contracts', 'Inceptus.DiagramEngine.Runtime', 'Inceptus.DiagramEngine.Bpmn',
    'Inceptus.DiagramEngine.Organizational', 'Inceptus.DiagramEngine.Canvas2D',
    'Inceptus.DiagramEngine.Blazor', 'Inceptus.Bpmn.Integration'
)
$retiredBlazorId = 'Inceptus.DiagramEngine.Bpmn.Blazor'
$canvasBlazorId = 'Inceptus.DiagramEngine.Blazor'
$canvasArchitectureVersion = [version]'2.0.0'
$firstPublicPatch = [version]'2.0.1'
function ConvertTo-ReleaseVersion([string]$Value) {
    $parsed = $null
    if ($Value -cnotmatch '^[0-9]+\.[0-9]+\.[0-9]+$' -or -not [version]::TryParse($Value, [ref]$parsed)) {
        throw "Invalid stable release version: $Value"
    }
    return $parsed
}
function Get-RecordedPublicFirstVersion($Configuration) {
    $nodes = $Configuration.SelectNodes('/Project/PropertyGroup/Public2xFirstVersion')
    if ($nodes.Count -ne 1 -or $nodes[0].InnerText -cnotin @('2.0.0', '2.0.1')) {
        throw 'Expected a supported committed Public2xFirstVersion policy.'
    }
    return ConvertTo-ReleaseVersion $nodes[0].InnerText
}

function Assert-PublicationBaseline([string]$Version, $Packages, [version]$FirstPublicVersion = $canvasArchitectureVersion) {
    $current = ConvertTo-ReleaseVersion $Version
    if ($current -lt $FirstPublicVersion -or
        (@($Packages.PackageId | Sort-Object) -join ',') -cne (@($diagramEnginePackageIds | Sort-Object) -join ',')) {
        throw "Invalid or inconsistent publication baseline for $Version."
    }
    $initial = $current -eq $FirstPublicVersion
    $published = @()
    foreach ($package in $Packages) {
        if ($initial -and $package.PackageId -ceq $canvasBlazorId) {
            if ($package.State -cne 'NeverPublished' -or
                -not [string]::IsNullOrEmpty($package.PublishedVersion)) {
                throw "Invalid initial publication baseline: $($package.PackageId)."
            }
        } elseif ($package.State -ceq 'Published') {
            $previous = ConvertTo-ReleaseVersion $package.PublishedVersion
            $minimum = if ($initial) { [version]'1.0.0' } else { $FirstPublicVersion }
            if ($previous -ge $current -or $previous -lt $minimum -or
                ($initial -and $FirstPublicVersion -eq $firstPublicPatch -and $previous -ne [version]'1.2.0')) {
                throw "Invalid publication baseline for $($package.PackageId): $($package.PublishedVersion)."
            }
            $published += $package.PublishedVersion
        } else { throw "Invalid publication baseline state: $($package.PackageId)." }
    }
    if (@($published | Select-Object -Unique).Count -ne 1) {
        throw "Invalid or inconsistent publication baseline for $Version."
    }
}
function Get-CumulativeReleaseNotes([string]$Text, [string]$Version, $PackageBaseline, [version]$FirstPublicVersion = $canvasArchitectureVersion) {
    $current = ConvertTo-ReleaseVersion $Version
    $initial = $PackageBaseline.State -ceq 'NeverPublished'
    if ($initial) {
        if ($current -ne $FirstPublicVersion -or $PackageBaseline.PackageId -cne $canvasBlazorId -or
            -not [string]::IsNullOrEmpty($PackageBaseline.PublishedVersion)) {
            throw 'Invalid initial publication baseline.'
        }
        $baseline = $null
    } elseif ($PackageBaseline.State -ceq 'Published') {
        $baseline = ConvertTo-ReleaseVersion $PackageBaseline.PublishedVersion
        if ($baseline -ge $current) { throw 'Invalid publication baseline: predecessor must precede the candidate.' }
    } else { throw 'Invalid publication baseline state.' }
    if ($current -eq $firstPublicPatch -and $FirstPublicVersion -eq $firstPublicPatch) {
        if (-not $initial -and $baseline -ne [version]'1.2.0') { throw 'Expected the official 1.2.0 predecessor.' }
        return Select-ReleaseNotesSections $Text $current ([version]'1.2.0') @($firstPublicPatch, $canvasArchitectureVersion)
    }
    return Select-ReleaseNotesSections $Text $current $baseline
}
function Select-ReleaseNotesSections([string]$Text, [version]$Current, [version]$Predecessor, [version[]]$RequiredOrder) {
    $initial = $null -eq $Predecessor
    $text = $Text.Replace([string][char]13 + [char]10, [string][char]10).Replace([char]13, [char]10)
    $headings = [regex]::Matches($text, '(?m)^##[ \t]+(?<version>[0-9]+\.[^\s]+)(?:[ \t]+[^\n]*)?$')
    $selected = [Collections.Generic.HashSet[version]]::new()
    $order = [Collections.Generic.List[version]]::new()
    $notes = [Text.StringBuilder]::new()
    for ($index = 0; $index -lt $headings.Count; $index++) {
        $heading = $headings[$index]
        $sectionVersion = ConvertTo-ReleaseVersion $heading.Groups['version'].Value
        if ($sectionVersion -gt $current -or ($initial -and $sectionVersion -ne $current) -or
            (-not $initial -and $sectionVersion -le $Predecessor)) { continue }
        $end = if ($index + 1 -lt $headings.Count) { $headings[$index + 1].Index } else { $text.Length }
        $bodyStart = $heading.Index + $heading.Length
        if (-not $selected.Add($sectionVersion) -or [string]::IsNullOrWhiteSpace($text.Substring($bodyStart, $end - $bodyStart))) {
            throw "Missing, empty or ambiguous release notes section: $sectionVersion."
        }
        $order.Add($sectionVersion)
        [void]$notes.Append($text.Substring($heading.Index, $end - $heading.Index))
    }
    $result = $notes.ToString().TrimEnd()
    if (-not $selected.Contains($current) -or $result.Length -eq 0 -or $result.Length -gt 35000) {
        throw "Cumulative release notes must include version $Current and contain between 1 and 35000 characters; found $($result.Length)."
    }
    if ($RequiredOrder.Count -gt 0 -and ($order -join ',') -cne ($RequiredOrder -join ',')) {
        throw 'The first PUBLIC 2.x notes must contain exactly sections 2.0.1 and 2.0.0 in that order.'
    }
    return $result
}

function Read-LocalQualificationPolicy {
    $path = Join-Path $PSScriptRoot '../../eng/development/LocalQualification201.xml'
    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $reader = [Xml.XmlReader]::Create($path, $settings)
    try {
        $document = [Xml.XmlDocument]::new()
        $document.Load($reader)
    } finally { $reader.Dispose() }
    $policy = $document.DocumentElement
    Assert-LocalReceiptElement $policy 'LocalQualification201' @(
        'CandidateVersion', 'CorrectedSourceCommit', 'PredecessorVersion', 'PredecessorCommit',
        'ManifestSha256', 'FeedReadbackSha256') @()
    if ($policy.CandidateVersion -cne '2.0.1' -or $policy.PredecessorVersion -cne '2.0.0' -or
        $policy.CorrectedSourceCommit -cnotmatch '^[0-9a-f]{40}$' -or $policy.PredecessorCommit -cnotmatch '^[0-9a-f]{40}$' -or
        $policy.ManifestSha256 -cnotmatch '^[0-9a-f]{64}$' -or $policy.FeedReadbackSha256 -cnotmatch '^[0-9a-f]{64}$') {
        throw 'Invalid LOCAL qualification policy.'
    }
    return $policy
}

function Assert-LocalQualificationOfficialBaseline($Packages) {
    Assert-PublicationBaseline '2.0.0' $Packages
    if (@($Packages | Where-Object { $_.State -ceq 'Published' -and $_.PublishedVersion -cne '1.2.0' }).Count) {
        throw 'Official publication history has changed; reconcile the LOCAL qualification.'
    }
}

function Assert-LocalReceiptElement($Element, [string]$Name, [string[]]$Attributes, [string[]]$Children) {
    if ($Element -isnot [Xml.XmlElement] -or $Element.Name -cne $Name -or $Element.NamespaceURI -cne '' -or
        (($Element.Attributes | ForEach-Object Name | Sort-Object) -join ',') -cne (($Attributes | Sort-Object) -join ',') -or
        (($Element.ChildNodes | ForEach-Object Name | Sort-Object) -join ',') -cne (($Children | Sort-Object) -join ',') -or
        @($Element.ChildNodes | Where-Object { $_ -isnot [Xml.XmlElement] }).Count) {
        throw "Invalid LOCAL qualification receipt element: $Name."
    }
}

function Read-LocalQualificationReceipt([string]$Path, [string]$ExpectedSha256, [string]$CandidateVersion) {
    $localQualification201 = Read-LocalQualificationPolicy
    if ($CandidateVersion -cne $localQualification201.CandidateVersion -or [string]::IsNullOrWhiteSpace($Path) -or
        $ExpectedSha256 -cnotmatch '^[0-9a-f]{64}$') {
        throw 'LOCAL qualification requires coordinated 2.0.1, a receipt and its approved lowercase SHA-256.'
    }
    $bytes = [IO.File]::ReadAllBytes((Get-Item -LiteralPath $Path -ErrorAction Stop).FullName)
    $sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)).ToLowerInvariant()
    if ($sha256 -cne $ExpectedSha256) { throw 'LOCAL qualification receipt SHA-256 mismatch.' }

    $settings = [Xml.XmlReaderSettings]::new()
    $settings.DtdProcessing = [Xml.DtdProcessing]::Prohibit
    $settings.XmlResolver = $null
    $utf8 = [Text.UTF8Encoding]::new($false, $true)
    $stream = [IO.StringReader]::new($utf8.GetString($bytes).TrimStart([char]0xFEFF))
    try {
        $reader = [Xml.XmlReader]::Create($stream, $settings)
        try {
            $document = [Xml.XmlDocument]::new()
            $document.XmlResolver = $null
            $document.Load($reader)
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }

    $root = $document.DocumentElement
    Assert-LocalReceiptElement $root 'LocalQualificationReceipt' @('SchemaVersion', 'Kind', 'CandidateVersion', 'CorrectedSourceCommit') @('Predecessor', 'Preflight')
    if ($root.SchemaVersion -cne '1' -or $root.Kind -cne 'LOCAL' -or $root.CandidateVersion -cne $CandidateVersion -or
        $root.CorrectedSourceCommit -cne $localQualification201.CorrectedSourceCommit) {
        throw 'Invalid LOCAL qualification scope.'
    }
    $predecessor = $root.Predecessor
    Assert-LocalReceiptElement $predecessor 'Predecessor' @('Version', 'ArtifactKind', 'Commit', 'ManifestSha256', 'FeedReadbackSha256') (@('Archive') * 14)
    if ($predecessor.Version -cne $localQualification201.PredecessorVersion -or $predecessor.ArtifactKind -cne 'LOCAL' -or
        $predecessor.Commit -cne $localQualification201.PredecessorCommit -or
        $predecessor.ManifestSha256 -cne $localQualification201.ManifestSha256 -or $predecessor.FeedReadbackSha256 -cne $localQualification201.FeedReadbackSha256) {
        throw 'Invalid LOCAL predecessor evidence.'
    }
    $archives = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($archive in $predecessor.Archive) {
        Assert-LocalReceiptElement $archive 'Archive' @('PackageId', 'Kind', 'Sha256') @()
        if ($diagramEnginePackageIds -cnotcontains $archive.PackageId -or @('nupkg', 'snupkg') -cnotcontains $archive.Kind -or
            $archive.Sha256 -cnotmatch '^[0-9a-f]{64}$' -or -not $archives.Add("$($archive.PackageId)/$($archive.Kind)")) {
            throw 'Invalid or duplicate LOCAL predecessor archive.'
        }
    }

    $preflight = $root.Preflight
    Assert-LocalReceiptElement $preflight 'Preflight' @('VerifiedUtc', 'OfficialCandidateBoundary', 'LocalCandidateArchiveCount') (@('OfficialIndex') * 8)
    $verified = [DateTimeOffset]::MinValue
    if ($preflight.OfficialCandidateBoundary -cne $localQualification201.PredecessorVersion -or $preflight.LocalCandidateArchiveCount -cne '0' -or
        -not [DateTimeOffset]::TryParseExact($preflight.VerifiedUtc, "yyyy-MM-dd'T'HH:mm:ss'Z'", [Globalization.CultureInfo]::InvariantCulture,
            [Globalization.DateTimeStyles]::AssumeUniversal, [ref]$verified)) {
        throw 'Invalid LOCAL qualification preflight.'
    }
    $indexes = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($index in $preflight.OfficialIndex) {
        Assert-LocalReceiptElement $index 'OfficialIndex' @('PackageId', 'HttpStatus', 'LatestStableVersion') @()
        $isBlazor = $index.PackageId -ceq $canvasBlazorId
        $expectedStatus = if ($isBlazor) { '404' } else { '200' }
        $expectedLatest = if ($isBlazor) { '' } else { '1.2.0' }
        if (($diagramEnginePackageIds + $retiredBlazorId) -cnotcontains $index.PackageId -or -not $indexes.Add($index.PackageId) -or
            $index.HttpStatus -cne $expectedStatus -or $index.LatestStableVersion -cne $expectedLatest) {
            throw 'Invalid or duplicate official index in LOCAL qualification.'
        }
    }
    return [pscustomobject]@{
        Sha256 = $sha256
        CorrectedSourceCommit = [string]$root.CorrectedSourceCommit
        Predecessor = [ordered]@{
            Version = [string]$predecessor.Version
            ArtifactKind = [string]$predecessor.ArtifactKind
            Commit = [string]$predecessor.Commit
            ManifestSha256 = [string]$predecessor.ManifestSha256
            FeedReadbackSha256 = [string]$predecessor.FeedReadbackSha256
        }
    }
}
function Get-PublishedPackageIndex([string]$PackageId, [string]$Version, [version]$FirstPublicVersion = $canvasArchitectureVersion) {
    if (($diagramEnginePackageIds + $retiredBlazorId) -cnotcontains $PackageId) { throw "Unknown package: $PackageId." }
    $current = ConvertTo-ReleaseVersion $Version
    $uri = 'https://api.nuget.org/v3-flatcontainer/' + $PackageId.ToLowerInvariant() + '/index.json'
    try { $response = Invoke-RestMethod -Uri $uri -MaximumRedirection 0 -StatusCodeVariable httpStatus -ErrorAction Stop }
    catch {
        # Only a real HTTP 404 for a new identity means never published. DNS/auth/server errors fail closed.
        if ($PackageId -ceq $canvasBlazorId -and $current -eq $FirstPublicVersion -and $null -ne $_.Exception.Response -and
            [int]$_.Exception.Response.StatusCode -eq 404) {
            return [pscustomobject]@{ PackageId = $PackageId; HttpStatus = 404; Versions = @() }
        }
        throw
    }
    if ($httpStatus -ne 200 -or $response.versions -isnot [array] -or $response.versions.Count -eq 0 -or
        @($response.versions | Where-Object { $_ -isnot [string] }).Count -gt 0) {
        throw "Empty or invalid version index: $PackageId."
    }
    return [pscustomobject]@{ PackageId = $PackageId; HttpStatus = $httpStatus; Versions = @($response.versions) }
}

function Get-PublishedPackageVersions([string]$PackageId, [string]$Version) {
    return (Get-PublishedPackageIndex $PackageId $Version $canvasArchitectureVersion).Versions
}

function Resolve-PublicationBaseline($PackageVersions, [string]$Version, [version]$FirstPublicVersion = $canvasArchitectureVersion) {
    $current = ConvertTo-ReleaseVersion $Version
    $indexIds = $diagramEnginePackageIds + $retiredBlazorId
    if ($current -lt $FirstPublicVersion -or
        (@($PackageVersions.Keys | Sort-Object) -join ',') -cne (@($indexIds | Sort-Object) -join ',')) {
        throw 'Publication baseline requires the exact package family and the historical Blazor index.'
    }
    $parsed = @{}
    foreach ($id in $indexIds) {
        $versions = @($PackageVersions[$id] | ForEach-Object { ConvertTo-ReleaseVersion $_ } | Sort-Object)
        $firstPublication = $id -ceq $canvasBlazorId -and $current -eq $FirstPublicVersion
        if (@($versions | Select-Object -Unique).Count -ne $versions.Count -or
            ($firstPublication -and $versions.Count -ne 0) -or
            (-not $firstPublication -and $versions.Count -eq 0) -or
            @($versions | Where-Object { $_ -ge $current }).Count -gt 0 -or
            ($id -ceq $canvasBlazorId -and @($versions | Where-Object { $_ -lt $FirstPublicVersion }).Count -gt 0) -or
            ($id -ceq $retiredBlazorId -and @($versions | Where-Object { $_ -ge $canvasArchitectureVersion }).Count -gt 0) -or
            ($FirstPublicVersion -eq $firstPublicPatch -and $versions -contains $canvasArchitectureVersion) -or
            ($id -cne 'Inceptus.Bpmn.Integration' -and @($versions | Where-Object { $_ -lt [version]'1.0.0' }).Count -gt 0)) {
            throw "Missing, invalid or ambiguous published versions: $id"
        }
        $parsed[$id] = $versions
    }
    $historicIds = @($indexIds | Where-Object { $_ -cne $canvasBlazorId })
    # Integration's pre-1.0 versions predate the coordinated family.
    $versionsToCheck = @($parsed.Values | ForEach-Object { $_ } | Where-Object { $_ -ge [version]'1.0.0' } | Sort-Object -Unique)
    foreach ($version in $versionsToCheck) {
        $cohort = if ($version -lt $canvasArchitectureVersion) { $historicIds } else { $diagramEnginePackageIds }
        $missing = @($cohort | Where-Object { $parsed[$_] -notcontains $version })
        if ($missing.Count -gt 0) {
            throw "Partial or inconsistent publication at $version; missing packages: $($missing -join ', '). No baseline was persisted."
        }
    }
    if ($versionsToCheck.Count -gt 0 -and $versionsToCheck[0] -ne [version]'1.0.0') {
        throw 'The coordinated family must begin at 1.0.0.'
    }
    if ($current -gt $FirstPublicVersion -and $parsed[$canvasBlazorId] -notcontains $FirstPublicVersion) {
        throw "The generic Blazor family must begin at $FirstPublicVersion."
    }
    foreach ($id in $diagramEnginePackageIds) {
        $versions = $parsed[$id]
        [pscustomobject]@{
            PackageId = $id
            State = if ($versions.Count -eq 0) { 'NeverPublished' } else { 'Published' }
            PublishedVersion = if ($versions.Count -eq 0) { '' } else { $versions[-1].ToString() }
        }
    }
}
