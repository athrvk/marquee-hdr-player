# Gate experiment: MKV packets -> MediaStreamSource, varying only the descriptor attributes.
#   .\mss.ps1 -Mode plain                 # control: HEVC + HDR10 attributes only
#   .\mss.ps1 -Mode full                  # all attributes MF's MP4 source set for the passing DV clip
#   .\mss.ps1 -Mode full -Drop <guid>,<guid>   # bisect: full minus these
param(
    [ValidateSet('plain', 'full')][string]$Mode = 'full',
    [string[]]$Drop = @(),
    [string]$Codec,
    [int]$Delay = 0,
    [string[]]$Keep = @(),
    [Parameter(Mandatory)][string]$Source,   # file path or http(s) URL of the MKV the index was made from
    [string]$Index = "$PSScriptRoot\media\mkv_video_index.json",
    [string]$Reference = "$PSScriptRoot\media\dv81_clip.mp4"
)
Get-Process DvSpike -ErrorAction SilentlyContinue | Stop-Process -Force
$exe = Get-ChildItem "$PSScriptRoot\bin" -Recurse -Filter DvSpike.exe | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$argList = @("`"$Source`"", '--mss-index', "`"$Index`"", '--mss-ref', "`"$Reference`"", '--mss-mode', $Mode)
if ($Drop.Count) { $argList += @('--mss-drop', ($Drop -join ',')) }
if ($Codec) { $argList += @('--mss-codec', $Codec) }
if ($Delay) { $argList += @('--delay', $Delay) }
if ($Keep.Count) { $argList += @('--mss-keep', ($Keep -join ',')) }
Start-Process -FilePath $exe.FullName -ArgumentList $argList
Start-Sleep -Seconds 2
(Get-ChildItem "$PSScriptRoot\logs" -Filter *.log | Sort-Object LastWriteTime -Descending | Select-Object -First 1).FullName
