<#
.SYNOPSIS
    Runs the Windows App Certification Kit (WACK) on a self-signed copy of the Store package. CI only.

.DESCRIPTION
    The msix job's WACK step (best effort: the step is continue-on-error). WACK installs the package it tests, so the package
    needs a trusted signature. On the GitHub runner, in this order, this script:
    1. finds appcert.exe in the App Certification Kit, or prints "WACK: not on this runner" and exits 0;
    2. copies the .msix out of the .msixupload into a work folder (never into -Out);
    3. makes a throwaway self-signed code-signing certificate whose subject equals the manifest's Publisher, and exports it
       with a random password made here;
    4. trusts it in Cert:\LocalMachine\TrustedPeople;
    5. signs the copy only (signtool sign /fd SHA256). The .msixupload itself is never signed;
    6. runs appcert.exe reset, then appcert.exe test, writing <Out>\wack.xml;
    7. finally removes any package it installed, the certificate from both stores, and the work folder.

    It parses the report's OVERALL_RESULT and writes a summary to GITHUB_STEP_SUMMARY: every failed test, the two known optional
    failures marked as known, and any other failure called out. The known ones are matched by name and must be marked optional.
    The script never prints an identity value: errors print their type name only, and signtool and appcert write their output to files
    in the work folder (removed at the end), so only exit codes and the pass or fail result reach the log.
    Exit 0: the report passed with no failure but the known ones, or the kit is not on the runner. Exit 1: anything else.

    Outside GitHub Actions it refuses to run (exit 2), because it installs a package and trusts a certificate.

.PARAMETER Upload
    The .msixupload the build wrote (never anything in the *_Test folder).

.PARAMETER Publisher
    The manifest's Identity/@Publisher, already checked by Test-Package.ps1. Never printed.

.PARAMETER Out
    The report folder. It is uploaded as the Marquee-X.Y.Z-wack artifact, so only the report goes there.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Upload,
    [Parameter(Mandatory)][string]$Publisher,
    [Parameter(Mandatory)][string]$Out
)

if (-not ($env:GITHUB_ACTIONS -eq 'true')) {
    Write-Output 'WACK: refusing to run outside CI (it installs a package and trusts a certificate)'
    exit 2
}

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

function Add-Summary([string[]]$Lines) {
    if ($env:GITHUB_STEP_SUMMARY) { $Lines | Out-File -Append -Encoding utf8 -LiteralPath $env:GITHUB_STEP_SUMMARY }
}

# --- 1. The kit -------------------------------------------------------------------------------------------------------------

