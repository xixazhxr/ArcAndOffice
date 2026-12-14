# Usage:
#   powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1 -Style Aurora      # writes Assets\app.ico + logo.png
#   powershell -ExecutionPolicy Bypass -File tools\make-icon.ps1 -Style Monogram -OutDir C:\temp\icons
# Styles: Aurora (gradient receipt), Monogram (Q + equals), Fintech (dark tile, cards, RM badge), Classic (original).
# Draws the logo natively at each icon size (crisp, not downscaled), packs a PNG-based .ico and writes a preview sheet.
param(
    [ValidateSet('Aurora', 'Monogram', 'Fintech', 'Classic')][string]$Style = 'Aurora',
    [string]$OutDir = (Join-Path $PSScriptRoot '..\src\QuotationCalculationGenerator\Assets')
)
Add-Type -AssemblyName System.Drawing
New-Item -ItemType Directory -Force $OutDir | Out-Null

function C([string]$hex, [int]$alpha = 255) {
    $c = [System.Drawing.ColorTranslator]::FromHtml($hex)
    return [System.Drawing.Color]::FromArgb($alpha, $c.R, $c.G, $c.B)
}
function P([float]$x, [float]$y) { New-Object System.Drawing.PointF($x, $y) }
function Brush([string]$hex, [int]$alpha = 255) { New-Object System.Drawing.SolidBrush((C $hex $alpha)) }

function RoundRect([float]$x, [float]$y, [float]$w, [float]$h, [float]$r) {
    $p = New-Object System.Drawing.Drawing2D.GraphicsPath
    $r = [Math]::Max(0.01, [Math]::Min($r, [Math]::Min($w, $h) / 2))
    $d = $r * 2
    $p.AddArc($x, $y, $d, $d, 180, 90)
    $p.AddArc($x + $w - $d, $y, $d, $d, 270, 90)
    $p.AddArc($x + $w - $d, $y + $h - $d, $d, $d, 0, 90)
    $p.AddArc($x, $y + $h - $d, $d, $d, 90, 90)
    $p.CloseFigure()
    return $p
}

# Rounded tile with a diagonal multi-stop gradient and a soft top highlight.
function Tile($g, [int]$S, [string[]]$stops, [bool]$highlight = $true) {
    $u = $S / 256.0
    $tile = RoundRect (6*$u) (6*$u) (244*$u) (244*$u) (60*$u)
    $grad = New-Object System.Drawing.Drawing2D.LinearGradientBrush((P 0 0), (P $S $S), (C $stops[0]), (C $stops[-1]))
    if ($stops.Count -gt 2) {
        $blend = New-Object System.Drawing.Drawing2D.ColorBlend($stops.Count)
        $blend.Colors = [System.Drawing.Color[]]($stops | ForEach-Object { C $_ })
        $blend.Positions = [float[]](0..($stops.Count - 1) | ForEach-Object { $_ / ($stops.Count - 1) })
        $grad.InterpolationColors = $blend
    }
    $g.FillPath($grad, $tile)
    if ($highlight -and $S -ge 32) {
        $g.SetClip($tile)
        $hl = New-Object System.Drawing.Drawing2D.LinearGradientBrush((P 0 -1), (P 0 ($S * 0.6)), (C '#FFFFFF' 40), (C '#FFFFFF' 0))
        $hl.WrapMode = 'TileFlipXY'
        $g.FillRectangle($hl, 0, 0, $S, [float]($S * 0.6 - 1))
        $g.ResetClip()
    }
    return $tile
}

# --- Style 1: Aurora — vivid indigo→violet→pink tile, white receipt with a zig-zag edge, gradient "total" bar ---
function Draw-Aurora($g, [int]$S) {
    $u = $S / 256.0
    [void](Tile $g $S @('#4F46E5', '#9333EA', '#EC4899'))

    $x = 64*$u; $y = 44*$u; $w = 128*$u; $h = 168*$u; $r = 18*$u
    $teeth = if ($S -ge 32) { 6 } else { 3 }
    $tooth = $w / $teeth; $depth = 14*$u
    $rc = New-Object System.Drawing.Drawing2D.GraphicsPath
    $rc.AddArc($x, $y, 2*$r, 2*$r, 180, 90)
    $rc.AddArc($x + $w - 2*$r, $y, 2*$r, 2*$r, 270, 90)
    $pts = @((P ($x + $w) ($y + $h)))
    for ($i = $teeth - 1; $i -ge 0; $i--) {
        $pts += P ($x + ($i + 0.5) * $tooth) ($y + $h - $depth)
        $pts += P ($x + $i * $tooth) ($y + $h)
    }
    $rc.AddLines([System.Drawing.PointF[]]$pts)
    $rc.CloseFigure()
    if ($S -ge 48) {
        $sh = $rc.Clone(); $m = New-Object System.Drawing.Drawing2D.Matrix; $m.Translate(0, 6*$u); $sh.Transform($m)
        $g.FillPath((Brush '#1E1B4B' 38), $sh)
    }
    $g.FillPath([System.Drawing.Brushes]::White, $rc)

    $line = Brush '#C7D2FE'
    $lh = [Math]::Max(2, 12*$u)
    if ($S -ge 32) {
        $g.FillPath($line, (RoundRect ($x + 22*$u) ($y + 30*$u) (60*$u) $lh ($lh/2)))
        $g.FillPath($line, (RoundRect ($x + 22*$u) ($y + 56*$u) (84*$u) $lh ($lh/2)))
        $g.FillPath($line, (RoundRect ($x + 22*$u) ($y + 82*$u) (70*$u) $lh ($lh/2)))
    } else {
        $g.FillRectangle($line, [float]($x + 22*$u), [float]($y + 36*$u), [float](80*$u), [float]$lh)
        $g.FillRectangle($line, [float]($x + 22*$u), [float]($y + 72*$u), [float](64*$u), [float]$lh)
    }
    $barY = $y + 112*$u; $barH = [Math]::Max(3, 22*$u)
    $bar = RoundRect ($x + 22*$u) $barY (84*$u) $barH ($barH/2)
    $barGrad = New-Object System.Drawing.Drawing2D.LinearGradientBrush((P ($x + 22*$u) 0), (P ($x + 106*$u) 0), (C '#6366F1'), (C '#EC4899'))
    $g.FillPath($barGrad, $bar)
}

