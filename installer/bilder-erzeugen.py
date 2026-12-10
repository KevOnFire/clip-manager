# Erzeugt die Bilder für den Installations-Assistenten aus dem Clippy-Logo.
# Aufruf (einmalig, Ergebnis liegt im Repo): python installer/bilder-erzeugen.py
import math
from pathlib import Path
from PIL import Image, ImageDraw, ImageFilter, ImageFont

# Schrift für den Schriftzug (Inter Bold, unter Linux z.B. Paket fonts-inter)
FONT = "/usr/share/fonts/opentype/inter/Inter-Bold.otf"

root = Path(__file__).resolve().parent
logo = Image.open(root.parent / "src/ClipManager/Assets/clippy-large.png").convert("RGBA")

def lerp(a, b, t):
    return tuple(round(a[i] + (b[i] - a[i]) * t) for i in range(3))

def seitenbild(w, h):
    # Dunkler Hintergrund mit Verlauf in den Logo-Farben (lila oben, weinrot unten)
    img = Image.new("RGBA", (w, h))
    px = img.load()
    top, mid, bottom = (34, 26, 66), (52, 22, 48), (20, 20, 24)
    for y in range(h):
        t = y / (h - 1)
        c = lerp(top, mid, t / 0.55) if t < 0.55 else lerp(mid, bottom, (t - 0.55) / 0.45)
        for x in range(w):
            # leichte Abdunklung zum Rand hin
            d = abs(x - w / 2) / (w / 2)
            f = 1 - 0.25 * d * d
            px[x, y] = (round(c[0] * f), round(c[1] * f), round(c[2] * f), 255)
    # Leuchten hinter dem Logo
    glow = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    gd = ImageDraw.Draw(glow)
    cx, cy, r = w // 2, int(h * 0.40), int(w * 0.42)
    gd.ellipse((cx - r, cy - r, cx + r, cy + r), fill=(170, 110, 255, 150))
    glow = glow.filter(ImageFilter.GaussianBlur(w * 0.12))
    img = Image.alpha_composite(img, glow)
    # Filmstreifen-Löcher links und rechts
    holes = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    d = ImageDraw.Draw(holes)
    hole, gap = max(6, w // 30), max(10, w // 18)
    for y in range(gap // 2, h, hole + gap):
        for x in (w // 22, w - w // 22 - hole):
            d.rounded_rectangle((x, y, x + hole, y + hole * 1.4), radius=hole // 4, fill=(255, 255, 255, 26))
    img = Image.alpha_composite(img, holes)
    # Logo
    size = int(w * 0.78)
    l = logo.resize((size, size), Image.LANCZOS)
    img.alpha_composite(l, (cx - size // 2, cy - size // 2))
    # Schriftzug "Clippy" unter dem Logo
    text = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    td = ImageDraw.Draw(text)
    font = ImageFont.truetype(FONT, int(w * 0.17))
    box = td.textbbox((0, 0), "Clippy", font=font)
    tx = (w - (box[2] - box[0])) // 2 - box[0]
    ty = int(h * 0.70)
    td.text((tx, ty), "Clippy", font=font, fill=(255, 255, 255, 235))
    img = Image.alpha_composite(img, text)
    return img.convert("RGB")

def kleinbild(s):
    return logo.resize((s, s), Image.LANCZOS)

# Inno Setup wählt die passende Größe selbst (100 %, 150 %, 200 %)
for scale in (100, 150, 200):
    w, h = round(164 * scale / 100), round(314 * scale / 100)
    seitenbild(w, h).save(root / f"seite-{scale}.png", optimize=True)
    s = round(55 * scale / 100)
    kleinbild(s).save(root / f"logo-{scale}.png", optimize=True)
print("fertig")
