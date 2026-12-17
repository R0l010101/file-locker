# Draws FileLocker.ico (a white padlock on a blue tile) in the sizes Windows uses.
# Only needed if you want to change the icon:  powershell -ExecutionPolicy Bypass -File installer\make-icon.ps1
Add-Type -AssemblyName System.Drawing
$out = Join-Path (Split-Path $PSScriptRoot) 'FileLocker.ico'
$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256

function New-RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object Drawing.Drawing2D.GraphicsPath
    $d = 2 * $r
    $p.AddArc($x, $y, $d, $d, 180, 90); $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90); $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure(); $p
}

$pngs = foreach ($s in $sizes) {
    $bmp = New-Object Drawing.Bitmap($s, $s, [Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'
    $u = $s / 32.0                                     # drawn on a 32-unit grid

    $tile = New-RoundRect (0.5 * $u) (0.5 * $u) (31 * $u) (31 * $u) (7 * $u)
    $g.FillPath((New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(47, 91, 234))), $tile)

    $white = [Drawing.Color]::White
    $pen = New-Object Drawing.Pen($white, [Math]::Max(1.6, 3.2 * $u))
    $g.DrawArc($pen, 10.5 * $u, 5.5 * $u, 11 * $u, 12 * $u, 180, 180)              # shackle
    $g.DrawLine($pen, 10.5 * $u, 11.5 * $u, 10.5 * $u, 15 * $u)
    $g.DrawLine($pen, 21.5 * $u, 11.5 * $u, 21.5 * $u, 15 * $u)
    $g.FillPath((New-Object Drawing.SolidBrush $white), (New-RoundRect (7 * $u) (14 * $u) (18 * $u) (13.5 * $u) (2.5 * $u)))   # body

    if ($s -ge 20) {                                                               # keyhole
        $blue = New-Object Drawing.SolidBrush ([Drawing.Color]::FromArgb(47, 91, 234))
        $g.FillEllipse($blue, 14.2 * $u, 17.3 * $u, 3.6 * $u, 3.6 * $u)
        $g.FillRectangle($blue, 15.2 * $u, 19.5 * $u, 1.6 * $u, 4.5 * $u)
    }
    $g.Dispose()
    $ms = New-Object IO.MemoryStream
    $bmp.Save($ms, [Drawing.Imaging.ImageFormat]::Png); $bmp.Dispose()
    , $ms.ToArray()
}

# ICO container with PNG images
$fs = [IO.File]::Create($out); $w = New-Object IO.BinaryWriter($fs)
$w.Write([uint16]0); $w.Write([uint16]1); $w.Write([uint16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $b = if ($s -ge 256) { 0 } else { $s }
    $w.Write([byte]$b); $w.Write([byte]$b); $w.Write([byte]0); $w.Write([byte]0)
    $w.Write([uint16]1); $w.Write([uint16]32); $w.Write([uint32]$pngs[$i].Length); $w.Write([uint32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($p in $pngs) { $w.Write($p) }
$w.Close()
"Wrote $out"
