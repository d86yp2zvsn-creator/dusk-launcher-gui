# make_icon.ps1 - art\app.ico, DRAWN (original; no game art): a gold crescent on a dark crimson disc with a thin gold
# ring. Sizes 16, 24, 32, 48, 64, 128, 256 as PNG entries. Small sizes use a thicker crescent so it reads at 16 px.
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = $PSScriptRoot
New-Item -ItemType Directory -Force (Join-Path $root 'art') | Out-Null
$gold = [System.Drawing.Color]::FromArgb(255, 226, 190, 118)
$goldDark = [System.Drawing.Color]::FromArgb(255, 160, 122, 62)
$entries = @()
foreach ($n in 16, 24, 32, 48, 64, 128, 256) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    $pad = [Math]::Max(0.5, $n / 64)
    $rect = New-Object System.Drawing.RectangleF $pad, $pad, ($n - 2 * $pad - 1), ($n - 2 * $pad - 1)
    # disc
    $bg = New-Object System.Drawing.Drawing2D.LinearGradientBrush $rect, ([System.Drawing.Color]::FromArgb(255, 110, 16, 24)), ([System.Drawing.Color]::FromArgb(255, 28, 8, 12)), 60
    $g.FillEllipse($bg, $rect)
    # ring
    if ($n -ge 24) { $pen = New-Object System.Drawing.Pen $gold, ([Math]::Max(1, $n / 28)); $g.DrawEllipse($pen, $rect) }
    # crescent = moon disc minus an offset disc (thicker at small sizes)
    $m = $n * 0.64
    $moon = New-Object System.Drawing.RectangleF (($n - $m) / 2 - $n * 0.03), (($n - $m) / 2), $m, $m
    $shift = if ($n -le 24) { 0.42 } elseif ($n -le 48) { 0.36 } else { 0.32 }
    # the crescent on its own transparent layer: fill the moon disc, then ERASE the offset disc with anti-aliased
    # edges (a clip region leaves a jagged inner edge)
    # drawn at 4x and scaled down (supersampled), so the erased inner edge is smooth
    $k = 4; $bigN = $n * $k
    $layer = New-Object System.Drawing.Bitmap $bigN, $bigN, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $lg = [System.Drawing.Graphics]::FromImage($layer); $lg.SmoothingMode = 'AntiAlias'; $lg.Clear([System.Drawing.Color]::Transparent)
    $bigMoon = New-Object System.Drawing.RectangleF ($moon.X * $k), ($moon.Y * $k), ($m * $k), ($m * $k)
    $mb = New-Object System.Drawing.Drawing2D.LinearGradientBrush $bigMoon, $gold, $goldDark, 60
    $lg.FillEllipse($mb, $bigMoon)
    $lg.CompositingMode = [System.Drawing.Drawing2D.CompositingMode]::SourceCopy
    $lg.FillEllipse((New-Object System.Drawing.SolidBrush ([System.Drawing.Color]::Transparent)), ($bigMoon.X + $m * $k * $shift), ($bigMoon.Y - $m * $k * 0.10), ($m * $k * 0.98), ($m * $k * 0.98))
    $lg.Dispose()
    $g.InterpolationMode = 'HighQualityBicubic'; $g.PixelOffsetMode = 'HighQuality'
    $g.DrawImage($layer, (New-Object System.Drawing.Rectangle 0, 0, $n, $n))
    $layer.Dispose()
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    if ($n -eq 256) { $bmp.Save((Join-Path $root 'art\app_256.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    if ($n -eq 32) { $bmp.Save((Join-Path $root 'art\app_32.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
    $entries += , @($n, $ms.ToArray())
}
$out = New-Object System.IO.MemoryStream
$w = New-Object System.IO.BinaryWriter $out
$w.Write([UInt16]0); $w.Write([UInt16]1); $w.Write([UInt16]$entries.Count)
$offset = 6 + 16 * $entries.Count
foreach ($e in $entries) {
    $n = $e[0]; $d = $e[1]
    $w.Write([byte]($n % 256)); $w.Write([byte]($n % 256)); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([UInt16]1); $w.Write([UInt16]32); $w.Write([UInt32]$d.Length); $w.Write([UInt32]$offset)
    $offset += $d.Length
}
foreach ($e in $entries) { $w.Write($e[1]) }
[System.IO.File]::WriteAllBytes((Join-Path $root 'art\app.ico'), $out.ToArray())
'icon: ' + (Get-Item (Join-Path $root 'art\app.ico')).Length + ' bytes'