# --- Style 2: Monogram — teal→sky tile, bold white "Q" ring whose tail is a slash, "=" inside (quote + calculate) ---
function Draw-Monogram($g, [int]$S) {
    $u = $S / 256.0
    [void](Tile $g $S @('#0D9488', '#0EA5E9', '#2563EB'))
    $cx = 124*$u; $cy = 120*$u; $r = 72*$u
    $stroke = [Math]::Max(2.4, 30*$u)
    $pen = New-Object System.Drawing.Pen([System.Drawing.Color]::White, [float]$stroke)
    $pen.StartCap = 'Round'; $pen.EndCap = 'Round'
    if ($S -ge 48) {
        $shadowPen = New-Object System.Drawing.Pen((C '#0C4A6E' 70), [float]$stroke)
        $g.DrawEllipse($shadowPen, [float]($cx - $r), [float]($cy - $r + 6*$u), [float](2*$r), [float](2*$r))
    }
    $g.DrawEllipse($pen, [float]($cx - $r), [float]($cy - $r), [float](2*$r), [float](2*$r))
    $g.DrawLine($pen, (P ($cx + 30*$u) ($cy + 42*$u)), (P ($cx + 66*$u) ($cy + 70*$u)))   # short Q tail
    if ($S -ge 24) {
        $eq = New-Object System.Drawing.Pen((C '#FDE68A'), [float][Math]::Max(2, 16*$u))
        $eq.StartCap = 'Round'; $eq.EndCap = 'Round'
        $g.DrawLine($eq, (P ($cx - 26*$u) ($cy - 14*$u)), (P ($cx + 26*$u) ($cy - 14*$u)))
        $g.DrawLine($eq, (P ($cx - 26*$u) ($cy + 14*$u)), (P ($cx + 26*$u) ($cy + 14*$u)))
    }
}

