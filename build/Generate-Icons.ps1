<#
.SYNOPSIS
    Generates the SystemMonitor app/widget icon assets.

.DESCRIPTION
    Draws a simple monitor-with-bars glyph (rounded monitor outline,
    three ascending bars, stand) at a large master size, then renders
    every size the manifest and packaging pipeline consume:

      StoreLogo.png                                        50x50
      Square44x44Logo.scale-100/200/400.png                44/88/176
      Square44x44Logo.targetsize-{16,24,32,48,256}.png     (plated, blue)
      Square44x44Logo.targetsize-{16,24,32,48,256}_altform-unplated.png (white)
      Square150x150Logo.scale-100/200/400.png              150/300/600
      Wide310x150Logo.scale-100/200.png                    310x150 / 620x300
      SplashScreen.scale-200.png                           1240x600
      LockScreenLogo.scale-200.png                         48x48

    Transparent background; the blue glyph reads on light and dark
    surfaces, the unplated variant is white for dark taskbar surfaces.
    Re-running overwrites the assets in SystemMonitor\Assets.

    Absolute-path safe: every path is derived from $PSScriptRoot.
#>
[CmdletBinding()]
param(
    [string] $AssetsDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "SystemMonitor\Assets")
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing

if (-not (Test-Path -LiteralPath $AssetsDir -PathType Container)) {
    New-Item -ItemType Directory -Path $AssetsDir -Force | Out-Null
}

function New-GlyphBitmap([int]$size, [System.Drawing.Color]$color) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.Clear([System.Drawing.Color]::Transparent)

        $u = $size / 100.0
        $pen = New-Object System.Drawing.Pen($color, [single](5.0 * $u))
        $brush = New-Object System.Drawing.SolidBrush($color)

        # Monitor outline: rounded rect from (12,14) to (88,72).
        $radius = 8.0 * $u
        $path = New-Object System.Drawing.Drawing2D.GraphicsPath
        $x0 = 12.0 * $u; $y0 = 14.0 * $u; $w = 76.0 * $u; $h = 58.0 * $u
        $d = 2 * $radius
        $path.AddArc($x0, $y0, $d, $d, 180, 90)
        $path.AddArc($x0 + $w - $d, $y0, $d, $d, 270, 90)
        $path.AddArc($x0 + $w - $d, $y0 + $h - $d, $d, $d, 0, 90)
        $path.AddArc($x0, $y0 + $h - $d, $d, $d, 90, 90)
        $path.CloseFigure()
        $g.DrawPath($pen, $path)

        # Three ascending bars inside the screen.
        $barW = 11.0 * $u
        $baseY = 62.0 * $u
        $heights = @(18.0, 30.0, 42.0)
        for ($i = 0; $i -lt 3; $i++) {
            $bx = (24.0 + $i * 19.0) * $u
            $bh = $heights[$i] * $u
            $g.FillRectangle($brush, [single]$bx, [single]($baseY - $bh), [single]$barW, [single]$bh)
        }

        # Stand: vertical neck + horizontal foot.
        $g.FillRectangle($brush, [single](46.0 * $u), [single](72.0 * $u), [single](8.0 * $u), [single](10.0 * $u))
        $g.FillRectangle($brush, [single](32.0 * $u), [single](82.0 * $u), [single](36.0 * $u), [single](5.0 * $u))

        $pen.Dispose(); $brush.Dispose(); $path.Dispose()
    }
    finally { $g.Dispose() }
    return $bmp
}

function Save-Resized([System.Drawing.Bitmap]$master, [int]$w, [int]$h, [string]$path) {
    $bmp = New-Object System.Drawing.Bitmap($w, $h)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.SmoothingMode = [System.Drawing.Drawing2D.SmoothingMode]::AntiAlias
        $g.PixelOffsetMode = [System.Drawing.Drawing2D.PixelOffsetMode]::HighQuality
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.DrawImage($master, 0, 0, $w, $h)
    }
    finally { $g.Dispose() }
    try { $bmp.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
    finally { $bmp.Dispose() }
    Write-Host "wrote $path ($w x $h)"
}

