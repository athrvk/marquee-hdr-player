<#
.SYNOPSIS
    Runs a Debug Marquee on one source with a dev script (MARQUEE_DEV_SCRIPT) and captures its snaps. Never sends input.

.DESCRIPTION
    1. Launches the Debug exe with --log, MARQUEE_DEV_SCRIPT set for that process only (MARQUEE_DEV_PICTURES and
       MARQUEE_DEV_STATS removed from its environment, and the MARQUEE_DEV_UPDATE_* variables unless given, see below).
    2. Tails the newest marquee-dev_*_<pid>.log in %LOCALAPPDATA%\Marquee\logs.
    3. On each "dev script: snap <name> ready" line, captures the Marquee window with PrintWindow (PW_RENDERFULLCONTENT)
       into <OutDir>\<name>.png, then writes <name>.done next to the script.
    4. When the process exits, or at the timeout (then CloseMainWindow), copies the log to OutDir.
    5. Prints a summary: the steps run, the snaps taken, the exit code.

    Debug builds only (a Release build has no driver and must never run unattended). Use SDR clips only. OutDir defaults to
    a folder under %TEMP%, never inside the repo.

    M10's fake update feed: -UpdateFeed <folder> (made by dev-update-feed.ps1, outside the repo), -UpdateCurrent <x.y.z> and
    -UpdateKind installed|portable set MARQUEE_DEV_UPDATE_FEED, _CURRENT and _KIND for that process only. Any of the three
    not given is removed from its environment, so a variable left in this shell never reaches the run.

    -OverlayCheck adds --overlay-check before -- (flags are read only before it), so the run is the overlay check's 13
    phases (10 s each). The script is still required but a check mode never runs it: no snaps come, and the run ends at
    -TimeoutSec.

    OLED care's dev timings: -OledIdle <n>s and -OledStep <n>s set MARQUEE_DEV_OLED_IDLE and _STEP (the idle-to-black and
    stats-fade time, and the orbit's step; whole seconds with an s, at least 1) for that process only. Either not given is
    removed from its environment.

.EXAMPLE
    .\dev-run.ps1 -Exe $exe -Source $clip -Script "$env:TEMP\check.txt"

.EXAMPLE
    .\dev-run.ps1 -Exe $exe -Source $clip -Script "$env:TEMP\check.txt" -UpdateFeed "$env:TEMP\marquee-feed" -UpdateKind portable -UpdateCurrent 0.0.1

.EXAMPLE
    .\dev-run.ps1 -OverlayCheck -Exe $exe -Source $clip -Script "$env:TEMP\check.txt" -TimeoutSec 150
#>
param(
    [Parameter(Mandatory)] [string] $Exe,
    [Parameter(Mandatory)] [string] $Source,
    [Parameter(Mandatory)] [string] $Script,
    [string] $OutDir,
    [int] $TimeoutSec = 900,
    [string] $UpdateFeed,
    [string] $UpdateCurrent,
    [ValidateSet('installed', 'portable')] [string] $UpdateKind,
    [switch] $OverlayCheck,
    [string] $OledIdle,
    [string] $OledStep
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$Exe = (Resolve-Path -LiteralPath $Exe).Path
$Script = (Resolve-Path -LiteralPath $Script).Path
if ($Exe -match '\\Release\\') { throw 'dev-run: a Release build has no dev driver and must never be run unattended.' }
if ($Exe -notmatch '\\Debug\\') { throw 'dev-run: give the Debug build of Marquee.exe (bin\x64\Debug\...).' }

if (-not $OutDir) { $OutDir = Join-Path $env:TEMP ('marquee-dev-run\' + (Get-Date -Format 'yyyyMMdd_HHmmss')) }
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path -LiteralPath $OutDir).Path
$repo = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..\..\..')).Path
if ($OutDir.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw 'dev-run: OutDir must be outside the repo.' }
if ($UpdateFeed) {
    # Absolute: the child starts in the exe's folder, and the feed handler reads the folder as given.
    $UpdateFeed = (Resolve-Path -LiteralPath $UpdateFeed).Path
    if ($UpdateFeed.StartsWith($repo, [StringComparison]::OrdinalIgnoreCase)) { throw 'dev-run: UpdateFeed must be outside the repo.' }
    if (-not (Test-Path -LiteralPath (Join-Path $UpdateFeed 'latest.json'))) { throw 'dev-run: UpdateFeed has no latest.json (make it with dev-update-feed.ps1).' }
}

# A running Debug Marquee would take this launch over (single instance, key Marquee-Dev): the new process would exit at once.
$running = @(Get-Process -Name Marquee -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path -match '\\Debug\\' })
if ($running.Count -gt 0) { throw "dev-run: a Debug Marquee is already running (pid $($running[0].Id)); close it first." }

if (-not ('MarqueeDevCapture' -as [type])) {
    Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class MarqueeDevCapture
{
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);
    public const uint PW_RENDERFULLCONTENT = 2;
    public static readonly IntPtr PerMonitorAwareV2 = new IntPtr(-4);
}
'@
}
Add-Type -AssemblyName System.Drawing