# --- Style 3: Fintech — dark slate tile, frosted back card + white front card, lime "RM" badge ---
function Draw-Fintech($g, [int]$S) {
    $u = $S / 256.0
    $tile = Tile $g $S @('#1E293B', '#0F172A') $false
    $g.DrawPath((New-Object System.Drawing.Pen((C '#64748B' 150), [float][Math]::Max(1, 3*$u))), $tile)   # keeps the edge visible on dark taskbars
    if ($S -ge 32) {   # faint lime glow from the badge corner
        $g.SetClip($tile)
        $glow = New-Object System.Drawing.Drawing2D.GraphicsPath
        $glow.AddEllipse([float](110*$u), [float](110*$u), [float](220*$u), [float](220*$u))
        $pg = New-Object System.Drawing.Drawing2D.PathGradientBrush($glow)
        $pg.CenterColor = C '#A3E635' 90; $pg.SurroundColors = [System.Drawing.Color[]]@((C '#A3E635' 0))
        $g.FillPath($pg, $glow)
        $g.ResetClip()
    }
    # back card (tilted, translucent)
    $back = RoundRect (52*$u) (40*$u) (120*$u) (150*$u) (20*$u)
    $m = New-Object System.Drawing.Drawing2D.Matrix; $m.RotateAt(-10, (P (112*$u) (115*$u))); $back.Transform($m)
    $g.FillPath((Brush '#FFFFFF' 60), $back)
    # front card
    $fx = 74*$u; $fy = 56*$u; $fw = 120*$u; $fh = 150*$u
    $g.FillPath([System.Drawing.Brushes]::White, (RoundRect $fx $fy $fw $fh (20*$u)))
    $line = Brush '#CBD5E1'; $dark = Brush '#0F172A'
    $lh = [Math]::Max(2, 12*$u)
    if ($S -ge 32) {
        $g.FillPath($dark, (RoundRect ($fx + 20*$u) ($fy + 24*$u) (44*$u) $lh ($lh/2)))
        $g.FillPath($line, (RoundRect ($fx + 20*$u) ($fy + 50*$u) (80*$u) $lh ($lh/2)))
        $g.FillPath($line, (RoundRect ($fx + 20*$u) ($fy + 74*$u) (60*$u) $lh ($lh/2)))
    } else {
        $g.FillRectangle($line, [float]($fx + 20*$u), [float]($fy + 36*$u), [float](70*$u), [float]$lh)
    }
    # lime badge
    $br = 50*$u; $bx = 188*$u; $by = 186*$u
    $g.FillEllipse((Brush '#0F172A'), [float]($bx - $br - 8*$u), [float]($by - $br - 8*$u), [float](2*$br + 16*$u), [float](2*$br + 16*$u))
    $g.FillEllipse((Brush '#A3E635'), [float]($bx - $br), [float]($by - $br), [float](2*$br), [float](2*$br))
    if ($S -ge 32) {
        $font = New-Object System.Drawing.Font('Segoe UI', [float](38*$u), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
        $g.DrawString('RM', $font, $dark, (New-Object System.Drawing.RectangleF(($bx - $br), ($by - $br + 2*$u), (2*$br), (2*$br))), $fmt)
    }
}

# --- Original logo, kept for comparison ---
function Draw-Classic($g, [int]$S) {
    $u = $S / 256.0
    $tile = RoundRect (4*$u) (4*$u) (248*$u) (248*$u) (52*$u)
    $g.FillPath((New-Object System.Drawing.Drawing2D.LinearGradientBrush((P 0 0), (P $S $S), (C '#2E75B6'), (C '#173B5E'))), $tile)
    $dx = 58*$u; $dy = 36*$u; $dw = 124*$u; $dh = 166*$u; $fold = 34*$u
    $doc = New-Object System.Drawing.Drawing2D.GraphicsPath
    $doc.AddLines([System.Drawing.PointF[]]@((P $dx $dy), (P ($dx + $dw - $fold) $dy), (P ($dx + $dw) ($dy + $fold)), (P ($dx + $dw) ($dy + $dh)), (P $dx ($dy + $dh))))
    $doc.CloseFigure()
    $g.FillPath([System.Drawing.Brushes]::White, $doc)
    $lb = Brush '#9DB4CC'
    foreach ($i in 0..2) { $g.FillRectangle($lb, [float]($dx + 18*$u), [float]($dy + (40 + $i*30)*$u), [float](80*$u), [float][Math]::Max(1.6, 12*$u)) }
    $cr = 64*$u; $cx = 182*$u; $cy = 178*$u
    $rect = New-Object System.Drawing.RectangleF(($cx - $cr), ($cy - $cr), (2*$cr), (2*$cr))
    $g.FillEllipse((New-Object System.Drawing.Drawing2D.LinearGradientBrush($rect, (C '#FCD34D'), (C '#D97706'), 45)), $rect)
    if ($S -ge 24) {
        $font = New-Object System.Drawing.Font('Segoe UI', [float](50*$u), [System.Drawing.FontStyle]::Bold, [System.Drawing.GraphicsUnit]::Pixel)
        $fmt = New-Object System.Drawing.StringFormat; $fmt.Alignment = 'Center'; $fmt.LineAlignment = 'Center'
        $g.DrawString('RM', $font, (Brush '#5B2E00'), $rect, $fmt)
    }
}

function Draw-Logo([int]$S) {
    $bmp = New-Object System.Drawing.Bitmap $S, $S, ([System.Drawing.Imaging.PixelFormat]::Format32bppArgb)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.SmoothingMode = 'AntiAlias'; $g.PixelOffsetMode = 'HighQuality'; $g.TextRenderingHint = 'AntiAliasGridFit'
    $g.Clear([System.Drawing.Color]::Transparent)
    & "Draw-$Style" $g $S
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

# Preview sheet: every size on a light and a dark strip (taskbar-like), to judge legibility.
$sheet = New-Object System.Drawing.Bitmap 720, 600
$g = [System.Drawing.Graphics]::FromImage($sheet)
$g.Clear((C '#F3F4F6')); $g.FillRectangle((Brush '#1F2937'), 0, 300, 720, 300)
foreach ($band in 0, 300) {
    $x = 10
    foreach ($i in 0..($sizes.Count - 1)) {
        $img = [System.Drawing.Image]::FromStream((New-Object System.IO.MemoryStream(, $pngs[$i])))
        $g.DrawImageUnscaled($img, $x, $band + 290 - $sizes[$i]); $x += $sizes[$i] + 12
    }
}
$g.Dispose(); $sheet.Save((Join-Path $env:TEMP "qcg-icon-preview-$Style.png"))
Get-ChildItem $OutDir | Select-Object Name, Length
