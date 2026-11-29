# Build and launch the DV spike on a file path or http(s) URL.
#   .\run.ps1 "http://127.0.0.1:11470/<infoHash>/<fileIdx>"
#   .\run.ps1 "C:\path\to\clip.mp4" -Fullscreen
# Uses `dotnet` from PATH; set $env:DOTNET_EXE to use another install.
param(
    [Parameter(Mandatory)][string]$Source,
    [switch]$Fullscreen
)
$ErrorActionPreference = 'Stop'
$dotnet = if ($env:DOTNET_EXE) { $env:DOTNET_EXE } else { 'dotnet' }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'

& $dotnet build "$PSScriptRoot\DvSpike.csproj" -c Debug -v q -nologo
if ($LASTEXITCODE -ne 0) { throw "build failed" }

$exe = Get-ChildItem "$PSScriptRoot\bin" -Recurse -Filter DvSpike.exe |
    Sort-Object LastWriteTime -Descending | Select-Object -First 1
$argList = @("`"$Source`"")
if ($Fullscreen) { $argList += '--fullscreen' }
Start-Process -FilePath $exe.FullName -ArgumentList $argList
Start-Sleep -Seconds 2
$log = Get-ChildItem "$PSScriptRoot\logs" -Filter *.log | Sort-Object LastWriteTime -Descending | Select-Object -First 1
"log: $($log.FullName)"