$blue = [System.Drawing.Color]::FromArgb(255, 76, 194, 255)
$white = [System.Drawing.Color]::White

$masterBlue = New-GlyphBitmap 1024 $blue
$masterWhite = New-GlyphBitmap 1024 $white
try {
    # Store logo (manifest <Logo> and widget ProviderIcons).
    Save-Resized $masterBlue 50 50 (Join-Path $AssetsDir "StoreLogo.png")

    # Square44 (app list / widget icon), plated blue glyph.
    Save-Resized $masterBlue 44 44 (Join-Path $AssetsDir "Square44x44Logo.scale-100.png")
    Save-Resized $masterBlue 88 88 (Join-Path $AssetsDir "Square44x44Logo.scale-200.png")
    Save-Resized $masterBlue 176 176 (Join-Path $AssetsDir "Square44x44Logo.scale-400.png")

    # Target-size variants (taskbar/start), plated and unplated.
    foreach ($s in @(16, 24, 32, 48, 256)) {
        Save-Resized $masterBlue $s $s (Join-Path $AssetsDir "Square44x44Logo.targetsize-$s.png")
        Save-Resized $masterWhite $s $s (Join-Path $AssetsDir "Square44x44Logo.targetsize-${s}_altform-unplated.png")
    }

    # Square150 (start tile / widget screenshot).
    Save-Resized $masterBlue 150 150 (Join-Path $AssetsDir "Square150x150Logo.scale-100.png")
    Save-Resized $masterBlue 300 300 (Join-Path $AssetsDir "Square150x150Logo.scale-200.png")
    Save-Resized $masterBlue 600 600 (Join-Path $AssetsDir "Square150x150Logo.scale-400.png")

    # Wide tile: glyph centered on a transparent wide canvas.
    foreach ($pair in @(@(310, 150, "scale-100"), @(620, 300, "scale-200"))) {
        $w = $pair[0]; $h = $pair[1]; $suffix = $pair[2]
        $canvas = New-Object System.Drawing.Bitmap($w, $h)
        $g = [System.Drawing.Graphics]::FromImage($canvas)
        try {
            $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
            $g.Clear([System.Drawing.Color]::Transparent)
            $side = [int]($h * 0.8)
            $g.DrawImage($masterBlue, [int](($w - $side) / 2), [int](($h - $side) / 2), $side, $side)
        }
        finally { $g.Dispose() }
        $path = Join-Path $AssetsDir "Wide310x150Logo.$suffix.png"
        try { $canvas.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
        finally { $canvas.Dispose() }
        Write-Host "wrote $path ($w x $h)"
    }

    # Splash screen: glyph centered on a transparent wide canvas.
    $splash = New-Object System.Drawing.Bitmap(1240, 600)
    $g = [System.Drawing.Graphics]::FromImage($splash)
    try {
        $g.InterpolationMode = [System.Drawing.Drawing2D.InterpolationMode]::HighQualityBicubic
        $g.Clear([System.Drawing.Color]::Transparent)
        $g.DrawImage($masterBlue, 370, 50, 500, 500)
    }
    finally { $g.Dispose() }
    $path = Join-Path $AssetsDir "SplashScreen.scale-200.png"
    try { $splash.Save($path, [System.Drawing.Imaging.ImageFormat]::Png) }
    finally { $splash.Dispose() }
    Write-Host "wrote $path (1240 x 600)"

    # Lock screen logo (base 24x24, scale-200 = 48x48).
    Save-Resized $masterBlue 48 48 (Join-Path $AssetsDir "LockScreenLogo.scale-200.png")
}
finally {
    $masterBlue.Dispose(); $masterWhite.Dispose()
}

Write-Host "Done. Assets in $AssetsDir"
