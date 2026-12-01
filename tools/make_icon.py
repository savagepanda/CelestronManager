"""Draws the app icon (a telescope on a tripod pointing at a star) and writes
src/CelestronManager.App/Assets/app.ico (16-256 px).

    python tools/make_icon.py

Each size is drawn at 8x and scaled down; small sizes get thicker, simpler shapes.
"""
import io
import math
import struct
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

SIZES = [16, 20, 24, 32, 40, 48, 64, 128, 256]
OUT = Path(__file__).resolve().parent.parent / "src" / "CelestronManager.App" / "Assets"

NAVY_TOP = (12, 22, 48)
NAVY_BOTTOM = (30, 52, 100)
TUBE = (232, 236, 244)
TUBE_SHADE = (178, 188, 206)
ACCENT = (255, 159, 67)
LEGS = (170, 180, 198)
STAR = (255, 246, 214)


def rotated_rect(cx, cy, length, width, angle):
    """Corners of a rectangle centred on (cx, cy), long axis at `angle` radians (screen y down)."""
    ux, uy = math.cos(angle), -math.sin(angle)
    vx, vy = -uy, ux
    hl, hw = length / 2, width / 2
    return [
        (cx - ux * hl - vx * hw, cy - uy * hl - vy * hw),
        (cx + ux * hl - vx * hw, cy + uy * hl - vy * hw),
        (cx + ux * hl + vx * hw, cy + uy * hl + vy * hw),
        (cx - ux * hl + vx * hw, cy - uy * hl + vy * hw),
    ]


def sparkle(draw, cx, cy, r, color, thin):
    """Four-pointed star."""
    t = r * thin
    draw.polygon([(cx, cy - r), (cx + t, cy - t), (cx + r, cy), (cx + t, cy + t),
                  (cx, cy + r), (cx - t, cy + t), (cx - r, cy), (cx - t, cy - t)], fill=color)


def draw_icon(size):
    small = size <= 32
    s = size * 8
    img = Image.new("RGBA", (s, s), (0, 0, 0, 0))

    # Rounded-square background with a vertical gradient.
    grad = Image.new("RGBA", (s, s))
    gd = ImageDraw.Draw(grad)
    for y in range(s):
        t = y / (s - 1)
        gd.line([(0, y), (s, y)], fill=tuple(int(a + (b - a) * t) for a, b in zip(NAVY_TOP, NAVY_BOTTOM)) + (255,))
    mask = Image.new("L", (s, s), 0)
    margin = s * (0.03 if small else 0.06)
    ImageDraw.Draw(mask).rounded_rectangle([margin, margin, s - margin, s - margin], radius=s * 0.22, fill=255)
    img.paste(grad, (0, 0), mask)
    d = ImageDraw.Draw(img)

    # Background stars (large sizes only).
    if not small:
        for fx, fy, fr in [(0.22, 0.20, 0.012), (0.36, 0.33, 0.008), (0.16, 0.42, 0.009), (0.55, 0.14, 0.008), (0.84, 0.48, 0.010)]:
            d.ellipse([s * (fx - fr), s * (fy - fr), s * (fx + fr), s * (fy + fr)], fill=STAR + (200,))

    angle = math.radians(38)
    pivot = (s * 0.44, s * 0.56)

    # The star it points at, with a soft glow, and a faint beam towards it.
    star = (s * 0.77, s * 0.23)
    glow = Image.new("RGBA", (s, s), (0, 0, 0, 0))
    ImageDraw.Draw(glow).ellipse([star[0] - s * 0.13, star[1] - s * 0.13, star[0] + s * 0.13, star[1] + s * 0.13], fill=ACCENT + (120,))
    glow = glow.filter(ImageFilter.GaussianBlur(s * 0.05))
    img.alpha_composite(glow)
    d = ImageDraw.Draw(img)
    sparkle(d, *star, s * (0.13 if small else 0.10), STAR, 0.22 if small else 0.16)

    # Tripod.
    leg_w = int(s * (0.065 if small else 0.035))
    foot_y = s * 0.88
    for fx in (0.22, 0.44, 0.66):
        d.line([pivot, (s * fx, foot_y)], fill=LEGS, width=leg_w)
    d.ellipse([pivot[0] - s * 0.06, pivot[1] - s * 0.06, pivot[0] + s * 0.06, pivot[1] + s * 0.06], fill=(90, 100, 120))

    # Tube: body, shaded underside, accent ring at the front, eyepiece at the back.
    length, width = s * 0.56, s * (0.21 if small else 0.18)
    tube_c = (pivot[0] + math.cos(angle) * s * 0.03, pivot[1] - math.sin(angle) * s * 0.03 - s * 0.02)
    d.polygon(rotated_rect(*tube_c, length, width, angle), fill=TUBE)
    shade_off = width * 0.28
    sc = (tube_c[0] + math.sin(angle) * shade_off, tube_c[1] + math.cos(angle) * shade_off)
    d.polygon(rotated_rect(*sc, length, width * 0.44, angle), fill=TUBE_SHADE)
    front = (tube_c[0] + math.cos(angle) * length * 0.43, tube_c[1] - math.sin(angle) * length * 0.43)
    d.polygon(rotated_rect(*front, length * 0.16, width * 1.12, angle), fill=ACCENT)
    if not small:
        back = (tube_c[0] - math.cos(angle) * length * 0.55, tube_c[1] + math.sin(angle) * length * 0.55)
        d.polygon(rotated_rect(*back, length * 0.1, width * 0.45, angle), fill=(60, 66, 80))

    return img.resize((size, size), Image.LANCZOS)


def write_ico(images, path):
    """ICO with PNG-compressed entries (supported since Windows Vista)."""
    blobs = []
    for im in images:
        buf = io.BytesIO()
        im.save(buf, format="PNG")
        blobs.append(buf.getvalue())
    header = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries = b""
    for im, blob in zip(images, blobs):
        w, h = im.size
        entries += struct.pack("<BBBBHHII", w % 256, h % 256, 0, 0, 1, 32, len(blob), offset)
        offset += len(blob)
    path.write_bytes(header + entries + b"".join(blobs))


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    images = [draw_icon(n) for n in SIZES]
    write_ico(images, OUT / "app.ico")
    print(f"Wrote {OUT / 'app.ico'}")


if __name__ == "__main__":
    main()
