<#
.SYNOPSIS
    Checks the Store upload the MSIX build wrote, without installing or running anything from it.

.DESCRIPTION
    Reads the .msixupload (a zip) and the .msix inside it (also a zip) in memory. Nothing is unpacked to disk, registered or run.
    Only the top level of -PackageDir is looked at: the build's sideload folder (<name>_Test\) is never opened.

    Each failed check prints "package check: <what> (<field>)", never a value, and the script exits 1 after all checks ran.
    On success it prints "package check: ok (<n> checks)".

    The checks:
    - one .msixupload, holding one .msix and no .appxsym;
    - the manifest's Identity (Name, Publisher, Version X.Y.Z.0, x64) against what was expected, MinVersion 10.0.22000.0,
      Executable and EntryPoint, runFullTrust as the only capability, the Marquee.exe alias;
    - both file type associations, parameters, and (with -SourceManifest) the type lists equal to the committed manifest's;
    - every logo the manifest names exists under Images\;
    - Marquee.exe, resources.pri (the pinned PRI name), the 7 FFmpeg DLLs, LICENSE.txt and THIRD-PARTY\FFmpeg\*.txt;
    - self-contained: no PackageDependency on the Windows App SDK runtime, and Microsoft.WindowsAppRuntime.dll and coreclr.dll in
      the package;
    - no .lib and no .pdb anywhere in the .msix (a guard on the build's payload-trim target, which hooks a private target);
    - no Windows App SDK AI/ML runtime (onnxruntime, DirectML, Microsoft.Windows.AI.*, NpuDetect\), a guard on the AI/ML trim.

.PARAMETER PackageDir
    The build's output folder (MarqueeMsixOut).

.PARAMETER Version
    X.Y.Z. The manifest must say X.Y.Z.0.

.PARAMETER ExpectName
    The expected Identity/@Name. Never printed.

.PARAMETER ExpectPublisher
    The expected Identity/@Publisher. Never printed.

.PARAMETER SourceManifest
    The committed manifest. Default: the repo's src/Marquee.App/Packaging/Package.appxmanifest, found from the script's folder. The
    package's file type lists must equal its lists. Pass an empty string to skip the comparison.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PackageDir,
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$ExpectName,
    [Parameter(Mandatory)][string]$ExpectPublisher,
    [string]$SourceManifest = (Join-Path $PSScriptRoot '..\..\src\Marquee.App\Packaging\Package.appxmanifest')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$script:checks = 0
$script:failed = 0

function Check([bool]$ok, [string]$what, [string]$field) {
    $script:checks++
    if (-not $ok) {
        $script:failed++
        [Console]::Error.WriteLine("package check: $what ($field)")
    }
}

function Finish {
    if ($script:failed -gt 0) { exit 1 }
    Write-Output "package check: ok ($($script:checks) checks)"
    exit 0
}

function Stop-Now([string]$what, [string]$field) {
    Check $false $what $field
    exit 1
}

if ($Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { Stop-Now 'invalid' 'Version' }
$wantVersion = (($Version.Split('.') | ForEach-Object { [string][int]$_ }) -join '.') + '.0'

if (-not (Test-Path -LiteralPath $PackageDir -PathType Container)) { Stop-Now 'folder not found' 'PackageDir' }

# --- the upload ------------------------------------------------------------------------------------------------------------

$uploads = @(Get-ChildItem -LiteralPath $PackageDir -File -Filter '*.msixupload')
Check ($uploads.Count -eq 1) 'expected exactly one .msixupload' 'upload'
if ($uploads.Count -ne 1) { Finish }

$upload = [IO.Compression.ZipFile]::OpenRead($uploads[0].FullName)
try {
    $msixEntries = @($upload.Entries | Where-Object { $_.FullName -match '\.msix$' })
    Check ($msixEntries.Count -eq 1) 'expected exactly one .msix in the upload' 'upload'
    Check (@($upload.Entries | Where-Object { $_.FullName -match '\.appxsym$' }).Count -eq 0) 'symbol package in the upload' 'upload'
    if ($msixEntries.Count -ne 1) { Finish }

    # Copy the inner .msix into memory (about 100 MB), so it can be opened as a zip.
    $mem = [IO.MemoryStream]::new()
    $s = $msixEntries[0].Open()
    try { $s.CopyTo($mem) } finally { $s.Dispose() }
    $mem.Position = 0
    $msix = [IO.Compression.ZipArchive]::new($mem, [IO.Compression.ZipArchiveMode]::Read)
}
finally { $upload.Dispose() }

try {
    # Entry names as the package sees them: forward slashes, URL-escaped by the packager, compared case-insensitively.
    $names = @($msix.Entries | ForEach-Object { [Uri]::UnescapeDataString($_.FullName) })
    function Has([string]$path) { return @($names | Where-Object { $_ -ieq $path.Replace('\', '/') }).Count -gt 0 }
    function Find([string]$pattern) { return @($names | Where-Object { $_ -like $pattern }) }

    # --- the manifest ------------------------------------------------------------------------------------------------------
    $manifestEntry = $msix.Entries | Where-Object { $_.FullName -eq 'AppxManifest.xml' }
    Check ($null -ne $manifestEntry) 'manifest missing' 'AppxManifest.xml'
    if ($null -eq $manifestEntry) { Finish }
    $doc = [xml]::new()
    $reader = [IO.StreamReader]::new($manifestEntry.Open(), [Text.UTF8Encoding]::new($false))
    try { $doc.LoadXml($reader.ReadToEnd()) } finally { $reader.Dispose() }
    $ns = [System.Xml.XmlNamespaceManager]::new($doc.NameTable)
    $ns.AddNamespace('f', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
    $ns.AddNamespace('uap', 'http://schemas.microsoft.com/appx/manifest/uap/windows10')
    $ns.AddNamespace('uap3', 'http://schemas.microsoft.com/appx/manifest/uap/windows10/3')
    $ns.AddNamespace('uap5', 'http://schemas.microsoft.com/appx/manifest/uap/windows10/5')
    $ns.AddNamespace('rescap', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities')
    function Node([string]$xpath) { return $doc.SelectSingleNode($xpath, $ns) }
    function Nodes([string]$xpath) { return @($doc.SelectNodes($xpath, $ns)) }

    $identity = Node '/f:Package/f:Identity'
    Check ($null -ne $identity) 'Identity missing' 'Identity'
    if ($null -eq $identity) { Finish }
    # Ordinal, case-sensitive: Partner Center matches these exactly.
    Check ([string]::Equals($identity.GetAttribute('Name'), $ExpectName, [StringComparison]::Ordinal)) 'Identity does not match' 'Name'
    Check ([string]::Equals($identity.GetAttribute('Publisher'), $ExpectPublisher, [StringComparison]::Ordinal)) 'Identity does not match' 'Publisher'
    Check ($identity.GetAttribute('Version') -ceq $wantVersion) 'Identity does not match' 'Version'
    Check ($identity.GetAttribute('ProcessorArchitecture') -ceq 'x64') 'Identity does not match' 'ProcessorArchitecture'

    $tdf = Node '/f:Package/f:Dependencies/f:TargetDeviceFamily'
    Check ($null -ne $tdf -and $tdf.GetAttribute('Name') -ceq 'Windows.Desktop') 'target device family is wrong' 'TargetDeviceFamily'
    Check ($null -ne $tdf -and $tdf.GetAttribute('MinVersion') -ceq '10.0.22000.0') 'minimum version is wrong' 'MinVersion'

    $app = Node '/f:Package/f:Applications/f:Application'
    Check ($null -ne $app -and $app.GetAttribute('Executable') -ceq 'Marquee.exe') 'executable is wrong' 'Executable'
    Check ($null -ne $app -and $app.GetAttribute('EntryPoint') -ceq 'Windows.FullTrustApplication') 'entry point is wrong' 'EntryPoint'

    $caps = @(Nodes '/f:Package/f:Capabilities/*')
    Check ($caps.Count -eq 1 -and $caps[0].LocalName -ceq 'Capability' -and $caps[0].GetAttribute('Name') -ceq 'runFullTrust') 'capabilities are not runFullTrust only' 'Capabilities'

    $alias = Node '//uap5:ExecutionAlias'
    Check ($null -ne $alias -and $alias.GetAttribute('Alias') -ceq 'Marquee.exe') 'execution alias is wrong' 'ExecutionAlias'

    # self-contained (S7): no framework package dependency
    $deps = @(Nodes '/f:Package/f:Dependencies/f:PackageDependency')
    Check (@($deps | Where-Object { $_.GetAttribute('Name') -like '*WindowsAppRuntime*' -or $_.GetAttribute('Name') -like '*WindowsAppSDK*' }).Count -eq 0) 'framework dependency in the manifest' 'PackageDependency'
    Check ($deps.Count -eq 0) 'package dependency in the manifest' 'PackageDependency'

    # --- file type associations --------------------------------------------------------------------------------------------
    function Get-Types($document, $manager, [string]$assocName) {
        $a = $document.SelectSingleNode("//uap3:FileTypeAssociation[@Name='$assocName']", $manager)
        if ($null -eq $a) { return $null }
        return @($a.SelectNodes('uap:SupportedFileTypes/uap:FileType', $manager) | ForEach-Object { $_.InnerText })
    }
    foreach ($assoc in 'marquee.m3u', 'marquee.video') {
        $a = Node "//uap3:FileTypeAssociation[@Name='$assoc']"
        Check ($null -ne $a) 'file type association missing' $assoc
        Check ($null -ne $a -and $a.GetAttribute('Parameters') -ceq '"%1"') 'file type parameters are wrong' $assoc
        $types = Get-Types $doc $ns $assoc
        Check ($null -ne $types -and $types.Count -gt 0) 'file type list is empty' $assoc
        if ($SourceManifest -ne '') {
            $src = [xml]::new()
            $src.Load((Resolve-Path -LiteralPath $SourceManifest).ProviderPath)
            $srcTypes = Get-Types $src $ns $assoc
            $same = $null -ne $types -and $null -ne $srcTypes -and (($types -join '|') -ceq ($srcTypes -join '|'))
            Check $same 'file type list differs from the committed manifest' $assoc
        }
    }

    # --- images: every logo path in the manifest has a file (scale and targetsize variants count) -----------------------------
    $logoPaths = @()
    $logoPaths += Nodes '/f:Package/f:Properties/f:Logo' | ForEach-Object { $_.InnerText }
    foreach ($attr in 'Square150x150Logo', 'Square44x44Logo') { $logoPaths += (Node '//uap:VisualElements').GetAttribute($attr) }
    $logoPaths += (Node '//uap:DefaultTile').GetAttribute('Wide310x150Logo')
    $logoPaths += Nodes '//uap:FileTypeAssociation/uap:Logo | //uap3:FileTypeAssociation/uap:Logo' | ForEach-Object { $_.InnerText }
    $logoPaths = @($logoPaths | Where-Object { $_ } | Select-Object -Unique)
    Check ($logoPaths.Count -gt 0) 'no logos in the manifest' 'Images'
    $missingLogo = $false
    foreach ($p in $logoPaths) {
        $norm = $p.Replace('\', '/')
        if (-not ($norm -like 'Images/*')) { $missingLogo = $true; continue }
        $stem = [IO.Path]::GetFileNameWithoutExtension($norm)
        $ext = [IO.Path]::GetExtension($norm)
        $found = @($names | Where-Object { $_ -like "Images/$stem*$ext" }).Count -gt 0
        if (-not $found) { $missingLogo = $true }
    }
    Check (-not $missingLogo) 'a logo is missing or not under Images' 'Images'

    # --- the files ---------------------------------------------------------------------------------------------------------
    Check (Has 'Marquee.exe') 'file missing' 'Marquee.exe'
    # The PRI name is pinned to what the first build produced (resources.pri). A change of tooling that renames it fails here.
    Check (Has 'resources.pri') 'file missing' 'resources.pri'
    foreach ($ff in 'avcodec', 'avdevice', 'avfilter', 'avformat', 'avutil', 'swresample', 'swscale') {
        Check ((Find "$ff-*.dll").Count -ge 1) 'FFmpeg library missing' $ff
    }
    Check (Has 'LICENSE.txt') 'licence file missing' 'LICENSE.txt'
    Check ((Find 'THIRD-PARTY/FFmpeg/*.txt').Count -ge 1) 'FFmpeg licence files missing' 'THIRD-PARTY'
    Check (Has 'Microsoft.WindowsAppRuntime.dll') 'self-contained runtime missing' 'Microsoft.WindowsAppRuntime.dll'
    Check (Has 'coreclr.dll') 'self-contained runtime missing' 'coreclr.dll'

    # N6: the payload-trim target hooks a private tooling target. If a tooling update renames it, these come back silently.
    $stray = @($names | Where-Object { $_ -like '*.lib' -or $_ -like '*.pdb' })
    Check ($stray.Count -eq 0) 'import library or symbol file in the package' 'payload'

    # The AI/ML trim (RemoveWindowsAppSdkAiMl) hooks a private Windows App SDK target too: the same guard for it.
    $aiMl = @($names | Where-Object { $_ -like 'onnxruntime*.dll' -or $_ -like 'DirectML.dll' -or $_ -like 'Microsoft.Windows.AI.*' -or $_ -like 'NpuDetect/*' })
    Check ($aiMl.Count -eq 0) 'Windows App SDK AI/ML runtime in the package' 'payload'
}
finally { $msix.Dispose(); $mem.Dispose() }

Finish
