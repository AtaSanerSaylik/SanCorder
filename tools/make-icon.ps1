# SanCorder logo -> multi-size .ico (PNG entries). Geometry mirrors src/SanCorder/UI/LogoRenderer.cs and ui/img/logo.svg
param([string]$Out = "$PSScriptRoot\..\src\SanCorder\Assets\sancorder.ico")
Add-Type -AssemblyName System.Drawing

function New-LogoBitmap([int]$size) {
    $bmp = New-Object System.Drawing.Bitmap($size, $size, [System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.CompositingQuality = 'HighQuality'
    $g.Clear([System.Drawing.Color]::Transparent)
    $k = $size / 64.0
    $g.ScaleTransform($k, $k)
    # tile
    $r = 15.0; $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $p.AddArc(0, 0, 2*$r, 2*$r, 180, 90); $p.AddArc(64-2*$r, 0, 2*$r, 2*$r, 270, 90)
    $p.AddArc(64-2*$r, 64-2*$r, 2*$r, 2*$r, 0, 90); $p.AddArc(0, 64-2*$r, 2*$r, 2*$r, 90, 90); $p.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0x17, 0x19, 0x1D))), $p)
    $small = $size -lt 32
    if (-not $small) {
        $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(128, 0xED, 0xE9, 0xE3), 3.6)
        $pen.StartCap = 'Round'; $pen.EndCap = 'Round'; $pen.LineJoin = 'Round'
        foreach ($c in @(@(12,21, 12,17, 12,12, 17,12, 21,12), @(43,12, 47,12, 52,12, 52,17, 52,21), @(52,43, 52,47, 52,52, 47,52, 43,52), @(21,52, 17,52, 12,52, 12,47, 12,43))) {
            $cp = New-Object System.Drawing.Drawing2D.GraphicsPath
            $cp.AddLine([single]$c[0], [single]$c[1], [single]$c[2], [single]$c[3])
            $cp.AddBezier([single]$c[2], [single]$c[3], [single]($c[2] + ($c[4]-$c[2])*0.66), [single]($c[3] + ($c[5]-$c[3])*0.66), [single]($c[6] + ($c[4]-$c[6])*0.66), [single]($c[7] + ($c[5]-$c[7])*0.66), [single]$c[6], [single]$c[7])
            $cp.AddLine([single]$c[6], [single]$c[7], [single]$c[8], [single]$c[9])
            $g.DrawPath($pen, $cp)
        }
    }
    # record dot: top-left, just inside the viewfinder frame (no frame at small sizes: same spot, a bit bigger)
    $dr = 3.7; $dc = 18.6; if ($small) { $dr = 4.4; $dc = 15.5 }
    $g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(255, 0xFF, 0x5B, 0x45))), [single]($dc-$dr), [single]($dc-$dr), [single](2*$dr), [single](2*$dr))
    $s = 1.0; if ($small) { $s = 1.3 }
    $g.TranslateTransform(32, 32); $g.ScaleTransform($s, $s); $g.TranslateTransform(-32, -32)
    $sp = New-Object System.Drawing.Drawing2D.GraphicsPath
    $sp.AddArc(25.5, 19.0, 13.0, 13.0, -20, -250)
    $sp.AddArc(25.5, 32.0, 13.0, 13.0, -90, 250)
    $spen = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(255, 0xED, 0xE9, 0xE3), 4.6)
    $spen.StartCap = 'Round'; $spen.EndCap = 'Round'; $spen.LineJoin = 'Round'
    $g.DrawPath($spen, $sp)
    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($sz in $sizes) {
    $b = New-LogoBitmap $sz
    $ms = New-Object System.IO.MemoryStream
    $b.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += ,($ms.ToArray()); $b.Dispose()
}
$fs = [System.IO.File]::Create($Out)
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $sz = $sizes[$i]; $d = if ($sz -ge 256) { 0 } else { $sz }
    $bw.Write([byte]$d); $bw.Write([byte]$d); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$pngs[$i].Length); $bw.Write([UInt32]$offset)
    $offset += $pngs[$i].Length
}
foreach ($png in $pngs) { $bw.Write($png) }
$bw.Close()
# preview png
$prev = New-LogoBitmap 256; $prev.Save(($Out -replace '\.ico$', '-256.png'), [System.Drawing.Imaging.ImageFormat]::Png); $prev.Dispose()
"wrote $Out"
