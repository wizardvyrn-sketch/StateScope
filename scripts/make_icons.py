"""Make the app icons (PNG per size + Windows .ico) from the source icon image.

The source (1.63C) is one 1254x1254 icon on a white background: a rounded
square with large corners. Every size is made by downscaling the cropped master.

    python -X utf8 scripts/make_icons.py <icon-source.webp|png>   # crop the master from the source, then make the sizes
    python -X utf8 scripts/make_icons.py                   # remake the sizes from assets/icon/master.png

Output: assets/icon/master.png, assets/icon/icon-<N>.png, assets/icon/StateScope.ico
"""
from __future__ import annotations

import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "assets" / "icon"

# The icon in the source (1254x1254): the rounded square's outer border, measured from the pixels
# (first / last non-white pixel; the corner fits a circle of radius ~294). Inset by 2 px so no white fringe stays.
SOURCE_SIZE = (1254, 1254)
MASTER_BOX = (38, 38, 1214, 1218)  # left, top, right (exclusive), bottom (exclusive) -> 1176 x 1180
CORNER_RADIUS = 292
SUPERSAMPLE = 4

# Windows icon sizes (.ico holds up to 256) and other common sizes (PNG only).
ICO_SIZES = [16, 20, 24, 32, 40, 48, 64, 72, 96, 128, 256]
PNG_SIZES = sorted(set(ICO_SIZES + [192, 512]))


def crop_master(sheet_path: Path) -> Image.Image:
    sheet = Image.open(sheet_path).convert("RGBA")
    if sheet.size != SOURCE_SIZE:
        raise SystemExit(f"unexpected source size {sheet.size}; measure MASTER_BOX and CORNER_RADIUS again")
    icon = sheet.crop(MASTER_BOX)
    w, h = icon.size
    # Outside the rounded corners is the source's background: make it transparent (anti-aliased mask).
    mask = Image.new("L", (w * SUPERSAMPLE, h * SUPERSAMPLE), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (0, 0, w * SUPERSAMPLE - 1, h * SUPERSAMPLE - 1), radius=CORNER_RADIUS * SUPERSAMPLE, fill=255
    )
    icon.putalpha(mask.resize((w, h), Image.LANCZOS))
    # Pad to a square (the master is slightly taller than wide).
    side = max(w, h)
    square = Image.new("RGBA", (side, side), (0, 0, 0, 0))
    square.paste(icon, ((side - w) // 2, (side - h) // 2), icon)
    return square


def make_sizes(master: Image.Image) -> None:
    images = {}
    for n in PNG_SIZES:
        img = master.resize((n, n), Image.LANCZOS)
        if n <= 48:
            # Small sizes lose the thin lines; a light sharpen keeps the outline readable.
            img = img.filter(ImageFilter.UnsharpMask(radius=0.6, percent=60, threshold=2))
        img.save(OUT / f"icon-{n}.png", optimize=True)
        images[n] = img
    images[256].save(OUT / "StateScope.ico", sizes=[(n, n) for n in ICO_SIZES], append_images=[images[n] for n in ICO_SIZES if n != 256])
    print(f"wrote {len(PNG_SIZES)} PNGs and StateScope.ico ({len(ICO_SIZES)} sizes) to {OUT.relative_to(ROOT)}")


def main() -> int:
    OUT.mkdir(parents=True, exist_ok=True)
    if len(sys.argv) > 1:
        master = crop_master(Path(sys.argv[1]))
        master.save(OUT / "master.png", optimize=True)
        print(f"wrote master.png ({master.size[0]}x{master.size[1]})")
    else:
        master = Image.open(OUT / "master.png").convert("RGBA")
    make_sizes(master)
    return 0


if __name__ == "__main__":
    sys.exit(main())
