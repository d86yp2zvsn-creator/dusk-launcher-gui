# make_icon.ps1 - art\app.ico (16..128 px, PNG entries) cropped from the moon face of art\background.jpg, and
# art\background.jpg itself copied from art_incoming\launcher_background.jpg (the owner's choice, 2026-11-27).
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Drawing
$root = $PSScriptRoot
New-Item -ItemType Directory -Force (Join-Path $root 'art') | Out-Null
Copy-Item (Join-Path $root 'art_incoming\launcher_background.jpg') (Join-Path $root 'art\background.jpg') -Force
$src = [System.Drawing.Image]::FromFile((Join-Path $root 'art\background.jpg'))
$crop = New-Object System.Drawing.Rectangle 196, 22, 250, 250          # the winged moon's face
$entries = @()
foreach ($n in 16, 24, 32, 48, 64, 128) {
    $bmp = New-Object System.Drawing.Bitmap $n, $n, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.InterpolationMode = 'HighQualityBicubic'; $g.SmoothingMode = 'AntiAlias'; $g.Clear([System.Drawing.Color]::Transparent)
    $path = New-Object System.Drawing.Drawing2D.GraphicsPath
    $path.AddEllipse(0, 0, $n - 1, $n - 1)
    $g.SetClip($path)
    $g.DrawImage($src, (New-Object System.Drawing.Rectangle 0, 0, $n, $n), $crop, [System.Drawing.GraphicsUnit]::Pixel)
    $g.ResetClip()
    if ($n -ge 32) { $pen = New-Object System.Drawing.Pen ([System.Drawing.Color]::FromArgb(255, 201, 166, 98)), ([Math]::Max(1, $n / 32)); $g.DrawEllipse($pen, 0.5, 0.5, $n - 1.5, $n - 1.5) }
    $g.Dispose()
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    $entries += , @($n, $ms.ToArray())
}
$src.Dispose()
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