function Save-WindowPng([IntPtr] $hwnd, [string] $path) {
    # Physical pixels: without per-monitor awareness a scaled display gives a cropped, virtualised rectangle.
    [void][MarqueeDevCapture]::SetThreadDpiAwarenessContext([MarqueeDevCapture]::PerMonitorAwareV2)
    $rect = New-Object MarqueeDevCapture+RECT
    if (-not [MarqueeDevCapture]::GetWindowRect($hwnd, [ref]$rect)) { return 'GetWindowRect failed' }
    $width = $rect.Right - $rect.Left; $height = $rect.Bottom - $rect.Top
    if ($width -le 0 -or $height -le 0) { return "the window has no size ($width x $height)" }
    $bitmap = New-Object System.Drawing.Bitmap $width, $height, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    try {
        $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
        try {
            $hdc = $graphics.GetHdc()
            try { $ok = [MarqueeDevCapture]::PrintWindow($hwnd, $hdc, [MarqueeDevCapture]::PW_RENDERFULLCONTENT) }
            finally { $graphics.ReleaseHdc($hdc) }
        }
        finally { $graphics.Dispose() }
        if (-not $ok) { return 'PrintWindow failed' }
        $bitmap.Save($path, [System.Drawing.Imaging.ImageFormat]::Png)
    }
    finally { $bitmap.Dispose() }
    return "${width}x${height}"
}

# The launch: the script's variable for this process only, never in this shell.
$psi = New-Object System.Diagnostics.ProcessStartInfo $Exe
$psi.UseShellExecute = $false
$psi.WorkingDirectory = Split-Path -Parent $Exe
$psi.Environment['MARQUEE_DEV_SCRIPT'] = $Script
[void]$psi.Environment.Remove('MARQUEE_DEV_PICTURES')
[void]$psi.Environment.Remove('MARQUEE_DEV_STATS')
# M10's fake feed: only what this run gives, never a variable left in this shell.
foreach ($name in 'MARQUEE_DEV_UPDATE_FEED', 'MARQUEE_DEV_UPDATE_CURRENT', 'MARQUEE_DEV_UPDATE_KIND') { [void]$psi.Environment.Remove($name) }
if ($UpdateFeed) { $psi.Environment['MARQUEE_DEV_UPDATE_FEED'] = $UpdateFeed }
if ($UpdateCurrent) { $psi.Environment['MARQUEE_DEV_UPDATE_CURRENT'] = $UpdateCurrent }
if ($UpdateKind) { $psi.Environment['MARQUEE_DEV_UPDATE_KIND'] = $UpdateKind }
# OLED care's dev timings: only what this run gives.
foreach ($name in 'MARQUEE_DEV_OLED_IDLE', 'MARQUEE_DEV_OLED_STEP') { [void]$psi.Environment.Remove($name) }
if ($OledIdle) { $psi.Environment['MARQUEE_DEV_OLED_IDLE'] = $OledIdle }
if ($OledStep) { $psi.Environment['MARQUEE_DEV_OLED_STEP'] = $OledStep }
$psi.ArgumentList.Add('--log')
if ($OverlayCheck) { $psi.ArgumentList.Add('--overlay-check') }
$psi.ArgumentList.Add('--')
$psi.ArgumentList.Add($Source)
$process = [System.Diagnostics.Process]::Start($psi)
Write-Host "dev-run: started pid $($process.Id)"