$kits = if (${env:ProgramFiles(x86)}) { Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10' } else { $null }
$appcert = $null
if ($kits) {
    $certKit = Join-Path $kits 'App Certification Kit'
    $direct = Join-Path $certKit 'appcert.exe'
    if (Test-Path -LiteralPath $direct -PathType Leaf) {
        $appcert = $direct
    } elseif (Test-Path -LiteralPath $certKit) {
        $appcert = Get-ChildItem -LiteralPath $certKit -Filter appcert.exe -File -Recurse -ErrorAction SilentlyContinue |
            Select-Object -First 1 -ExpandProperty FullName
    }
}
if (-not $appcert) {
    Write-Output 'WACK: not on this runner'
    Add-Summary @('### WACK', '', 'WACK: not on this runner. The owner runs WACK locally before the first submission.', '')
    exit 0
}

# The newest Windows SDK signtool, else the one in the restored Microsoft.Windows.SDK.BuildTools package.
function Get-Version([string]$s) {
    $v = $null
    if ([version]::TryParse($s, [ref]$v)) { return $v }
    return [version]'0.0'
}
$signtool = Get-ChildItem -Path (Join-Path $kits 'bin\*\x64\signtool.exe') -File -ErrorAction SilentlyContinue |
    Sort-Object { Get-Version $_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
if (-not $signtool) {
    $nuget = if ($env:NUGET_PACKAGES) { $env:NUGET_PACKAGES } else { Join-Path $HOME '.nuget\packages' }
    $signtool = Get-ChildItem -Path (Join-Path $nuget 'microsoft.windows.sdk.buildtools\*\bin\*\x64\signtool.exe') -File -ErrorAction SilentlyContinue |
        Sort-Object { Get-Version $_.Directory.Parent.Name } -Descending | Select-Object -First 1 -ExpandProperty FullName
}
if (-not $signtool) {
    Write-Output 'WACK: signtool not found on this runner'
    Add-Summary @('### WACK', '', 'WACK: the kit is here but signtool was not found, so WACK did not run.', '')
    exit 1
}

# --- 2 to 7 -----------------------------------------------------------------------------------------------------------------

New-Item -ItemType Directory -Force -Path $Out | Out-Null
$report = Join-Path (Resolve-Path -LiteralPath $Out).ProviderPath 'wack.xml'
if (Test-Path -LiteralPath $report) { Remove-Item -LiteralPath $report -Force }   # appcert refuses an existing report

$tempRoot = if ($env:RUNNER_TEMP) { $env:RUNNER_TEMP } else { [IO.Path]::GetTempPath() }
$work = Join-Path $tempRoot ('marquee-wack-' + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $work | Out-Null

$exitCode = 1
$stage = 'start'
$thumbprint = $null
$packageName = $null
$before = @()
try {
    # 2. Copy the .msix out of the upload (one top-level entry).
    $stage = 'copy'
    $zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $Upload).ProviderPath)
    try {
        $entries = @($zip.Entries | Where-Object { $_.FullName -like '*.msix' -and $_.FullName -notmatch '[\\/]' })
        if ($entries.Count -ne 1) { throw 'expected exactly one .msix in the upload' }
        $copy = Join-Path $work $entries[0].Name
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entries[0], $copy)
    } finally { $zip.Dispose() }

    # The package name, so the cleanup removes exactly what this run installed.
    $msix = [IO.Compression.ZipFile]::OpenRead($copy)
    try {
        $entry = $msix.GetEntry('AppxManifest.xml')
        if ($null -eq $entry) { throw 'no AppxManifest.xml in the .msix' }
        $reader = [IO.StreamReader]::new($entry.Open())
        try { $manifest = [xml]$reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally { $msix.Dispose() }
    $packageName = $manifest.Package.Identity.Name
    $before = @(Get-AppxPackage -Name $packageName | ForEach-Object { $_.PackageFullName })

    # 3. A throwaway code-signing certificate, subject = Publisher, and a password made here.
    $stage = 'certificate'
    $cert = New-SelfSignedCertificate -Type Custom -Subject $Publisher -KeyUsage DigitalSignature `
        -FriendlyName 'Marquee WACK throwaway' -CertStoreLocation 'Cert:\CurrentUser\My' -NotAfter (Get-Date).AddDays(1) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    $thumbprint = $cert.Thumbprint
    $bytes = [byte[]]::new(32)
    [Security.Cryptography.RandomNumberGenerator]::Fill($bytes)
    $password = [Convert]::ToBase64String($bytes)
    Write-Output "::add-mask::$password"
    $pfx = Join-Path $work 'wack.pfx'
    Export-PfxCertificate -Cert $cert -FilePath $pfx -Password (ConvertTo-SecureString $password -AsPlainText -Force) | Out-Null
    $cer = Join-Path $work 'wack.cer'
    Export-Certificate -Cert $cert -FilePath $cer | Out-Null

    # 4. Trust it.
    $stage = 'trust'
    Import-Certificate -FilePath $cer -CertStoreLocation 'Cert:\LocalMachine\TrustedPeople' | Out-Null

    # 5. Sign the copy only. The native tools' output goes to files in the work folder, never the step log: it can carry the
    # package full name and both publisher strings (S6: no script echoes an identity value).
    $stage = 'sign'
    & $signtool sign /fd SHA256 /f $pfx /p $password $copy *> (Join-Path $work 'signtool.log')
    if ($LASTEXITCODE -ne 0) { throw "signtool failed (exit $LASTEXITCODE)" }

    # 6. WACK.
    $stage = 'appcert'
    & $appcert reset *> (Join-Path $work 'appcert-reset.log')
    if ($LASTEXITCODE -ne 0) { throw "appcert reset failed (exit $LASTEXITCODE)" }
    & $appcert test -appxpackagepath $copy -reportoutputpath $report *> (Join-Path $work 'appcert.log')
    $appcertExit = $LASTEXITCODE
    if (-not (Test-Path -LiteralPath $report)) { throw "appcert wrote no report (exit $appcertExit)" }

    $stage = 'report'
    # The report: OVERALL_RESULT on the root, one TEST element per test with its RESULT (child or attribute).
    $doc = [xml]::new()
    $doc.Load($report)
    $overallNode = $doc.SelectSingleNode('//@OVERALL_RESULT')
    $overall = if ($overallNode) { $overallNode.Value.Trim() } else { '' }
    $failed = @()
    foreach ($test in $doc.SelectNodes('//TEST')) {
        $name = $test.GetAttribute('NAME')
        $result = $test.GetAttribute('RESULT')
        if (-not $result) {
            $node = $test.SelectSingleNode('RESULT')
            if ($node) { $result = $node.InnerText }
        }
        if ("$result".Trim() -notmatch '^FAIL') { continue }
        $optional = $test.GetAttribute('OPTIONAL')
        if (-not $optional) {
            $node = $test.SelectSingleNode('OPTIONAL')
            if ($node) { $optional = $node.InnerText }
        }
        $isOptional = ("$optional".Trim() -eq 'TRUE')
        # Known only when the report marks the test optional and its name matches. A report with no OPTIONAL data, or an
        # unexpected shape, therefore never hides a failure. Narrow the names once a first report shows them.
        $known = ''
        if ($isOptional) {
            $known = switch -Regex ($name) {
                'blocked executables' { 'known: the "cmd"/"reg" string scan in third-party DLLs'; break }
                'winmd|metadata|GUID' { 'known: WinUI winmd GUIDs shared with Windows.UI.Xaml'; break }
                default { '' }
            }
        }
        $failed += [pscustomobject]@{ Name = $name; Optional = $isOptional; Known = $known }
    }
    $other = @($failed | Where-Object { -not $_.Known })

    $lines = @("### WACK: $(if ($overall) { $overall } else { 'no OVERALL_RESULT in the report' })", '')
    if ($failed.Count -eq 0) {
        $lines += 'No failed tests.'
    } else {
        $lines += '| Failed test | Optional | |', '|---|---|---|'
        foreach ($f in $failed) {
            $note = if ($f.Known) { "$($f.Known) (matched by name)" } else { '**not a known failure: look at it**' }
            $lines += "| $($f.Name) | $(if ($f.Optional) { 'yes' } else { 'no' }) | $note |"
        }
    }
    $lines += '', "appcert exit code: $appcertExit. The full report is the Marquee-X.Y.Z-wack artifact.", ''
    Add-Summary $lines
    $lines | ForEach-Object { Write-Output $_ }

    if ($overall -match '^PASS' -and $other.Count -eq 0) { $exitCode = 0 }
    else { Write-Output "::warning::WACK: $(if ($overall) { $overall } else { 'no result' }), $($other.Count) failure(s) not known" }
}
catch {
    # The type name only: a message can carry the package full name or the publisher strings.
    Write-Output "WACK: error at ${stage}: $($_.Exception.GetType().Name)"
    Add-Summary @('### WACK', '', "WACK did not finish: error at $stage ($($_.Exception.GetType().Name)).", '')
    $exitCode = 1
}
finally {
    # 7. Remove what this run installed, the certificate from both stores, and the work folder.
    if ($packageName) {
        try {
            Get-AppxPackage -Name $packageName | Where-Object { $before -notcontains $_.PackageFullName } |
                ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName }
        } catch { Write-Output "WACK: could not remove the test package: $($_.Exception.GetType().Name)" }
    }
    if ($thumbprint) {
        foreach ($store in 'Cert:\CurrentUser\My', 'Cert:\LocalMachine\TrustedPeople') {
            try {
                Get-ChildItem -Path $store | Where-Object { $_.Thumbprint -eq $thumbprint } | ForEach-Object {
                    if ($_.HasPrivateKey) { Remove-Item -LiteralPath $_.PSPath -DeleteKey -Force } else { Remove-Item -LiteralPath $_.PSPath -Force }
                }
            } catch { Write-Output "WACK: could not remove the certificate from ${store}: $($_.Exception.GetType().Name)" }
        }
    }
    Remove-Item -LiteralPath $work -Recurse -Force -ErrorAction SilentlyContinue
}
exit $exitCode
