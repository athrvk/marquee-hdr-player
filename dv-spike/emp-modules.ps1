# A/B evidence: which Dolby / Media Foundation DLLs Energy Media Player has loaded while it plays.
# Run while EMP is playing the same stream; output goes to logs\emp_modules_<time>.txt
$p = Get-Process -Name EnergyPlayer -ErrorAction Stop | Select-Object -First 1
$out = Join-Path $PSScriptRoot "logs\emp_modules_$(Get-Date -Format yyyyMMdd_HHmmss).txt"
New-Item -ItemType Directory -Force (Split-Path $out) | Out-Null
$p.Modules | Where-Object {
    $_.FileName -match 'dolby|\\WindowsApps\\' -or
    $_.ModuleName -match '^(mf|msmpeg|msaud)|hevc|mkv|dec|dxva|spatial|audioses'
} | Select-Object -ExpandProperty FileName | Sort-Object -Unique | Set-Content $out
"wrote $out"
Get-Content $out
