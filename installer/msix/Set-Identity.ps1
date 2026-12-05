<#
.SYNOPSIS
    Writes the Store package's identity into a copy of the manifest.

.DESCRIPTION
    CI runs this before the MSIX build and points the build at the copy (-p:MarqueeManifest=<Out>). The committed manifest holds
    placeholders and is never edited.

    - The XML is edited through the DOM only, never by string replacement, and saved as UTF-8 (no BOM).
    - It writes Identity/@Name, @Publisher and @Version (X.Y.Z.0), Properties/DisplayName, Properties/PublisherDisplayName and
      uap:VisualElements/@DisplayName.
    - All-or-nothing: Name, Publisher and PublisherDisplayName count only when all three are non-blank after trimming. Otherwise
      all three are the placeholders. (A blank repo variable arrives as an empty string.)
    - Every non-blank value that is supplied is validated first, even one that is then not used, so a typo in a repo variable
      fails loudly instead of building placeholders. Version is always validated.
    - DisplayName is the parameter when non-blank, else "Marquee", in both cases.
    - It refuses an -Out that resolves to -Manifest or to the committed manifest.
    - Output on success: exactly one line, "identity: set" or "identity: placeholder (not for upload)". It never prints a value.
      A failure exits 1 with a message that names the field and never the value.

.PARAMETER Manifest
    The manifest to read (the committed one).

.PARAMETER Out
    Where to write the filled copy. Never the committed manifest, never -Manifest.

.PARAMETER Version
    X.Y.Z, each field 0 to 65535. The manifest gets X.Y.Z.0.

.PARAMETER Name
    The package identity name: letters, digits, periods and hyphens, 3 to 50 characters.

.PARAMETER Publisher
    An X.500 name that starts with CN=.

.PARAMETER PublisherDisplayName
    1 to 256 characters.

.PARAMETER DisplayName
    1 to 256 characters. Default: Marquee.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Manifest,
    [Parameter(Mandatory)][string]$Out,
    [Parameter(Mandatory)][string]$Version,
    [string]$Name = '',
    [string]$Publisher = '',
    [string]$PublisherDisplayName = '',
    [string]$DisplayName = ''
)

$ErrorActionPreference = 'Stop'

function Stop-Identity([string]$what, [string]$field) {
    [Console]::Error.WriteLine("identity: $what ($field)")
    exit 1
}

function Test-Blank([string]$s) { [string]::IsNullOrWhiteSpace($s) }

# --- validate (supplied values only; never echo one) ---------------------------------------------------------------------