$logDir = Join-Path $env:LOCALAPPDATA 'Marquee\logs'
$scriptDir = Split-Path -Parent $Script
$deadline = (Get-Date).AddSeconds($TimeoutSec)
$log = $null; $reader = $null; $pending = ''
# The first line of each step number is its start line (a seek, skip, wait also log a completion line with the number).
$steps = [ordered]@{}
$snaps = [System.Collections.Generic.List[string]]::new()
$doneFiles = [System.Collections.Generic.List[string]]::new()
$timedOut = $false

function Read-NewLines {
    if (-not $script:reader) {
        $script:log = Get-ChildItem -Path $logDir -Filter "marquee-dev_*_$($process.Id).log" -ErrorAction SilentlyContinue |
            Sort-Object LastWriteTime -Descending | Select-Object -First 1
        if (-not $script:log) { return @() }
        $stream = [System.IO.FileStream]::new($script:log.FullName, [System.IO.FileMode]::Open, [System.IO.FileAccess]::Read,
            [System.IO.FileShare]::ReadWrite -bor [System.IO.FileShare]::Delete)
        $script:reader = [System.IO.StreamReader]::new($stream, [System.Text.Encoding]::UTF8)
    }
    $text = $script:pending + $script:reader.ReadToEnd()
    $cut = $text.LastIndexOf("`n")
    if ($cut -lt 0) { $script:pending = $text; return @() }
    $script:pending = $text.Substring($cut + 1)
    return $text.Substring(0, $cut).Split("`n") | ForEach-Object { $_.TrimEnd("`r") }
}

function Invoke-Lines($lines) {
    foreach ($line in $lines) {
        if ($line -match 'dev script: (\d+) ' -and -not $steps.Contains($Matches[1])) { $steps[$Matches[1]] = $line }
        if ($line -match 'dev script: line \d+: ') { Write-Host "dev-run: $line" }
        if ($line -match 'dev script: snap (\S+) ready') {
            $name = $Matches[1]
            $png = Join-Path $OutDir "$name.png"
            $process.Refresh()
            $result = Save-WindowPng $process.MainWindowHandle $png
            $snaps.Add("$name -> $png ($result)")
            $done = Join-Path $scriptDir "$name.done"
            Set-Content -LiteralPath $done -Value 'done'
            $doneFiles.Add($done)
            Write-Host "dev-run: snap $name ($result)"
        }
    }
}

try {
    while ($true) {
        Invoke-Lines (Read-NewLines)
        if ($process.HasExited) { break }
        if ((Get-Date) -gt $deadline) {
            $timedOut = $true
            Write-Host "dev-run: timed out after $TimeoutSec s, closing the window"
            [void]$process.CloseMainWindow()
            break
        }
        Start-Sleep -Milliseconds 200
    }
    [void]$process.WaitForExit(15000)
    Invoke-Lines (Read-NewLines)
    if ($pending) { Invoke-Lines @($pending) }
}
finally {
    # Whatever ended the loop (the timeout, an error, Ctrl+C): never leave a Marquee behind, or the next run refuses to start.
    if (-not $process.HasExited) {
        [void]$process.CloseMainWindow()
        [void]$process.WaitForExit(15000)
    }
    if (-not $process.HasExited) {
        Write-Host ''
        Write-Host "dev-run: WARNING Marquee pid $($process.Id) is still running: close it before the next run" -ForegroundColor Red
        Write-Host ''
    }
    if ($reader) { $reader.Dispose() }
}

$logCopy = $null
if ($log) {
    $logCopy = Join-Path $OutDir $log.Name
    Copy-Item -LiteralPath $log.FullName -Destination $logCopy -Force
}
foreach ($done in $doneFiles) { Remove-Item -LiteralPath $done -ErrorAction SilentlyContinue }

Write-Host ''
Write-Host "dev-run: steps run: $($steps.Count)"
foreach ($s in $steps.Values) { Write-Host "  $s" }
Write-Host "dev-run: snaps: $($snaps.Count)"
foreach ($s in $snaps) { Write-Host "  $s" }
$exit = if ($process.HasExited) { $process.ExitCode } else { 'still running' }
Write-Host "dev-run: exit code: $exit$(if ($timedOut) { ' (timed out)' })"
Write-Host "dev-run: log: $(if ($logCopy) { $logCopy } else { 'none found' })"
