"""Generate the ArcAndOffice "Ampersand Seal" brand assets.

The same mark and logo typography as the sister app ArcAndLab Professionals (Fraunces' italic
ampersand on a rounded tile, the wordmark in Fraunces), in the ArcAndOffice colours: burnt orange
on a near-black tile, near-black ink on cream.

usage: python -I make_brand.py <fonts_dir> <out_dir>
"""
import re
import sys
from pathlib import Path

from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont
from fontTools.pens.svgPathPen import SVGPathPen
from fontTools.pens.boundsPen import BoundsPen
from fontTools.pens.transformPen import TransformPen
from PIL import Image, ImageDraw, ImageFont

FONTS, OUT = Path(sys.argv[1]), Path(sys.argv[2])
OUT.mkdir(parents=True, exist_ok=True)

INK, ORANGE, CREAM = "#141312", "#E35205", "#F6F2EA"
RADIUS = 0.225          # tile corner radius as a fraction of its side
NAME = "Arc &amp; Office"

# Variable-font locations (identical to ArcAndLab). Large sizes use the display optical size;
# small sizes use the text optical size and a heavier weight so the mark survives 16 px.
AMP_LARGE = {"opsz": 144, "wght": 500, "SOFT": 0, "WONK": 1}
AMP_SMALL = {"opsz": 9, "wght": 700, "SOFT": 0, "WONK": 1}
WORD = {"opsz": 144, "wght": 500, "SOFT": 0, "WONK": 0}

# The wordmark: plain Fraunces with the italic Fraunces ampersand in orange.
WORD_PARTS = (("Arc ", "word"), ("&", "amp"), (" Office", "word"))


# ---------------------------------------------------------------- outlines (SVG)
class Outline:
    def __init__(self, file, loc):
        self.font = instantiateVariableFont(TTFont(FONTS / file), loc)
        self.gs = self.font.getGlyphSet()
        self.cmap = self.font.getBestCmap()
        self.upm = self.font["head"].unitsPerEm
        self.hmtx = self.font["hmtx"]

    def run(self, text, size, x, baseline, tracking=0.0):
        """Return (svg path d, bounds, end x) for text set on a baseline."""
        s = size / self.upm
        svg, bounds = SVGPathPen(self.gs), BoundsPen(self.gs)
        for ch in text:
            name = self.cmap[ord(ch)]
            m = (s, 0, 0, -s, x, baseline)
            self.gs[name].draw(TransformPen(svg, m))
            self.gs[name].draw(TransformPen(bounds, m))
            x += self.hmtx[name][0] * s + tracking
        return svg.getCommands(), bounds.bounds, x - tracking


# ---------------------------------------------------------------- raster (PNG)
def axis_tags(file):
    return [a.axisTag for a in TTFont(FONTS / file)["fvar"].axes]


def pil_font(file, size, loc):
    f = ImageFont.truetype(str(FONTS / file), size, layout_engine=ImageFont.Layout.BASIC)
    f.set_variation_by_axes([loc[tag] for tag in axis_tags(file)])
    return f


def tile(n, ss=4):
    """Ink rounded-square tile, supersampled for smooth corners."""
    big = Image.new("RGBA", (n * ss, n * ss), (0, 0, 0, 0))
    ImageDraw.Draw(big).rounded_rectangle(
        (0, 0, n * ss - 1, n * ss - 1), radius=RADIUS * n * ss, fill=INK)
    return big.resize((n, n), Image.LANCZOS)


def amp_ratio(n):
    return 0.70 if n <= 32 else 0.64 if n <= 64 else 0.60


def icon_png(n):
    loc = AMP_SMALL if n <= 48 else AMP_LARGE
    ref = pil_font("Fraunces-Italic.ttf", 1000, loc)
    l, t, r, b = ref.getbbox("&")
    f = pil_font("Fraunces-Italic.ttf", round(1000 * amp_ratio(n) * n / (b - t)), loc)
    l, t, r, b = f.getbbox("&")
    img = tile(n)
    ImageDraw.Draw(img).text((n / 2 - (l + r) / 2, n / 2 - (t + b) / 2), "&", font=f, fill=ORANGE)
    return img


# ---------------------------------------------------------------- icon master SVG
amp_large = Outline("Fraunces-Italic.ttf", AMP_LARGE)


def icon_svg_group(side, x0=0.0, y0=0.0):
    _, (l, b0, r, t0), _ = amp_large.run("&", 1000, 0, 0)
    size = 1000 * amp_ratio(side) * side / (t0 - b0)
    _, (l, b0, r, t0), _ = amp_large.run("&", size, 0, 0)
    x = x0 + side / 2 - (l + r) / 2
    base = y0 + side / 2 - (b0 + t0) / 2
    d, _, _ = amp_large.run("&", size, x, base)
    return (f'<rect x="{x0:g}" y="{y0:g}" width="{side:g}" height="{side:g}" '
            f'rx="{RADIUS * side:g}" fill="{INK}"/>'
            f'<path d="{d}" fill="{ORANGE}"/>')


