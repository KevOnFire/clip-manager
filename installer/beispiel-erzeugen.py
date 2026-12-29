"""Baut den Beispiel-Clip für die Tour (src/ClipManager/Assets/beispiel.mp4) und das Bild für die Einrichtung.

Alles selbst gezeichnet und selbst erzeugt, nichts Fremdes drin: erst ein Ladebildschirm, dann ein kleines Spiel, mittendrin eine Pause.
Tonspuren wie bei Clippy: Alles, Spiel, Mikro, Discord, Musik (die Stimmen sind nur Gebrabbel).
Aufruf: python3 beispiel-erzeugen.py <Zielordner>   (braucht numpy, pillow und ffmpeg)
"""
import math, random, subprocess, sys, wave
from multiprocessing import Pool
from pathlib import Path
import numpy as np
from PIL import Image, ImageChops, ImageDraw, ImageFilter

W, H, FPS, SECONDS = 1280, 720, 60, 14
LOAD, PAUSE, GO = 1.8, 6.0, 8.6          # Laden bis, Pause ab, weiter ab
OUT = Path(sys.argv[1] if len(sys.argv) > 1 else ".")
random.seed(7)
STARS = [(random.random(), random.random(), random.choice([1, 1, 2, 3])) for _ in range(150)]
HILLS = [[random.uniform(.2, 1) for _ in range(40)] for _ in range(2)]
# Gegner: Zeit des Treffers (Spielzeit), Höhe, Farbe
HITS = [(0.9, .35, 0), (1.7, .62, 1), (2.5, .30, 2), (3.4, .66, 0), (4.7, .40, 1), (5.3, .58, 2), (5.9, .33, 0), (6.7, .52, 1), (7.4, .36, 2), (8.3, .47, 3)]
COLORS = [(255, 92, 138), (90, 200, 255), (160, 120, 255), (255, 190, 70)]


def game_time(t):
    return 0 if t < LOAD else min(t, PAUSE) - LOAD + max(0, t - GO)


def ship_y(g):
    points = [(-1, .5)] + [(h[0] - .22, h[1]) for h in HITS] + [(99, .47)]
    for (a, ya), (b, yb) in zip(points, points[1:]):
        if g <= b:
            k = max(0, min(1, (g - a) / (b - a)))
            k = k * k * (3 - 2 * k)
            return ya + (yb - ya) * k
    return .5


