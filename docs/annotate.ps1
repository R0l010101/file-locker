# Marks up the guide screenshots: red boxes on what to click, and hides rows that aren't demo items.
# Run after make-screenshots.ps1:  powershell -ExecutionPolicy Bypass -File docs\annotate.ps1
Add-Type -AssemblyName System.Drawing
$img = Join-Path $PSScriptRoot 'img'

function Edit-Image([string]$name, [scriptblock]$draw) {
    $path = Join-Path $img "$name.png"
    $src = [Drawing.Image]::FromFile($path)
    $bmp = New-Object Drawing.Bitmap($src); $src.Dispose()
    $g = [Drawing.Graphics]::FromImage($bmp); $g.SmoothingMode = 'AntiAlias'
    & $draw $g $bmp
    $g.Dispose(); $bmp.Save($path); $bmp.Dispose()
}
function Box($g, $x, $y, $w, $h) { $pen = New-Object Drawing.Pen([Drawing.Color]::FromArgb(225, 29, 72), 3); $g.DrawRectangle($pen, $x, $y, $w, $h) }

# right-click menu: the "Lock with File Locker" item
Edit-Image 'use-2-menu' { param($g) Box $g 4 84 310 26 }

# after locking: the two locked items
Edit-Image 'use-4-locked' { param($g) Box $g 12 72 760 66 }

# File Locker window: keep only the demo rows (HR Files, Sales Report); blank out everything below them
Edit-Image 'use-6-app' { param($g, $b)
    $g.FillRectangle([Drawing.Brushes]::White, 10, 264, $b.Width - 20, 260)
}
'annotated'
