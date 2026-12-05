<#
.SYNOPSIS
    Writes the Store package's logo PNGs from Marquee.ico's 256 px frame.

.DESCRIPTION
    Run by hand when the icon changes; CI never runs it. The PNGs it writes are committed, and the MSIX build links them in at
    the package path Images\... (only under -p:MarqueePackaging=Msix).

    - The source is the icon's 256 px frame. Its bytes are read straight from the ICO directory (a PNG-compressed frame keeps
      its alpha that way); a BMP frame falls back to System.Drawing.Icon.
    - Every image is a high-quality bicubic downscale. Nothing is upscaled past the 256 px frame.
    - Wide310x150Logo is the icon centred on a transparent 310x150 canvas.
    - The altform-unplated variants are written for the targetsize images only.

.PARAMETER Icon
    The .ico to read. Default: src/Marquee.App/Assets/Marquee.ico.

.PARAMETER OutDir
    The folder to write into. Default: src/Marquee.App/Packaging/Images.
#>
[CmdletBinding()]
param(
    [string]$Icon = (Join-Path $PSScriptRoot '..\..\src\Marquee.App\Assets\Marquee.ico'),
    [string]$OutDir = (Join-Path $PSScriptRoot '..\..\src\Marquee.App\Packaging\Images')
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

function Get-LargestFrame([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    if ($bytes.Length -lt 6 -or [BitConverter]::ToUInt16($bytes, 2) -ne 1) { throw "Not an .ico file: $(Split-Path $path -Leaf)" }
    $count = [BitConverter]::ToUInt16($bytes, 4)
    for ($i = 0; $i -lt $count; $i++) {
        $entry = 6 + 16 * $i
        $width = if ($bytes[$entry] -eq 0) { 256 } else { [int]$bytes[$entry] }
        if ($width -ne 256) { continue }
        $size = [int][BitConverter]::ToUInt32($bytes, $entry + 8)
        $offset = [int][BitConverter]::ToUInt32($bytes, $entry + 12)
        $isPng = $bytes[$offset] -eq 0x89 -and $bytes[$offset + 1] -eq 0x50 -and $bytes[$offset + 2] -eq 0x4E -and $bytes[$offset + 3] -eq 0x47
        if ($isPng) {
            $stream = [IO.MemoryStream]::new($bytes, $offset, $size)
            try {
                $decoded = [Drawing.Bitmap]::new($stream)
                try { return [Drawing.Bitmap]::new($decoded) } finally { $decoded.Dispose() }
            } finally { $stream.Dispose() }
        }
        $ico = [Drawing.Icon]::new($path, 256, 256)
        try { return $ico.ToBitmap() } finally { $ico.Dispose() }
    }
    throw "The icon has no 256 px frame: $(Split-Path $path -Leaf)"
}

function Save-Png($source, [int]$canvasWidth, [int]$canvasHeight, [int]$iconSize, [string]$file) {
    if ($iconSize -gt $source.Width -or $iconSize -gt $source.Height) { throw "Refusing to upscale to $iconSize px: $file" }
    $bitmap = [Drawing.Bitmap]::new($canvasWidth, $canvasHeight, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $graphics = [Drawing.Graphics]::FromImage($bitmap)
    $attributes = [Drawing.Imaging.ImageAttributes]::new()
    try {
        $graphics.Clear([Drawing.Color]::Transparent)
        $graphics.CompositingQuality = [Drawing.Drawing2D.CompositingQuality]::HighQuality
        $graphics.SmoothingMode = [Drawing.Drawing2D.SmoothingMode]::HighQuality
        $graphics.PixelOffsetMode = [Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $graphics.InterpolationMode = if ($iconSize -eq $source.Width) {
            [Drawing.Drawing2D.InterpolationMode]::NearestNeighbor   # the frame itself, pixel for pixel
        } else {
            [Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        }
        $attributes.SetWrapMode([Drawing.Drawing2D.WrapMode]::TileFlipXY)   # no fringe from outside the frame at the edges
        $x = [int](($canvasWidth - $iconSize) / 2)
        $y = [int](($canvasHeight - $iconSize) / 2)
        $target = [Drawing.Rectangle]::new($x, $y, $iconSize, $iconSize)
        $graphics.DrawImage($source, $target, 0, 0, $source.Width, $source.Height, [Drawing.GraphicsUnit]::Pixel, $attributes)
        $bitmap.Save($file, [Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $attributes.Dispose(); $graphics.Dispose(); $bitmap.Dispose()
    }
}

$iconPath = (Resolve-Path $Icon).Path
New-Item -ItemType Directory -Force $OutDir | Out-Null
$outPath = (Resolve-Path $OutDir).Path

# Name, canvas width, canvas height, icon size.
$images = [System.Collections.Generic.List[object]]::new()
foreach ($s in @(@(100, 44), @(125, 55), @(150, 66), @(200, 88))) {
    $images.Add(@("Square44x44Logo.scale-$($s[0]).png", $s[1], $s[1], $s[1]))
}
foreach ($t in 16, 24, 32, 48, 256) {
    $images.Add(@("Square44x44Logo.targetsize-$t.png", $t, $t, $t))
    $images.Add(@("Square44x44Logo.targetsize-${t}_altform-unplated.png", $t, $t, $t))
}
foreach ($s in @(@(100, 150), @(125, 188), @(150, 225))) {
    $images.Add(@("Square150x150Logo.scale-$($s[0]).png", $s[1], $s[1], $s[1]))
}
$images.Add(@('Wide310x150Logo.scale-100.png', 310, 150, 150))
foreach ($s in @(@(100, 50), @(125, 63), @(150, 75), @(200, 100))) {
    $images.Add(@("StoreLogo.scale-$($s[0]).png", $s[1], $s[1], $s[1]))
}

$source = Get-LargestFrame $iconPath
try {
    foreach ($image in $images) {
        Save-Png $source $image[1] $image[2] $image[3] (Join-Path $outPath $image[0])
        "wrote $($image[0]) ($($image[1])x$($image[2]))"
    }
} finally { $source.Dispose() }
"$($images.Count) images"
