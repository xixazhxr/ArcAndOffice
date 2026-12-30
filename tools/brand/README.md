# Brand assets — "Ampersand Seal"

ArcAndOffice shares its mark and logo typography with ArcAndLab Professionals (same parent brand).
`make_brand.py` is adapted from that repo's `tools/brand/make_brand.py`. Only the colours
(near-black tile and ink on cream, instead of deep green) and the wordmark ("Arc & Office",
no tagline) are different.

The mark is the italic ampersand of [Fraunces](https://github.com/googlefonts/fraunces), and the
wordmark is set in Fraunces too. The font is under the SIL Open Font License; the generated files
contain outlines, not the font.

| Colour | Hex | Use |
| :--- | :--- | :--- |
| Burnt orange (Pantone 2347 U) | `#E35205` | The ampersand, in the mark and the wordmark (same as ArcAndLab) |
| Ink | `#141312` | Tile, wordmark on light backgrounds |
| Cream | `#F6F2EA` | Wordmark on dark backgrounds |

## Regenerate

```powershell
python -m venv .venv; .venv\Scripts\pip install fonttools pillow
# Download into a fonts folder (from github.com/google/fonts, ofl/fraunces and ofl/inter):
#   Fraunces-Italic.ttf  <- Fraunces-Italic[SOFT,WONK,opsz,wght].ttf
#   Fraunces.ttf         <- Fraunces[SOFT,WONK,opsz,wght].ttf
.venv\Scripts\python -I make_brand.py <fonts-folder> <out-folder>
```

Copy the image outputs into `src/ArcAndOffice/Assets/` and `Brand.xaml` into
`src/ArcAndOffice/Views/`. `Brand.xaml` holds the mark and wordmark as vector geometry, plus the
`Brand.Mark` and `Brand.Wordmark` styles. Their colours come from the `Brand*Brush` keys in `Views/Theme.xaml`.

| File | Use |
| :--- | :--- |
| `AppIcon.ico` | Exe and window icon: 16–256 px; ≤48 px frames use the heavier small-size cut |
| `AppIcon.svg`, `AppIcon-{256,512,1024}.png` | Icon master and store/installer artwork |
| `Logo.svg` / `.png` | Horizontal lockup on light backgrounds |
| `Logo-OnDark.svg` / `.png` | Horizontal lockup on dark backgrounds |
| `_ico-frames-preview.png` | Every `.ico` frame on cream and dark grey, for checking small sizes (not copied) |