def draw_game(g):
    base = np.zeros((H, W, 3), np.float32)
    y = np.linspace(0, 1, H)[:, None]
    base[:] = np.stack([18 + 40 * y, 10 + 12 * y, 42 + 60 * y], -1)
    img = Image.fromarray(base.astype(np.uint8))
    d = ImageDraw.Draw(img)
    for sx, sy, s in STARS:
        x = (sx - g * .05 * s) % 1 * W
        d.ellipse([x, sy * H * .8, x + s, sy * H * .8 + s], fill=(200, 200, 235) if s > 1 else (110, 105, 150))
    moon = Image.new("L", (W, H))
    m = ImageDraw.Draw(moon)
    m.ellipse([930, 90, 1090, 250], fill=255)
    m.ellipse([895, 72, 1050, 227], fill=0)
    img.paste((255, 150, 120), mask=moon.filter(ImageFilter.GaussianBlur(1)))
    for layer, (speed, top, color) in enumerate([(60, 200, (38, 22, 74)), (140, 120, (24, 14, 50))]):
        step, shift = 110, g * speed
        pts = [(0, H)]
        for i in range(int(W / step) + 3):
            k = i + int(shift // step)
            pts.append((i * step - shift % step, H - top * HILLS[layer][k % 40]))
        d.polygon(pts + [(W + 200, H)], fill=color)
    glow = Image.new("RGB", (W, H))
    e = ImageDraw.Draw(glow)
    sy = ship_y(g) * H
    shake = 0
    for at, hy, c in HITS:
        big, col = c == 3, COLORS[c]
        x0, yy = 880, hy * H
        size = 52 if big else 26
        dt = g - at
        if -1.6 < dt < 0:                                   # Gegner kommt von rechts
            x = x0 - dt * 330
            wob = math.sin(g * 7 + at) * 8
            pts = [(x + math.cos(a) * size * (1 if i % 2 else .62), yy + wob + math.sin(a) * size * (1 if i % 2 else .62))
                   for i, a in enumerate(np.linspace(g * 2, g * 2 + math.tau, 13)[:-1])]
            e.polygon(pts, outline=col, width=5)
            e.ellipse([x - 7, yy + wob - 7, x + 7, yy + wob + 7], fill=col)
        if -.22 < dt < 0:                                   # Schuss
            x = 270 + (dt + .22) / .22 * (x0 - 270)
            e.rounded_rectangle([x - 60, yy - 3, x + 10, yy + 3], 3, fill=(255, 240, 180))
        life = 1.3 if big else .7
        if 0 <= dt < life:                                  # Explosion
            k = dt / life
            r = random.Random(at)
            for _ in range(130 if big else 46):
                a, v = r.uniform(0, math.tau), r.uniform(.2, 1) * (430 if big else 210)
                px, py = x0 + math.cos(a) * v * k ** .6, yy + math.sin(a) * v * k ** .6
                s = (1 - k) * r.uniform(2, 9 if big else 6)
                f = 1 - k * .6
                e.ellipse([px - s, py - s, px + s, py + s], fill=tuple(int(v * f) for v in (col if r.random() < .7 else (255, 235, 190))))
            rr = (420 if big else 150) * k ** .5
            f = (1 - k) ** 1.5
            e.ellipse([x0 - rr, yy - rr, x0 + rr, yy + rr], outline=tuple(int(v * f) for v in col), width=max(1, int(9 * f)))
            shake = max(shake, (14 if big else 4) * (1 - k) ** 2)
    x = 200
    e.polygon([(x + 62, sy), (x - 30, sy - 30), (x - 12, sy), (x - 30, sy + 30)], fill=(120, 235, 255))
    e.polygon([(x + 34, sy), (x - 6, sy - 10), (x - 6, sy + 10)], fill=(20, 40, 80))
    fl = 34 + 16 * math.sin(g * 60)
    e.polygon([(x - 16, sy - 9), (x - 16 - fl, sy), (x - 16, sy + 9)], fill=(255, 170, 70))
    blur = glow.resize((W // 4, H // 4)).filter(ImageFilter.GaussianBlur(6)).resize((W, H))
    img = ImageChops.add(ImageChops.add(img, blur), glow)
    d = ImageDraw.Draw(img)                                  # Anzeige oben: Treffer als Punkte
    for i, (at, _, c) in enumerate(HITS):
        on = g >= at
        cx = 40 + i * 30
        d.ellipse([cx - 9, 31, cx + 9, 49], fill=COLORS[c] if on else None, outline=(230, 225, 250), width=2)
    if shake:
        img = ImageChops.offset(img, int(math.sin(g * 90) * shake), int(math.cos(g * 77) * shake))
    return img


def frame(i):
    t = i / FPS
    if t < LOAD:
        img = Image.new("RGB", (W, H), (14, 12, 22))
        d = ImageDraw.Draw(img)
        a = t * 400
        d.arc([W / 2 - 46, H / 2 - 90, W / 2 + 46, H / 2 + 2], a, a + 250, fill=(120, 235, 255), width=9)
        d.rounded_rectangle([W / 2 - 220, H / 2 + 60, W / 2 + 220, H / 2 + 76], 8, fill=(44, 40, 62))
        k = min(1, t / (LOAD - .15)) ** .7
        d.rounded_rectangle([W / 2 - 220, H / 2 + 60, W / 2 - 220 + max(16, 440 * k), H / 2 + 76], 8, fill=(120, 235, 255))
    else:
        img = draw_game(game_time(t))
        if PAUSE <= t < GO:
            img = Image.blend(img.filter(ImageFilter.GaussianBlur(5)), Image.new("RGB", (W, H), (8, 6, 16)), .62)
            d = ImageDraw.Draw(img)
            for x in (-62, 22):
                d.rounded_rectangle([W / 2 + x, H / 2 - 74, W / 2 + x + 40, H / 2 + 74], 12, fill=(240, 238, 250))
    return img.tobytes()


SR = 48000
N = SR * SECONDS


def sound():
    t = np.arange(N) / SR
    rnd = np.random.default_rng(3)
    game, mic, discord, music = (np.zeros(N) for _ in range(4))

    def put(track, at, data):
        a = int(at * SR)
        track[a:a + len(data)] += data[:max(0, N - a)]

    def real(g):                                             # Spielzeit → Zeit im Clip
        return g + LOAD if g < PAUSE - LOAD else g + LOAD + GO - PAUSE

    playing = ((t >= LOAD) & (t < PAUSE)) | (t >= GO)
    hum = .05 * np.sin(math.tau * 62 * t) + .03 * np.sin(math.tau * 124.7 * t)
    game += hum * np.convolve(playing, np.ones(2400) / 2400, "same")
    for at, _, c in HITS:
        n = np.arange(int(.2 * SR)) / SR
        put(game, real(at) - .22, .28 * np.sin(math.tau * (1500 * n - 2600 * n ** 2)) * np.exp(-n * 14))
        big = c == 3
        n = np.arange(int((1.6 if big else .6) * SR)) / SR
        noise = np.convolve(rnd.normal(0, 1, len(n)), np.ones(24) / 24, "same")
        put(game, real(at), ((1.5 if big else .8) * noise + .5 * np.sin(math.tau * (90 * n - 24 * n ** 2))) * np.exp(-n * (3 if big else 8)))

    def babble(track, at, syllables, pitch, rise=0.0):       # Gebrabbel aus Vokalen, ohne Worte
        vowels = [(700, 1200), (400, 2000), (500, 900), (320, 2300), (600, 1700)]
        for i in range(syllables):
            n = np.arange(int(.15 * SR)) / SR
            f0 = pitch * (1 + .12 * math.sin(i * 2.1) + rise * i / syllables)
            f1, f2 = vowels[(i * 3 + int(at * 7)) % 5]
            s = sum(np.sin(math.tau * f0 * k * n) * (math.exp(-((f0 * k - f1) / 160) ** 2) + .6 * math.exp(-((f0 * k - f2) / 220) ** 2)) for k in range(1, 22))
            put(track, at + i * .17, .3 * s * np.sin(math.pi * n / n[-1]) ** .6)

    babble(mic, .5, 4, 125)
    babble(discord, 1.35, 5, 215)
    babble(mic, 2.9, 5, 130, .2)
    babble(discord, 4.3, 7, 220, .3)
    babble(discord, 6.6, 6, 205)
    babble(mic, 7.8, 4, 120)
    babble(mic, 9.4, 6, 135, .2)
    babble(discord, 10.6, 5, 225, .3)
    babble(mic, 12.55, 6, 160, .7)
    babble(discord, 12.7, 7, 250, .7)

    chords = [[57, 60, 64, 69], [53, 57, 60, 65], [60, 64, 67, 72], [55, 59, 62, 67]]
    beat = .25
    for i in range(int(SECONDS / beat)):
        chord = chords[i // 8 % 4]
        n = np.arange(int(.3 * SR)) / SR
        f = 440 * 2 ** ((chord[i % 4] + 12 - 69) / 12)
        put(music, i * beat, .10 * (np.sin(math.tau * f * n) + .3 * np.sin(math.tau * 2 * f * n)) * np.exp(-n * 9))
        if i % 2 == 0:
            b = 440 * 2 ** ((chord[0] - 24 - 69) / 12)
            put(music, i * beat, .22 * np.sin(math.tau * b * n) * np.exp(-n * 5))
        if i % 4 == 0:
            put(music, i * beat, .4 * np.sin(math.tau * (110 * n - 160 * n ** 2) * (n < .3)) * np.exp(-n * 16))
    fade = np.minimum(1, np.minimum(t / .3, (SECONDS - t) / .6))
    singles = [np.tanh(x) * fade for x in (game * .7, mic * .8, discord * .7, music * .7)]
    return [np.tanh(sum(singles) * .8), *singles]


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    args = ["ffmpeg", "-y", "-v", "error", "-f", "rawvideo", "-pix_fmt", "rgb24", "-s", f"{W}x{H}", "-r", str(FPS), "-i", "-"]
    for i, data in enumerate(sound()):
        name = OUT / f"spur{i}.wav"
        with wave.open(str(name), "wb") as w:
            w.setparams((1, 2, SR, 0, "NONE", ""))
            w.writeframes((np.clip(data, -1, 1) * 30000).astype("<i2").tobytes())
        args += ["-i", str(name)]
    args += ["-map", "0:v"] + [x for i in range(5) for x in ("-map", f"{i + 1}:a")]
    args += ["-c:v", "libx264", "-preset", "veryslow", "-crf", "25", "-pix_fmt", "yuv420p", "-g", "60",
             "-color_primaries", "bt709", "-color_trc", "bt709", "-colorspace", "bt709", "-vf", "scale=out_color_matrix=bt709",
             "-c:a", "aac", "-b:a", "80k", "-ac", "2", "-map_metadata", "-1", "-movflags", "+faststart", str(OUT / "beispiel.mp4")]
    ffmpeg = subprocess.Popen(args, stdin=subprocess.PIPE)
    with Pool() as pool:
        for data in pool.imap(frame, range(FPS * SECONDS), 8):
            ffmpeg.stdin.write(data)
    ffmpeg.stdin.close()
    if ffmpeg.wait():
        sys.exit("ffmpeg ging nicht")
    draw_game(4.78).save(OUT / "beispiel.jpg", quality=88)
    for i in range(5):
        (OUT / f"spur{i}.wav").unlink()


if __name__ == "__main__":
    main()