def write_svg(name, w, h, body):
    (OUT / name).write_text(
        f'<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {w:g} {h:g}" '
        f'width="{w:g}" height="{h:g}" role="img" aria-label="{NAME}">'
        f"<title>{NAME}</title>{body}</svg>\n", encoding="utf-8")


write_svg("AppIcon.svg", 1024, 1024, icon_svg_group(1024))

# ---------------------------------------------------------------- lockup (icon + wordmark)
word = Outline("Fraunces.ttf", WORD)
amp_word = Outline("Fraunces-Italic.ttf", AMP_LARGE)
FILES = {"word": ("Fraunces.ttf", WORD, word), "amp": ("Fraunces-Italic.ttf", AMP_LARGE, amp_word)}

ICON, GAP, WSIZE = 640, 144, 208


def lockup_runs():
    """Runs of [outline, pil file, loc, text, x, baseline, role]; the wordmark's cap height is centred on the icon."""
    runs, cursor = [], ICON + GAP
    for text, role in WORD_PARTS:
        file, loc, ol = FILES[role]
        _, _, end = ol.run(text, WSIZE, cursor, 0)
        runs.append([ol, file, loc, text, cursor, 0.0, role])
        cursor = end
    _, (_, cap_top, _, _), _ = word.run("A", WSIZE, 0, 0)  # svg y grows downward: cap_top < 0
    shift = ICON / 2 - cap_top / 2
    for r in runs:
        r[5] += shift
    return runs, cursor


RUNS, LOCK_W = lockup_runs()
LOCK_H = ICON
LIGHT = {"word": INK, "amp": ORANGE}
DARK = {"word": CREAM, "amp": ORANGE}


def lockup_svg(name, colors):
    body = [icon_svg_group(ICON)]
    for ol, _, _, text, x, base, role in RUNS:
        d, _, _ = ol.run(text, WSIZE, x, base)
        body.append(f'<path d="{d}" fill="{colors[role]}"/>')
    write_svg(name, LOCK_W, LOCK_H, "".join(body))


def lockup_png(name, colors, height):
    k = height / LOCK_H
    img = Image.new("RGBA", (round(LOCK_W * k), height), (0, 0, 0, 0))
    img.alpha_composite(icon_png(round(ICON * k)), (0, 0))
    draw = ImageDraw.Draw(img)
    for _, file, loc, text, x, base, role in RUNS:
        draw.text((x * k, base * k), text, font=pil_font(file, round(WSIZE * k), loc),
                  fill=colors[role], anchor="ls")
    img.save(OUT / name)


lockup_svg("Logo.svg", LIGHT)
lockup_svg("Logo-OnDark.svg", DARK)
lockup_png("Logo.png", LIGHT, 256)
lockup_png("Logo-OnDark.png", DARK, 256)

# ---------------------------------------------------------------- PNGs + ICO
for n in (1024, 512, 256):
    icon_png(n).save(OUT / f"AppIcon-{n}.png")

ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 96, 128, 256]
frames = {n: icon_png(n) for n in ICO_SIZES}
frames[256].save(OUT / "AppIcon.ico", format="ICO", sizes=[(n, n) for n in ICO_SIZES],
                 append_images=[frames[n] for n in ICO_SIZES if n != 256])

# Contact sheet of every .ico frame on cream and on a dark taskbar grey, for checking small sizes by eye.
sheet = Image.new("RGBA", (sum(ICO_SIZES) + 24 * len(ICO_SIZES) + 24, 2 * 256 + 72), CREAM)
sheet.alpha_composite(Image.new("RGBA", (sheet.width, 256 + 36), "#3A3836"), (0, 256 + 36))
x = 24
for n in ICO_SIZES:
    sheet.alpha_composite(frames[n], (x, 18 + 256 - n))
    sheet.alpha_composite(frames[n], (x, 256 + 54 + 256 - n))
    x += n + 24
sheet.save(OUT / "_ico-frames-preview.png")

# ---------------------------------------------------------------- Brand.xaml
# Vector outlines for WPF, so the app draws the exact logo without bundling a font.
# "F1" selects the nonzero fill rule that TrueType outlines need.


def xaml_path(d):
    d = re.sub(r"-?\d+\.?\d*(?:e-?\d+)?", lambda m: f"{float(m.group()):.1f}".rstrip("0").rstrip("."), d)
    return "F1 " + re.sub(r"\s+", " ", re.sub(r"([MLCQZ])", r" \1 ", d)).strip()


