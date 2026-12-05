<#
.SYNOPSIS
    Writes a fake update feed for a Debug Marquee (M10's MARQUEE_DEV_UPDATE_FEED): latest.json, a fake setup EXE and SHA256SUMS.

.DESCRIPTION
    The folder dev-run.ps1 -UpdateFeed points at. The Debug build's FolderFeedHandler serves it in place of GitHub (no socket
    is ever opened):
    - latest.json: a GitHub-shaped "latest release" answer (tag_name, draft false, prerelease false, html_url, assets[] with
      name, browser_download_url, size, digest), with exactly the URLs the feed validates for this repository and the exact
      byte counts;
    - Marquee-<v>-setup.exe: 4 KB of random bytes, never a PE file (it can't start with "MZ"). Never put a real installer here:
      it would run --register;
    - SHA256SUMS: "<lowercase hex>  <name>" with an LF line end, as the Release workflow writes it.

    -NoAssets writes latest.json with no assets and no other file (the portable kind only needs the release page).
    -BadChecksum writes a wrong SHA256SUMS line for the setup EXE (its size and digest stay right), so a download fails the
    checksum. The folder must be outside the repo, and empty unless -Force is given (then the three files are overwritten).

.EXAMPLE
    .\dev-update-feed.ps1 -Folder "$env:TEMP\marquee-feed" -Version 0.0.2 -NoAssets
#>
param(
    [Parameter(Mandatory)] [string] $Folder,
    [Parameter(Mandatory)] [string] $Version,
    [switch] $BadChecksum,
    [switch] $NoAssets,
    [switch] $Force
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

if ($Version -notmatch '^[0-9]+\.[0-9]+\.[0-9]+$') { throw "dev-update-feed: -Version must be X.Y.Z (got '$Version')." }
if ($NoAssets -and $BadChecksum) { throw 'dev-update-feed: -BadChecksum needs the assets (drop -NoAssets).' }

$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path.TrimEnd('\')
$full = [System.IO.Path]::GetFullPath($Folder).TrimEnd('\')
if (($full + '\').StartsWith($repo + '\', [StringComparison]::OrdinalIgnoreCase)) {
    throw 'dev-update-feed: the feed folder must be outside the repo.'
}
if (Test-Path -LiteralPath $full -PathType Leaf) { throw "dev-update-feed: $full is a file." }
if (Test-Path -LiteralPath $full) {
    $existing = @(Get-ChildItem -LiteralPath $full -Force)
    if ($existing.Count -gt 0 -and -not $Force) { throw "dev-update-feed: $full is not empty (give -Force to overwrite the feed's files)." }
}
else { New-Item -ItemType Directory -Path $full | Out-Null }

# The values GitHubReleaseFeed validates, exactly (ReleasePageUrl, AssetUrl, SetupAssetName).
$repository = 'athrvk/marquee-hdr-player'
$tag = "v$Version"
$htmlUrl = "https://github.com/$repository/releases/tag/$tag"
function Get-AssetUrl([string] $name) { "https://github.com/$repository/releases/download/$tag/$name" }

$utf8 = New-Object System.Text.UTF8Encoding $false # no BOM: the feed reads raw bytes
function Get-Sha256Hex([byte[]] $bytes) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return ([System.BitConverter]::ToString($sha.ComputeHash($bytes)) -replace '-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

$assets = @()
$setupName = "Marquee-$Version-setup.exe"
foreach ($name in $setupName, 'SHA256SUMS', 'latest.json') {
    $path = Join-Path $full $name
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
}

if (-not $NoAssets) {
    # The fake installer: random bytes, never a PE image (the first two bytes are zero, so never "MZ").
    $setupBytes = New-Object byte[] 4096
    $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
    try { $rng.GetBytes($setupBytes) } finally { $rng.Dispose() }
    $setupBytes[0] = 0
    $setupBytes[1] = 0
    [System.IO.File]::WriteAllBytes((Join-Path $full $setupName), $setupBytes)
    $setupHex = Get-Sha256Hex $setupBytes

    # SHA256SUMS: "<hex>  <name>" and LF. -BadChecksum changes one hex digit of the setup's line.
    $sumsHex = $setupHex
    if ($BadChecksum) { $sumsHex = $(if ($setupHex[0] -eq '0') { '1' } else { '0' }) + $setupHex.Substring(1) }
    $sumsBytes = $utf8.GetBytes("$sumsHex  $setupName`n")
    [System.IO.File]::WriteAllBytes((Join-Path $full 'SHA256SUMS'), $sumsBytes)

    $assets = @(
        [ordered]@{
            name                 = $setupName
            browser_download_url = Get-AssetUrl $setupName
            size                 = $setupBytes.Length
            digest               = "sha256:$setupHex"
        },
        [ordered]@{
            name                 = 'SHA256SUMS'
            browser_download_url = Get-AssetUrl 'SHA256SUMS'
            size                 = $sumsBytes.Length
            digest               = 'sha256:' + (Get-Sha256Hex $sumsBytes)
        }
    )
}

$release = [ordered]@{
    tag_name   = $tag
    name       = "Marquee $Version"
    draft      = $false
    prerelease = $false
    html_url   = $htmlUrl
    assets     = $assets
}
$json = ConvertTo-Json -InputObject $release -Depth 5
[System.IO.File]::WriteAllText((Join-Path $full 'latest.json'), $json, $utf8)

Write-Host "dev-update-feed: $full"
Write-Host "  latest.json: $tag, $($assets.Count) asset(s)$(if ($NoAssets) { ' (-NoAssets)' })"
if (-not $NoAssets) {
    Write-Host "  ${setupName}: $($setupBytes.Length) bytes, sha256 $setupHex"
    Write-Host "  SHA256SUMS: $(if ($BadChecksum) { 'a WRONG line for the setup (-BadChecksum)' } else { 'matches' })"
}
