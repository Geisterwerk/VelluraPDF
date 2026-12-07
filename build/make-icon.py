"""Erzeugt das App-Symbol (PNG, ICO, ICNS) ohne Fremdbibliotheken.

Aufruf: python build/make-icon.py  ->  src/VelluraPdf.App/Assets/vellura.{png,ico,icns}
Motiv: abgerundetes Quadrat im Akzentverlauf, darauf ein weißes Blatt mit Eselsohr und Textzeilen,
quer darüber eine Banderole mit dem Schriftzug „PDF“.
Alle Größen entstehen aus demselben Motiv, damit Taskleiste und Logo in der App gleich aussehen.
"""
import os
import struct
import zlib

OUT = os.path.join(os.path.dirname(__file__), "..", "src", "VelluraPdf.App", "Assets")
# Verlauf um die Markenfarbe #007D7D
TOP, BOTTOM = (0x14, 0x96, 0x96), (0x00, 0x68, 0x68)
INK = (0x00, 0x7D, 0x7D)
BAND = (0xD8, 0x5A, 0x30)  # Korallton als Signal für den Dateityp
SS = 4  # Überabtastung je Achse


def rounded(x, y, x0, y0, x1, y1, r):
    if not (x0 <= x <= x1 and y0 <= y <= y1):
        return False
    cx = min(max(x, x0 + r), x1 - r)
    cy = min(max(y, y0 + r), y1 - r)
    return (x - cx) ** 2 + (y - cy) ** 2 <= r * r


def ring(u, v, x0, y0, x1, y1, r, w):
    """Rand der Breite w eines abgerundeten Rechtecks."""
    return rounded(u, v, x0, y0, x1, y1, r) and not rounded(u, v, x0 + w, y0 + w, x1 - w, y1 - w, max(r - w, 0))


# Große Größen: Banderole und kräftiger Schriftzug als Vektorformen
BAND_BOX = (0.12, 0.47, 0.88, 0.81)


def lettering(u, v):
    """Schriftzug „PDF“ aus einfachen Formen: Stämme, Balken und Bögen – fett genug, dass er auch
    klein (Taskleiste, Logo in der Titelleiste der App) lesbar bleibt."""
    y0, y1, stem, bar, lw, gap = 0.53, 0.75, 0.065, 0.05, 0.17, 0.05
    h = y1 - y0
    x = 0.5 - (3 * lw + 2 * gap) / 2
    if not (y0 <= v <= y1):
        return False
    # P: Stamm und Bogen in der oberen Hälfte (der Bogen beginnt links außerhalb, damit seine Rundung verdeckt ist)
    if x <= u <= x + lw:
        return u <= x + stem or ring(u, v, x - 0.08, y0, x + lw, y0 + 0.6 * h, 0.3 * h, bar)
    x += lw + gap
    # D: Stamm und Bogen über die volle Höhe
    if x <= u <= x + lw:
        return u <= x + stem or ring(u, v, x - 0.1, y0, x + lw, y1, 0.45 * h, bar)
    x += lw + gap
    # F: Stamm, Dach und Mittelbalken
    if x <= u <= x + lw:
        ym = y0 + 0.5 * h
        return u <= x + stem or v <= y0 + bar or (abs(v - ym) <= bar / 2 and u <= x + 0.8 * lw)
    return False


def sample(u, v):
    """Farbe (r,g,b,a) an der normierten Position u,v in [0,1]."""
    if not rounded(u, v, 0.03, 0.03, 0.97, 0.97, 0.22):
        return None
    t = v
    bg = tuple(TOP[i] + (BOTTOM[i] - TOP[i]) * t for i in range(3))
    # Banderole quer über dem Blatt, ragt links und rechts über
    if rounded(u, v, *BAND_BOX, 0.05):
        return (0xFF, 0xFF, 0xFF) if lettering(u, v) else BAND
    # Blatt mit Eselsohr oben rechts
    px0, py0, px1, py1, fold = 0.27, 0.18, 0.73, 0.82, 0.15
    if rounded(u, v, px0, py0, px1, py1, 0.035) and not (u > px1 - fold and v < py0 + fold and (u - (px1 - fold)) > (v - py0)):
        # Eselsohr (dunklere Innenseite)
        if u > px1 - fold and v < py0 + fold:
            return (0xC8, 0xE8, 0xE8)
        # Überschrift und eine Textzeile über der Banderole
        if abs(v - 0.39) < 0.02 and px0 + 0.08 <= u <= px0 + 0.38:
            return INK
        if abs(v - 0.29) < 0.035 and px0 + 0.08 <= u <= px0 + 0.22:
            return INK
        return (0xFF, 0xFF, 0xFF)
    return bg


def render(size):
    pixels = []
    for y in range(size):
        row = []
        for x in range(size):
            acc = [0.0, 0.0, 0.0, 0.0]
            for sy in range(SS):
                for sx in range(SS):
                    c = sample((x + (sx + 0.5) / SS) / size, (y + (sy + 0.5) / SS) / size)
                    if c is not None:
                        acc[0] += c[0]; acc[1] += c[1]; acc[2] += c[2]; acc[3] += 1
            n = acc[3]
            row.append((0, 0, 0, 0) if n == 0 else
                       (round(acc[0] / n), round(acc[1] / n), round(acc[2] / n), round(255 * n / (SS * SS))))
        pixels.append(row)
    return [bytes(c for px in row for c in px) for row in pixels]


def png(size):
    rows = render(size)
    raw = b"".join(b"\0" + r for r in rows)
    def chunk(kind, data):
        return struct.pack(">I", len(data)) + kind + data + struct.pack(">I", zlib.crc32(kind + data) & 0xFFFFFFFF)
    return (b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0))
            + chunk(b"IDAT", zlib.compress(raw, 9)) + chunk(b"IEND", b""))


def ico(images):
    head = struct.pack("<HHH", 0, 1, len(images))
    offset = 6 + 16 * len(images)
    entries, data = b"", b""
    for size, blob in images:
        entries += struct.pack("<BBBBHHII", size % 256, size % 256, 0, 0, 1, 32, len(blob), offset + len(data))
        data += blob
    return head + entries + data


def icns(images):
    body = b"".join(kind + struct.pack(">I", len(blob) + 8) + blob for kind, blob in images)
    return b"icns" + struct.pack(">I", len(body) + 8) + body


def main():
    os.makedirs(OUT, exist_ok=True)
    sizes = {s: png(s) for s in (16, 24, 32, 48, 64, 128, 256, 512)}
    with open(os.path.join(OUT, "vellura.png"), "wb") as f:
        f.write(sizes[256])
    with open(os.path.join(OUT, "vellura.ico"), "wb") as f:
        f.write(ico([(s, sizes[s]) for s in (16, 24, 32, 48, 64, 128, 256)]))
    with open(os.path.join(OUT, "vellura.icns"), "wb") as f:
        f.write(icns([(b"icp4", sizes[16]), (b"icp5", sizes[32]), (b"icp6", sizes[64]),
                      (b"ic07", sizes[128]), (b"ic08", sizes[256]), (b"ic09", sizes[512])]))


if __name__ == "__main__":
    main()