# The mark: small-size cut, its bounding box normalised to 0,0 and 1000 units tall.
amp_small = Outline("Fraunces-Italic.ttf", AMP_SMALL)
_, (l, t, r, b), _ = amp_small.run("&", 1000, 0, 0)
k = 1000 / (b - t)
mark_d, _, _ = amp_small.run("&", 1000 * k, -l * k, -t * k)

# The wordmark at font size 100, text-size optical cut: it is shown at 16-40 px.
UI_WORD = {"opsz": 24, "wght": 500, "SOFT": 0, "WONK": 0}
UI_AMP = {"opsz": 24, "wght": 500, "SOFT": 0, "WONK": 1}
ui = {"word": Outline("Fraunces.ttf", UI_WORD), "amp": Outline("Fraunces-Italic.ttf", UI_AMP)}
FS = 100


def wordmark_runs(dx, dy):
    word_d, amp_d, x, boxes = [], "", 0.0, []
    for text, role in WORD_PARTS:
        d, box, x = ui[role].run(text, FS, x + dx, dy)
        x -= dx
        boxes.append(box)
        if role == "amp":
            amp_d = d
        else:
            word_d.append(d)
    return " ".join(word_d), amp_d, boxes


_, _, boxes = wordmark_runs(0, 0)
x0, y0 = min(bx[0] for bx in boxes), min(bx[1] for bx in boxes)
word_d, amp_d, boxes = wordmark_runs(-x0, -y0)
word_w, word_h = max(bx[2] for bx in boxes), max(bx[3] for bx in boxes)

BRAND_XAML = f"""<ResourceDictionary xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
                    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">

    <!-- GENERATED by tools/brand/make_brand.py - edit the script, not this file.

         The "Ampersand Seal" brand shared with ArcAndLab Professionals: Fraunces' italic ampersand
         on a near-black tile, and the wordmark "{NAME}" in Fraunces (SIL Open Font License).
         The shapes are outlines, so no font is bundled. Colours come from Theme.xaml. -->

    <!-- Mark glyph: small optical size, bounding box normalised to 1000 units tall. -->
    <Geometry x:Key="Geometry.BrandAmpersand">{xaml_path(mark_d)}</Geometry>

    <!-- Wordmark, set at font size {FS}. -->
    <Geometry x:Key="Geometry.BrandWordmark">{xaml_path(word_d)}</Geometry>
    <Geometry x:Key="Geometry.BrandWordmarkAmpersand">{xaml_path(amp_d)}</Geometry>

    <!-- The mark as a control, sized for the title bar. Proportions follow the small app-icon
         frames: corner radius 22.5 % of the side, glyph 70 % of the height (Padding = 15 % of the side).
         For large sizes use the Assets/AppIcon-256.png image instead. -->
    <Style x:Key="Brand.Mark" TargetType="ContentControl">
        <Setter Property="Width" Value="22" />
        <Setter Property="Height" Value="22" />
        <Setter Property="Padding" Value="3.3" />
        <Setter Property="Focusable" Value="False" />
        <Setter Property="IsTabStop" Value="False" />
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="ContentControl">
                    <Border Background="{{StaticResource BrandTileBrush}}" CornerRadius="5" Padding="{{TemplateBinding Padding}}">
                        <Path Data="{{StaticResource Geometry.BrandAmpersand}}" Fill="{{StaticResource BrandMarkBrush}}"
                              Stretch="Uniform" HorizontalAlignment="Center" VerticalAlignment="Center" />
                    </Border>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

    <!-- "{NAME}" on one line. Height sets the size: font size = Height x {FS / word_h:.3f}. -->
    <Style x:Key="Brand.Wordmark" TargetType="ContentControl">
        <Setter Property="Height" Value="{round(19 * word_h / FS, 1)}" />
        <Setter Property="Focusable" Value="False" />
        <Setter Property="IsTabStop" Value="False" />
        <Setter Property="Template">
            <Setter.Value>
                <ControlTemplate TargetType="ContentControl">
                    <Viewbox Stretch="Uniform">
                        <Canvas Width="{word_w:.1f}" Height="{word_h:.1f}">
                            <Path Data="{{StaticResource Geometry.BrandWordmark}}" Fill="{{StaticResource BrandTextBrush}}" />
                            <Path Data="{{StaticResource Geometry.BrandWordmarkAmpersand}}" Fill="{{StaticResource BrandMarkBrush}}" />
                        </Canvas>
                    </Viewbox>
                </ControlTemplate>
            </Setter.Value>
        </Setter>
    </Style>

</ResourceDictionary>
"""
(OUT / "Brand.xaml").write_text(BRAND_XAML, encoding="utf-8")
print("wrote", sorted(p.name for p in OUT.iterdir()))
print("wordmark", round(word_w, 1), "x", round(word_h, 1))
