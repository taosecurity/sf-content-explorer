"""Draws the app's icon: a magnifying glass over a ringed planet whose surface is lines of records, one of them found.

Run: python -I tools\\make_icon.py  (needs Pillow 13). Writes src/ContentExplorer.App/Assets/sf-content-explorer.ico
and packaging/linux/icons/hicolor/<size>/apps/sf-content-explorer.png. Both are in the repository, so a build doesn't
need this. The tile and its colors are those of BejView's icon.
"""
import os

from PIL import Image, ImageChops, ImageDraw

ROOT = os.path.normpath(os.path.join(os.path.dirname(os.path.abspath(__file__)), ".."))
NAME = "sf-content-explorer"
ICO = os.path.join(ROOT, "src", "ContentExplorer.App", "Assets", NAME + ".ico")
LINUX = os.path.join(ROOT, "packaging", "linux", "icons", "hicolor")
ICO_SIZES = (16, 20, 24, 32, 40, 48, 64, 128, 256)
LINUX_SIZES = (16, 22, 24, 32, 48, 64, 128, 256, 512)

TILE = (30, 33, 48, 255)
GLASS = (52, 60, 88, 255)
BODY = (36, 41, 61, 255)
LINE = (230, 233, 240, 255)
FOUND = (255, 196, 61, 255)
ORBIT = (126, 168, 232, 255)


def draw(size: int) -> Image.Image:
    small = size <= 24          # too few pixels for the ring around the planet and for five lines
    s = size * (16 if small else 8)  # drawn large, then shrunk for smooth edges
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    d = ImageDraw.Draw(img)
    d.rounded_rectangle([0, 0, s - 1, s - 1], radius=s * 0.22, fill=TILE)

    cx, cy, r = s * 0.44, s * 0.44, s * 0.33          # the glass
    rim = s * (0.085 if small else 0.06)
    d.line([cx + r * 0.6, cy + r * 0.6, s * 0.86, s * 0.86], fill=FOUND, width=round(s * 0.12))
    d.ellipse([s * 0.80, s * 0.80, s * 0.92, s * 0.92], fill=FOUND)  # a round end to the handle
    d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=FOUND)
    d.ellipse([cx - r + rim, cy - r + rim, cx + r - rim, cy + r - rim], fill=GLASS)

    # the planet: lines of records, cut to a circle
    p = r * (0.62 if small else 0.54)
    rows = 3 if small else 5
    lines = Image.new("RGBA", (s, s), BODY)
    ld = ImageDraw.Draw(lines)
    pitch = 2 * p / rows
    for i in range(rows):
        top = cy - p + i * pitch
        ld.rectangle([cx - p, top + pitch * 0.14, cx + p, top + pitch * 0.86], fill=FOUND if i == rows // 2 else LINE)
    disc = Image.new("L", (s, s), 0)
    ImageDraw.Draw(disc).ellipse([cx - p, cy - p, cx + p, cy + p], fill=255)
    lines.putalpha(ImageChops.multiply(lines.getchannel("A"), disc))

    if small:
        img.alpha_composite(lines)
    else:
        # the ring, tilted: its far half goes behind the planet and its near half in front
        ring = Image.new("RGBA", (s, s), (0, 0, 0, 0))
        a, b = r * 0.80, r * 0.24
        ImageDraw.Draw(ring).ellipse([cx - a, cy - b, cx + a, cy + b], outline=ORBIT, width=round(s * 0.026))
        near = ring.copy()
        near.paste((0, 0, 0, 0), [0, 0, s, round(cy)])
        for layer in (ring, lines, near):
            img.alpha_composite(layer if layer is lines else layer.rotate(24, Image.BICUBIC, center=(cx, cy)))
    return img.resize((size, size), Image.LANCZOS)


def main() -> int:
    os.makedirs(os.path.dirname(ICO), exist_ok=True)
    images = [draw(n) for n in ICO_SIZES]
    images[-1].save(ICO, sizes=[(n, n) for n in ICO_SIZES], append_images=images[:-1])
    print("wrote", ICO)
    for n in LINUX_SIZES:
        folder = os.path.join(LINUX, f"{n}x{n}", "apps")
        os.makedirs(folder, exist_ok=True)
        draw(n).save(os.path.join(folder, NAME + ".png"))
    print("wrote", LINUX, "sizes", ", ".join(map(str, LINUX_SIZES)))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
