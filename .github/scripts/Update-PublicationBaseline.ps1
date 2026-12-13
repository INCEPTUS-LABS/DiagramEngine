[CmdletBinding()]
param([switch]$Persist, [switch]$RequireCommittedBaseline)
$ErrorActionPreference = 'Stop'
if ($Persist -and $RequireCommittedBaseline) { throw 'Baseline comparison is read-only and cannot persist.' }
. (Join-Path $PSScriptRoot 'ReleaseNotes.ps1')
$path = Join-Path $PSScriptRoot '../../Directory.Build.props'
$document = [xml]::new()
$document.PreserveWhitespace = $true
$document.Load($path)
$version = [string]$document.Project.PropertyGroup.Version
$firstPublic = Get-RecordedPublicFirstVersion $document
$packages = @($document.SelectNodes('/Project/ItemGroup/PublicationBaselinePackage'))
$timeNode = $document.SelectSingleNode('/Project/PropertyGroup/PublicationBaselineVerifiedUtc')
if ($null -eq $timeNode -or
    (@($packages.Include | Sort-Object) -join ',') -cne (@($diagramEnginePackageIds | Sort-Object) -join ',')) {
    throw 'Directory.Build.props does not contain the expected publication-baseline configuration.'
}
$indexes = @(foreach ($id in $diagramEnginePackageIds + $retiredBlazorId) {
    Get-PublishedPackageIndex $id $version $firstPublic
})
$versions = @{}
foreach ($index in $indexes) { $versions[$index.PackageId] = @($index.Versions) }
$baseline = @(Resolve-PublicationBaseline $versions $version $firstPublic)
Assert-PublicationBaseline $version $baseline $firstPublic
if ($RequireCommittedBaseline) {
    foreach ($package in $packages) {
        $record = $baseline | Where-Object { $_.PackageId -ceq $package.Include }
        if ($package.State -cne $record.State -or [string]$package.PublishedVersion -cne $record.PublishedVersion) {
            throw "Official publication baseline differs from the committed row: $($package.Include)."
        }
    }
}
$verifiedUtc = [DateTime]::UtcNow.ToString('yyyy-MM-ddTHH:mm:ssZ')
if ($Persist) {
    $timeNode.InnerText = $verifiedUtc
    foreach ($package in $packages) {
        $record = $baseline | Where-Object { $_.PackageId -ceq $package.Include }
        $package.SetAttribute('State', $record.State)
        if ($record.State -ceq 'Published') { $package.SetAttribute('PublishedVersion', $record.PublishedVersion) }
        else { $package.RemoveAttribute('PublishedVersion') }
    }
    $settings = [Xml.XmlWriterSettings]::new()
    $settings.Encoding = [Text.UTF8Encoding]::new($false)
    $settings.OmitXmlDeclaration = $true
    $writer = [Xml.XmlWriter]::Create($path, $settings)
    try { $document.Save($writer) } finally { $writer.Dispose() }
}
[pscustomobject]@{
    VerifiedUtc = $verifiedUtc
    RecordedVerifiedUtc = $timeNode.InnerText
    Version = $version
    Public2xFirstVersion = $firstPublic.ToString()
    Indexes = $indexes
    Source = 'https://api.nuget.org/v3-flatcontainer/'
    Persisted = [bool]$Persist
    Packages = $baseline
} | ConvertTo-Json -Depth 5
