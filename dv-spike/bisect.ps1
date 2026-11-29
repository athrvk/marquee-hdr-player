# Bisect which descriptor attributes make MF load the Dolby Vision plugin (signal: DolbyVisionPlugin.dll in-process).
$codec  = '8437d4b9-d448-4fcd-9b6b-839bf96c7798'   # codec string, 'dvhe.08'
$rpu    = 'ed336efd-244f-428d-9153-28f399458890'   # 62 = HEVC NAL type of the DV RPU
$sdesc  = '261e9d83-9529-4b8f-a111-8b9c950a81a9'   # MP4 sample description blob (hvc1 + hvcC + dvvC)
$cases = [ordered]@{
    'full'                   = @()
    'full - codec string'    = @($codec)
    'full - rpu nal type'    = @($rpu)
    'full - sample desc'     = @($sdesc)
    'full - all three'       = @($codec, $rpu, $sdesc)
    'full - rpu - sdesc'     = @($rpu, $sdesc)
}
foreach ($name in $cases.Keys) {
    $drop = $cases[$name]
    $log = if ($drop.Count) { & "$PSScriptRoot\mss.ps1" -Mode full -Drop $drop } else { & "$PSScriptRoot\mss.ps1" -Mode full }
    Start-Sleep -Seconds 7
    $c = Get-Content $log
    $dv = [bool]($c | Select-String -SimpleMatch 'DolbyVisionPlugin.dll')
    $playing = [bool]($c | Select-String -SimpleMatch 'state=Playing')
    $err = ($c | Select-String -Pattern 'FAILED|failed' | Select-Object -First 1).Line
    [pscustomobject]@{ Case = $name; DolbyPlugin = $dv; Playing = $playing; Error = $err; Log = Split-Path $log -Leaf }
}
Get-Process DvSpike -ErrorAction SilentlyContinue | Stop-Process -Force