if ($Version -cnotmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { Stop-Identity 'invalid' 'Version' }
foreach ($part in $Version.Split('.')) {
    if ($part.Length -gt 5 -or [int]$part -gt 65535) { Stop-Identity 'invalid' 'Version' }
}
$fullVersion = (($Version.Split('.') | ForEach-Object { [string][int]$_ }) -join '.') + '.0'

function Test-Text([string]$s) {
    # 1 to 256 characters, no control characters (they can't live in an XML attribute or element).
    return $s.Length -ge 1 -and $s.Length -le 256 -and $s -cnotmatch '[\x00-\x1F\x7F]'
}

$Name = $Name.Trim(); $Publisher = $Publisher.Trim(); $PublisherDisplayName = $PublisherDisplayName.Trim(); $DisplayName = $DisplayName.Trim()

if (-not (Test-Blank $Name) -and $Name -cnotmatch '\A[A-Za-z0-9.-]{3,50}\z') { Stop-Identity 'invalid' 'Name' }
if (-not (Test-Blank $Publisher)) {
    $ok = $Publisher -cmatch '\ACN=' -and (Test-Text $Publisher)
    if ($ok) {
        try { [void][System.Security.Cryptography.X509Certificates.X500DistinguishedName]::new($Publisher) } catch { $ok = $false }
    }
    if (-not $ok) { Stop-Identity 'invalid' 'Publisher' }
}
if (-not (Test-Blank $PublisherDisplayName) -and -not (Test-Text $PublisherDisplayName)) { Stop-Identity 'invalid' 'PublisherDisplayName' }
if (-not (Test-Blank $DisplayName) -and -not (Test-Text $DisplayName)) { Stop-Identity 'invalid' 'DisplayName' }

# --- paths: never overwrite the input or the committed manifest -------------------------------------------------------------

function Get-RealPath([string]$p) {
    $full = [IO.Path]::GetFullPath($p)
    if (Test-Path -LiteralPath $full) {
        $item = Get-Item -LiteralPath $full -Force
        $target = $item.ResolveLinkTarget($true)
        if ($target) { $full = $target.FullName }
        try { $full = (Resolve-Path -LiteralPath $full).ProviderPath } catch { }   # expands 8.3 short names
    }
    return $full
}

if (-not (Test-Path -LiteralPath $Manifest -PathType Leaf)) { Stop-Identity 'file not found' 'Manifest' }
$committed = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..\src\Marquee.App\Packaging\Package.appxmanifest'))
$outPath = Get-RealPath $Out
foreach ($protected in @((Get-RealPath $Manifest), (Get-RealPath $committed))) {
    if ([string]::Equals($outPath, $protected, [StringComparison]::OrdinalIgnoreCase)) { Stop-Identity 'refusing to overwrite' 'Out' }
}

# --- edit through the DOM ---------------------------------------------------------------------------------------------------

$useReal = -not (Test-Blank $Name) -and -not (Test-Blank $Publisher) -and -not (Test-Blank $PublisherDisplayName)
if (-not $useReal) {
    $Name = 'Marquee.Placeholder'
    $Publisher = 'CN=Marquee Placeholder'
    $PublisherDisplayName = 'Marquee contributors'
}
if (Test-Blank $DisplayName) { $DisplayName = 'Marquee' }

$doc = [xml]::new()
$doc.PreserveWhitespace = $true
$doc.Load((Resolve-Path -LiteralPath $Manifest).ProviderPath)

$ns = [System.Xml.XmlNamespaceManager]::new($doc.NameTable)
$ns.AddNamespace('f', 'http://schemas.microsoft.com/appx/manifest/foundation/windows10')
$ns.AddNamespace('uap', 'http://schemas.microsoft.com/appx/manifest/uap/windows10')

function Get-Node([string]$xpath, [string]$field) {
    $node = $doc.SelectSingleNode($xpath, $ns)
    if ($null -eq $node) { Stop-Identity 'missing in the manifest' $field }
    return $node
}

(Get-Node '/f:Package/f:Identity/@Name' 'Identity/Name').Value = $Name
(Get-Node '/f:Package/f:Identity/@Publisher' 'Identity/Publisher').Value = $Publisher
(Get-Node '/f:Package/f:Identity/@Version' 'Identity/Version').Value = $fullVersion
(Get-Node '/f:Package/f:Properties/f:DisplayName' 'Properties/DisplayName').InnerText = $DisplayName
(Get-Node '/f:Package/f:Properties/f:PublisherDisplayName' 'Properties/PublisherDisplayName').InnerText = $PublisherDisplayName
(Get-Node '/f:Package/f:Applications/f:Application/uap:VisualElements/@DisplayName' 'VisualElements/DisplayName').Value = $DisplayName

$outDir = Split-Path -Parent $outPath
if ($outDir -and -not (Test-Path -LiteralPath $outDir)) { New-Item -ItemType Directory -Path $outDir | Out-Null }

$settings = [System.Xml.XmlWriterSettings]::new()
$settings.Encoding = [System.Text.UTF8Encoding]::new($false)
$settings.Indent = $false
$settings.NewLineHandling = [System.Xml.NewLineHandling]::None
$writer = [System.Xml.XmlWriter]::Create($outPath, $settings)
try { $doc.Save($writer) } finally { $writer.Dispose() }

if ($useReal) { Write-Output 'identity: set' } else { Write-Output 'identity: placeholder (not for upload)' }
