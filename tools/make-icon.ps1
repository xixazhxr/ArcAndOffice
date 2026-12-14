# Usage: powershell -File tools\make-icon.ps1   (writes src\QuotationCalculationGenerator\Assets\app.ico + logo.png)
param([string]$OutDir = (Join-Path $PSScriptRoot '..\src\QuotationCalculationGenerator\Assets'))
# Draws the app logo natively at each icon size (crisp, not downscaled) and packs a PNG-based .ico.
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

function Draw-Logo([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    $u = $S / 256.0

    # 1) Rounded-square tile with a navy -> blue gradient
    $tile = RoundRect (4*$u) (4*$u) (248*$u) (248*$u) (52*$u)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush(
        (New-Object System.Drawing.PointF(0, 0)), (New-Object System.Drawing.PointF($S, $S)),
        [System.Drawing.ColorTranslator]::FromHtml('#2E75B6'), [System.Drawing.ColorTranslator]::FromHtml('#173B5E'))
    $g.FillPath($grad, $tile)

    # 2) White quotation sheet with folded corner
    $dx = 58*$u; $dy = 36*$u; $dw = 124*$u; $dh = 166*$u; $fold = 34*$u
    $doc = New-Object System.Drawing.Drawing2D.GraphicsPath
    $doc.AddLines([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF($dx, $dy)),
        (New-Object System.Drawing.PointF(($dx + $dw - $fold), $dy)),
        (New-Object System.Drawing.PointF(($dx + $dw), ($dy + $fold))),
        (New-Object System.Drawing.PointF(($dx + $dw), ($dy + $dh))),
        (New-Object System.Drawing.PointF($dx, ($dy + $dh)))))
    $doc.CloseFigure()
    if ($S -ge 48) {   # soft shadow
        $sh = $doc.Clone(); $m = New-Object System.Drawing.Drawing2D.Matrix; $m.Translate(5*$u, 6*$u); $sh.Transform($m)
        $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(70, 0, 0, 0))), $sh)
    }
    $g.FillPath([System.Drawing.Brushes]::White, $doc)
    $foldPath = New-Object System.Drawing.Drawing2D.GraphicsPath
    $foldPath.AddLines([System.Drawing.PointF[]]@(
        (New-Object System.Drawing.PointF(($dx + $dw - $fold), $dy)),
        (New-Object System.Drawing.PointF(($dx + $dw - $fold), ($dy + $fold))),
        (New-Object System.Drawing.PointF(($dx + $dw), ($dy + $fold)))))
    $foldPath.CloseFigure()
    $g.FillPath((New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#C9D8E8'))), $foldPath)

    # 3) Text lines on the sheet (fewer at small sizes)
    $lineBrush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#9DB4CC'))
    $accentBrush = New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#1F4E79'))
    $lh = [Math]::Max(1.5, 11*$u)
    if ($S -ge 32) {
        $g.FillPath($accentBrush, (RoundRect ($dx + 18*$u) ($dy + 24*$u) (52*$u) $lh ($lh/2)))
        foreach ($i in 0..2) { $g.FillPath($lineBrush, (RoundRect ($dx + 18*$u) ($dy + (56 + $i*24)*$u) (88*$u) $lh ($lh/2))) }
    } else {
        foreach ($i in 0..2) { $g.FillRectangle($lineBrush, [float]($dx + 18*$u), [float]($dy + (34 + $i*34)*$u), [float](80*$u), [float][Math]::Max(1.6, 14*$u)) }
    }

    # 4) Gold "RM" coin badge, bottom-right, overlapping the sheet
    $cr = 64*$u; $cx = 182*$u; $cy = 178*$u
    $coinRect = New-Object System.Drawing.RectangleF(($cx - $cr), ($cy - $cr), (2*$cr), (2*$cr))
    if ($S -ge 32) { $g.FillEllipse((New-Object System.Drawing.SolidBrush([System.Drawing.Color]::FromArgb(80, 0, 0, 0))), ($coinRect.X + 4*$u), ($coinRect.Y + 6*$u), $coinRect.Width, $coinRect.Height) }
    $coinGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush($coinRect,
        [System.Drawing.ColorTranslator]::FromHtml('#FCD34D'), [System.Drawing.ColorTranslator]::FromHtml('#D97706'), 45)
    $g.FillEllipse($coinGrad, $coinRect)
    if ($S -ge 32) {
        $ring = New-Object System.Drawing.Pen([System.Drawing.Color]::FromArgb(200, 255, 255, 255), [float][Math]::Max(1, 6*$u))
        $g.DrawEllipse($ring, ($cx - $cr + 9*$u), ($cy - $cr + 9*$u), (2*$cr - 18*$u), (2*$cr - 18*$u))
    }
    if ($S -ge 24) {
        $font = New-Object System.Drawing.Font('Segoe UI', [float](50*$u), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
        $textRect = New-Object System.Drawing.RectangleF($coinRect.X, ($coinRect.Y + 2*$u), $coinRect.Width, $coinRect.Height)
        $g.DrawString('RM', $font, (New-Object System.Drawing.SolidBrush([System.Drawing.ColorTranslator]::FromHtml('#5B2E00'))), $textRect, $fmt)
    }

    $g.Dispose()
    return $bmp
}

$sizes = 16, 20, 24, 32, 40, 48, 64, 128, 256
$pngs = @()
foreach ($s in $sizes) {
    $bmp = Draw-Logo $s
    $ms = New-Object System.IO.MemoryStream
    $bmp.Save($ms, [System.Drawing.Imaging.ImageFormat]::Png)
    $pngs += , $ms.ToArray()
    if ($s -eq 256) { $bmp.Save((Join-Path $OutDir 'logo.png'), [System.Drawing.Imaging.ImageFormat]::Png) }
    $bmp.Dispose()
}

# ICO container: ICONDIR + ICONDIRENTRY[] + PNG payloads
$fs = [System.IO.File]::Create((Join-Path $OutDir 'app.ico'))
$bw = New-Object System.IO.BinaryWriter($fs)
$bw.Write([UInt16]0); $bw.Write([UInt16]1); $bw.Write([UInt16]$sizes.Count)
$offset = 6 + 16 * $sizes.Count
for ($i = 0; $i -lt $sizes.Count; $i++) {
    $s = $sizes[$i]; $len = $pngs[$i].Length
    $dim = if ($s -ge 256) { 0 } else { $s }
    $bw.Write([byte]$dim); $bw.Write([byte]$dim); $bw.Write([byte]0); $bw.Write([byte]0)
    $bw.Write([UInt16]1); $bw.Write([UInt16]32); $bw.Write([UInt32]$len); $bw.Write([UInt32]$offset)
    $offset += $len
}
foreach ($p in $pngs) { $bw.Write($p) }
$bw.Close()

# Preview sheet so every size can be eyeballed at once
$sheet = New-Object System.Drawing.Bitmap 720, 300
$g = [System.Drawing.Graphics]::FromImage($sheet); $g.Clear([System.Drawing.Color]::White)
$x = 10
foreach ($i in 0..($sizes.Count - 1)) {
    $img = [System.Drawing.Image]::FromStream((New-Object System.IO.MemoryStream(, $pngs[$i])))
    $g.DrawImageUnscaled($img, $x, 290 - $sizes[$i]); $x += $sizes[$i] + 12
}
$g.Dispose(); $sheet.Save((Join-Path $env:TEMP 'qcg-icon-preview.png'))
Get-ChildItem $OutDir | Select-Object Name, Length
