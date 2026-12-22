"""Erzeugt das Demo-Dokument für Screenshots und Bildschirmaufnahmen ohne Fremdbibliotheken.

Aufruf: python build/make-demo-pdf.py [de|en] [ausgabe.pdf]
  de (Standard) -> artifacts/Bergzeit.pdf
  en            -> artifacts/Mountain-Days.pdf
Inhalt: ein kleiner Wanderführer, 12 Seiten A4 – Titelbild, Inhalt und fünf Touren zu je zwei Seiten (als Lesezeichen)
mit gezeichneten Landschaften und Höhenprofilen. Orte, Touren und Zahlen sind frei erfunden, alle Bilder entstehen hier
aus Vektoren – sicher für öffentliche Bilder. Gleiche Eingabe ergibt immer dieselbe Datei.
"""
import math
import os
import random
import sys

W, H = 595, 842
INK, GREY, TEAL, PALE, LINE = "#1C2B2E", "#5F7074", "#007D7D", "#EAF4F3", "#D5E0E1"

# Himmel oben/Mitte/unten, Sonne, fernster und nächster Bergrücken
PALETTES = {
    "dawn": ("#1F6A86", "#8CC3C6", "#FFD3A3", "#FFF3D6", "#86AEB8", "#0C3B40"),
    "day": ("#2583A6", "#84C6D3", "#E6F5F1", "#FFFFFF", "#9CC5CB", "#12524C"),
    "dusk": ("#3A2F66", "#A8587F", "#FBB07C", "#FFE6BF", "#A07F9B", "#241F3F"),
    "forest": ("#33877A", "#93C9B2", "#F6F6DA", "#FFFBE2", "#A3C9B4", "#1C4A35"),
    "snow": ("#3F79A8", "#97BEDA", "#F1F7FA", "#FFFFFF", "#C3D6E3", "#234A66"),
}

TEXTS = {
    "de": dict(
        file="Bergzeit.pdf", title="Bergzeit", sub="Fünf Touren zwischen Morgenlicht und Hüttenabend", kind="KLEINER WANDERFÜHRER",
        contents="Inhalt", intro="Fünf Wege, fünf Stimmungen: vom stillen Seeufer bis zum Grat über den Wolken. Jede Tour ist an "
        "einem Tag zu schaffen und beginnt dort, wo der Bus hält.",
        tour="TOUR", facts=("Strecke", "Aufstieg", "Gehzeit", "Anspruch"), profile="Höhenprofil", metres="m ü. M.",
        way="Der Weg", stages="Etappen", head=("Abschnitt", "Höhe", "Zeit"), pack="In den Rucksack", tip="Gut zu wissen",
        packing=["Wasser und eine Brotzeit", "Regenjacke, auch bei Sonne", "Karte und geladenes Telefon", "Pflaster und Sonnenschutz"],
        places=("Start am Dorfplatz", "Alte Holzbrücke", "Rastplatz mit Aussicht", "Höchster Punkt", "Einkehr und Rückweg"),
        body=["Der Pfad beginnt gemächlich zwischen Wiesen und steigt dann in weiten Kehren bergan. Nach der ersten halben "
              "Stunde wird es still, nur der Bach bleibt als Begleiter an der Seite.",
              "Oben öffnet sich der Blick über das ganze Tal. Wer früh aufbricht, hat die Bank am Aussichtspunkt für sich und "
              "sieht zu, wie der Nebel langsam aus den Senken zieht."],
        way2="Hinter der Brücke gabelt sich der Weg. Links geht es sanfter, rechts kürzer und steiler; beide treffen sich am "
        "Waldrand wieder. Von dort führen breite Stufen zum Rastplatz, an dem auch im Hochsommer ein kühler Wind weht. Das letzte "
        "Stück verläuft über offenes Gelände und ist gut markiert.",
        tours=[("Zum Spiegelsee", "Ein leichter Auftakt am Wasser", "leicht", "Am schönsten ist der See kurz nach Sonnenaufgang, wenn noch kein Wind geht."),
               ("Über den Sonnengrat", "Weite Blicke auf schmalem Pfad", "schwer", "Der Grat ist nur bei trockenem Wetter zu empfehlen. Im Zweifel umkehren."),
               ("Durch den Farnwald", "Schatten für heiße Tage", "leicht", "Nach Regen sind die Wurzeln rutschig, feste Schuhe lohnen sich."),
               ("Auf die Abendspitze", "Sonnenuntergang mit Hüttenlicht", "mittel", "Für den Abstieg eine Stirnlampe einpacken, es wird schnell dunkel."),
               ("Rund ums Winterhorn", "Stille Runde im ersten Schnee", "mittel", "Bis in den Mai können Schneefelder den oberen Weg verdecken.")]),
    "en": dict(
        file="Mountain-Days.pdf", title="Mountain Days", sub="Five walks from first light to the last hut", kind="A SMALL HIKING GUIDE",
        contents="Contents", intro="Five trails, five moods: from a quiet lakeshore to a ridge above the clouds. Every walk fits "
        "into a single day and starts where the bus stops.",
        tour="WALK", facts=("Distance", "Ascent", "Time", "Level"), profile="Elevation profile", metres="m a.s.l.",
        way="The trail", stages="Stages", head=("Section", "Height", "Time"), pack="In your backpack", tip="Good to know",
        packing=["Water and a packed lunch", "Rain jacket, even in sunshine", "Map and a charged phone", "Plasters and sun protection"],
        places=("Start at the village square", "Old wooden bridge", "Rest area with a view", "Highest point", "Hut and way back"),
        body=["The path sets off gently between meadows, then climbs in wide bends. After the first half hour everything "
              "turns quiet and only the stream keeps you company.",
              "At the top the view opens across the entire valley. Set out early and you will have the bench at the viewpoint "
              "to yourself, watching the mist drift slowly out of the hollows."],
        way2="Beyond the bridge the trail divides. The left branch is gentler, the right one shorter and steeper; both meet again "
        "at the edge of the forest. From there broad steps lead to the rest area, where a cool breeze blows even in midsummer. The "
        "final stretch crosses open ground and is well marked.",
        tours=[("To Mirror Lake", "An easy start by the water", "easy", "The lake is at its best just after sunrise, before the wind picks up."),
               ("Along Sunny Ridge", "Wide views from a narrow path", "hard", "Only walk the ridge in dry weather. If in doubt, turn back."),
               ("Through Fern Forest", "Shade for hot days", "easy", "Roots are slippery after rain, so sturdy shoes pay off."),
               ("Up to Evening Peak", "Sunset and hut lights", "moderate", "Pack a head torch for the descent, darkness falls quickly."),
               ("Around Winter Horn", "A quiet loop in the first snow", "moderate", "Snowfields can cover the upper trail until May.")]),
}
# Strecke km, Aufstieg m, Gehzeit, Starthöhe, Farbwelt
DATA = [(7.4, 210, "2:30", 640, "day"), (13.8, 980, "6:15", 1120, "dawn"), (9.2, 340, "3:15", 580, "forest"),
        (11.5, 760, "5:00", 990, "dusk"), (10.6, 520, "4:20", 1310, "snow")]

# Zeichenbreiten von Helvetica (Codes 32–126), Umlaute wie ihr Grundbuchstabe
WIDTHS = [278, 278, 355, 556, 556, 889, 667, 191, 333, 333, 389, 584, 278, 333, 278, 278] + [556] * 10 + [
    278, 278, 584, 584, 584, 556, 1015, 667, 667, 722, 722, 667, 611, 778, 722, 278, 500, 667, 556, 833, 722, 778, 667, 778,
    722, 667, 611, 722, 667, 944, 667, 667, 611, 278, 278, 278, 469, 556, 333, 556, 556, 500, 556, 556, 278, 556, 556, 222,
    222, 500, 222, 833, 556, 556, 556, 556, 333, 500, 278, 556, 500, 722, 500, 500, 500, 334, 260, 334, 584]


def text_width(s, size, bold=False):
    s = s.translate(str.maketrans("äöüÄÖÜß–", "aouAOUb-"))
    return sum(WIDTHS[ord(ch) - 32] if 32 <= ord(ch) < 127 else 556 for ch in s) * size / 1000 * (1.06 if bold else 1)


def rgb(c):
    return tuple(int(c[i:i + 2], 16) / 255 for i in (1, 3, 5))


def mix(a, b, t):
    return "#" + "".join("%02X" % round((x + (y - x) * t) * 255) for x, y in zip(rgb(a), rgb(b)))


class Page:
    """Zeichenfläche mit Ursprung oben links."""

    def __init__(self):
        self.ops, self.shadings = [], []

    def add(self, s):
        self.ops.append(s)

    def color(self, c, op="rg"):
        self.add("%.3f %.3f %.3f %s" % (*rgb(c), op))

    def alpha(self, percent):
        self.add(f"/A{percent} gs")

    def rect(self, x, y, w, h, c, r=0):
        self.color(c)
        self.shape(x, y, w, h, r)
        self.add("f")

    def shape(self, x, y, w, h, r=0):
        if not r:
            self.add(f"{x:.1f} {H - y - h:.1f} {w:.1f} {h:.1f} re")
            return
        k, b, t = r * 0.448, H - y - h, H - y
        self.add(f"{x + r:.1f} {b:.1f} m {x + w - r:.1f} {b:.1f} l {x + w - k:.1f} {b:.1f} {x + w:.1f} {b + k:.1f} {x + w:.1f} {b + r:.1f} c "
                 f"{x + w:.1f} {t - r:.1f} l {x + w:.1f} {t - k:.1f} {x + w - k:.1f} {t:.1f} {x + w - r:.1f} {t:.1f} c "
                 f"{x + r:.1f} {t:.1f} l {x + k:.1f} {t:.1f} {x:.1f} {t - k:.1f} {x:.1f} {t - r:.1f} c "
                 f"{x:.1f} {b + r:.1f} l {x:.1f} {b + k:.1f} {x + k:.1f} {b:.1f} {x + r:.1f} {b:.1f} c h")

    def circle(self, x, y, r, c):
        self.rect(x - r, y - r, 2 * r, 2 * r, c, r)

    def poly(self, pts, c, op="f"):
        self.color(c, "RG" if op == "S" else "rg")
        self.path(pts)
        self.add(op)

    def path(self, pts):
        self.add(" ".join(f"{x:.1f} {H - y:.1f} {'l' if i else 'm'}" for i, (x, y) in enumerate(pts)))

    def line(self, x0, y0, x1, y1, c=LINE, w=0.8):
        self.add(f"{w} w")
        self.poly([(x0, y0), (x1, y1)], c, "S")

    def gradient(self, y0, y1, top, bottom, mid=None):
        """Senkrechter Verlauf im aktuellen Beschneidungspfad."""
        self.shadings.append((H - y0, H - y1, rgb(top), rgb(mid or mix(top, bottom, 0.5)), rgb(bottom)))
        self.add(f"/S{len(self.shadings)} sh")

    def text(self, x, y, s, size=10.5, c=INK, bold=False, align="l", spacing=0):
        if align != "l":
            w = text_width(s, size, bold) + spacing * len(s)
            x -= w if align == "r" else w / 2
        raw = s.replace("\\", "\\\\").replace("(", "\\(").replace(")", "\\)")
        self.color(c)
        self.add(f"BT /{'F2' if bold else 'F1'} {size} Tf {spacing} Tc {x:.1f} {H - y:.1f} Td ({raw}) Tj ET")

    def para(self, x, y, s, width, size=10.5, c=INK, lead=1.55):
        line = ""
        for word in s.split():
            if line and text_width(line + " " + word, size) > width:
                self.text(x, y, line, size, c)
                y, line = y + size * lead, word
            else:
                line = (line + " " + word).strip()
        self.text(x, y, line, size, c)
        return y + size * lead


def ridge(rng, x, w, base, height, rough):
    """Berglinie durch fortgesetztes Halbieren mit abnehmender Zufallsauslenkung."""
    pts = [rng.uniform(0.2, 0.6), rng.uniform(0.75, 1), rng.uniform(0.3, 0.7), rng.uniform(0.55, 0.95), rng.uniform(0.2, 0.6)]
    amp = 0.2 * rough
    while len(pts) < 129:
        nxt = []
        for a, b in zip(pts, pts[1:]):
            nxt += [a, (a + b) / 2 + rng.uniform(-amp, amp)]
        pts = nxt + [pts[-1]]
        amp *= 0.52
    return [(x + w * i / (len(pts) - 1), base - height * p) for i, p in enumerate(pts)]


def scene(p, x, y, w, h, palette, seed, radius=0, sun=(0.7, 0.36), lake=False, horizon=0.66):
    """Landschaft: Himmelsverlauf, Sonne mit Lichthof, gestaffelte Bergrücken, Tannen, auf Wunsch ein See."""
    top, mid, low, sunc, far, near = PALETTES[palette]
    rng = random.Random(seed)
    p.add("q")
    p.shape(x, y, w, h, radius)
    p.add("W n")
    p.gradient(y, y + h * (horizon + 0.04), top, low, mid)
    sx, sy, r = x + w * sun[0], y + h * sun[1], min(w, h) * 0.075
    for k, a in ((3.4, 10), (2.3, 20), (1.55, 30)):
        p.alpha(a)
        p.circle(sx, sy, r * k, sunc)
    p.alpha(100)
    p.circle(sx, sy, r, sunc)
    layers = 5
    for i in range(layers):
        t = i / (layers - 1)
        if lake and i == 3:
            continue  # freier Blick auf den See
        base = y + h * (horizon + (0.96 - horizon) * t)
        height = 0.08 if lake and i == 4 else 0.34 - 0.17 * t - (horizon - 0.66)
        pts = ridge(rng, x, w, base, h * height, 1 - 0.45 * t)
        c = mix(far, near, t ** 0.85)
        p.add("q")
        p.path(pts + [(x + w, y + h), (x, y + h)])
        p.add("h W n")
        p.gradient(min(q[1] for q in pts), base + h * 0.12, c, mix(c, low, 0.32 * (1 - t)))  # Dunst im Tal
        p.add("Q")
        if lake and i == 2:
            ly = y + h * 0.79
            p.add("q")
            p.shape(x, ly, w, h * 0.21)
            p.add("W n")
            p.gradient(ly, y + h, mix(low, mid, 0.45), mix(mid, top, 0.6))
            p.add("Q")
            for _ in range(26):
                lx, yy = x + rng.uniform(0, w), ly + rng.uniform(4, h * 0.13)
                p.alpha(30)
                p.line(lx, yy, lx + rng.uniform(15, 60), yy, "#FFFFFF", 1)
            p.alpha(100)
    dark = mix(near, "#000000", 0.25)
    p.rect(x, y + h * 0.985, w, h * 0.015 + 1, dark)
    n = int(w / 13)
    for i in range(n):
        tx = x + w * (i + rng.uniform(0.1, 0.9)) / n
        size = h * rng.uniform(0.05, 0.1) * (0.55 + 0.75 * abs(2 * (tx - x) / w - 1))
        foot = y + h * 1.0
        for k in range(3):
            top_y = foot - size * (1.6 - 0.42 * k)
            half = size * (0.2 + 0.1 * k)
            p.poly([(tx, top_y), (tx + half, top_y + size * 0.62), (tx - half, top_y + size * 0.62)], dark)
        p.rect(tx - size * 0.05, foot - size * 0.3, size * 0.1, size * 0.4, dark)
    p.add("Q")


def heights(index):
    """Höhenverlauf der Tour in Metern (0 = Start) an 61 Punkten."""
    rng = random.Random(40 + index)
    peak, ascent = rng.uniform(0.48, 0.66), DATA[index][1]
    out = []
    for i in range(61):
        u = i / 60
        v = math.sin(math.pi / 2 * u / peak) ** 1.6 if u < peak else max(0.0, math.cos(math.pi / 2 * (u - peak) / (1 - peak))) ** 1.3
        out.append(ascent * max(0.0, v + 0.05 * math.sin(u * 21 + index) * math.sin(math.pi * u)))
    m = max(out)
    return [v * ascent / m for v in out]


def footer(p, t, number):
    p.line(56, 796, W - 56, 796)
    p.text(56, 812, t["title"], 8.5, GREY)
    p.text(W - 56, 812, str(number), 8.5, GREY, True, "r")


def num(value, lang):
    return str(value).replace(".", ",") if lang == "de" else str(value)


def cover(t):
    p = Page()
    scene(p, 0, 0, W, H, "dawn", 11, sun=(0.72, 0.335))
    p.rect(56, 64, 34, 4, "#FFFFFF")
    p.text(56, 92, t["kind"], 10.5, "#FFFFFF", True, spacing=1.8)
    p.text(53, 154, t["title"], 62, "#FFFFFF", True)
    p.text(56, 186, t["sub"], 15.5, "#FFFFFF")
    return p


def contents(t, lang):
    p = Page()
    p.rect(56, 64, 34, 4, TEAL)
    p.text(56, 108, t["contents"], 34, INK, True)
    p.para(56, 140, t["intro"], 400, 11.5, GREY)
    for i, (name, tag, _, _) in enumerate(t["tours"]):
        y, (km, up, time, _, pal) = 206 + i * 112, DATA[i]
        scene(p, 56, y, 142, 92, pal, 100 + i, 10, lake=i == 0)
        p.text(218, y + 20, f"{t['tour']} {i + 1}", 8.5, TEAL, True, spacing=1.2)
        p.text(218, y + 42, name, 17, INK, True)
        p.text(218, y + 60, tag, 10.5, GREY)
        p.text(218, y + 80, f"{num(km, lang)} km   ·   {up} m   ·   {time} h", 9.5, INK)
        p.text(W - 56, y + 42, str(3 + 2 * i), 17, TEAL, True, "r")
        if i < 4:
            p.line(218, y + 102, W - 56, y + 102)
    footer(p, t, 2)
    return p


def tour_page(t, lang, i):
    p = Page()
    name, tag, level, _ = t["tours"][i]
    km, up, time, start, pal = DATA[i]
    scene(p, 0, 0, W, 300, pal, 100 + i, lake=i == 0, sun=(0.85, 0.27), horizon=0.74)
    p.text(56, 62, f"{t['tour']} {i + 1}", 10.5, "#FFFFFF", True, spacing=1.8)
    p.text(55, 100, name, 34, "#FFFFFF", True)
    p.text(56, 124, tag, 13.5, "#FFFFFF")
    # Eckdaten
    gap, cw = 10, (W - 112 - 30) / 4
    for k, (label, value) in enumerate(zip(t["facts"], (num(km, lang) + " km", f"{up} m", time + " h", level))):
        x = 56 + k * (cw + gap)
        p.rect(x, 324, cw, 58, PALE, 9)
        p.text(x + 13, 344, label, 8.5, GREY)
        p.text(x + 13, 367, value, 16, TEAL, True)
    y = p.para(56, 416, t["body"][0], W - 112, 11)
    y = p.para(56, y + 7, t["body"][1], W - 112, 11)
    # Höhenprofil
    p.text(56, 536, t["profile"], 14, INK, True)
    p.text(W - 56, 536, t["metres"], 8.5, GREY, align="r")
    x0, x1, y0, y1 = 92, W - 56, 556, 742
    step = 50 if up < 300 else 100 if up < 600 else 250
    low, high = start // step * step, math.ceil((start + up * 1.05) / step) * step
    scale = (y1 - y0) / (high - low)
    for m in range(low, high + 1, step):
        yy = y1 - (m - low) * scale
        p.line(x0, yy, x1, yy)
        p.text(x0 - 8, yy + 3, str(m), 8.5, GREY, align="r")
    pts = [(x0 + (x1 - x0) * k / 60, y1 - (start + v - low) * scale) for k, v in enumerate(heights(i))]
    p.add("q")
    p.path(pts + [(x1, y1), (x0, y1)])
    p.add("h W n")
    p.gradient(min(q[1] for q in pts), y1, "#5DB5B0", "#EAF4F3")
    p.add("Q 1 j 2.2 w")
    p.poly(pts, TEAL, "S")
    px, py = min(pts, key=lambda q: q[1])
    p.circle(px, py, 6, "#FFFFFF")
    p.circle(px, py, 4, "#E8663C")
    for k in range(5):
        p.text(x0 + (x1 - x0) * k / 4, y1 + 16, num(round(km * k / 4, 1), lang) + (" km" if k == 4 else ""), 8.5, GREY,
               align="l" if k == 0 else "r" if k == 4 else "c")
    footer(p, t, 3 + 2 * i)
    return p


def detail_page(t, i):
    p = Page()
    name, _, _, tip = t["tours"][i]
    _, up, time, start, pal = DATA[i]
    p.text(56, 74, name.upper(), 8.5, TEAL, True, spacing=1.2)
    p.text(56, 106, t["way"], 26, INK, True)
    p.para(56, 136, t["way2"], W - 112, 11)
    p.text(56, 250, t["stages"], 14, INK, True)
    p.rect(56, 264, W - 112, 26, TEAL, 6)
    cols = (72, 420, W - 72)
    for c, label, al in zip(cols, t["head"], "lrr"):
        p.text(c, 281, label, 9.5, "#FFFFFF", True, al)
    hs = heights(i)
    minutes = int(time.split(":")[0]) * 60 + int(time.split(":")[1])
    peak = hs.index(max(hs))
    for k, (place, at) in enumerate(zip(t["places"], (0, peak // 3, peak * 2 // 3, peak, 60))):
        y = 290 + k * 28
        if k % 2:
            p.rect(56, y, W - 112, 28, "#F4F8F8")
        p.text(cols[0], y + 18, place, 10.5)
        p.text(cols[1], y + 18, f"{round((start + hs[at]) / 10) * 10} m", 10.5, align="r")
        mins = round(minutes * at / 60 / 5) * 5
        p.text(cols[2], y + 18, f"{mins // 60}:{mins % 60:02d} h", 10.5, GREY, align="r")
    # Rucksack und Hinweis
    p.rect(56, 456, 234, 136, PALE, 10)
    p.text(74, 482, t["pack"], 13, INK, True)
    for k, item in enumerate(t["packing"]):
        y = 506 + k * 21
        p.circle(80, y - 3.5, 6, TEAL)
        p.add("1 j 1 J 1.4 w")
        p.poly([(77.3, y - 3.4), (79.3, y - 1.4), (83, y - 5.8)], "#FFFFFF", "S")
        p.text(94, y, item, 10.5)
    p.rect(305, 456, 234, 136, "#FDF1EA", 10)
    p.text(323, 482, t["tip"], 13, "#B4481F", True)
    p.para(323, 506, tip, 198, 10.5)
    scene(p, 56, 616, W - 112, 156, pal, 200 + i, 12, sun=(0.24, 0.32), lake=i == 0)
    footer(p, t, 4 + 2 * i)
    return p


def build(lang):
    t = TEXTS[lang]
    pages = [cover(t), contents(t, lang)]
    for i in range(5):
        pages += [tour_page(t, lang, i), detail_page(t, i)]

    objs = [None, None, b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
            b"<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>"]

    def add(o):
        objs.append(o if isinstance(o, bytes) else o.encode("cp1252"))
        return len(objs)

    states = " ".join(f"/A{a} << /ca {a / 100} /CA {a / 100} >>" for a in (10, 20, 30, 100))
    refs = []
    for p in pages:
        shades = []
        for k, (y0, y1, *stops) in enumerate(p.shadings, 1):
            halves = ["<< /FunctionType 2 /Domain [0 1] /C0 [%.3f %.3f %.3f] /C1 [%.3f %.3f %.3f] /N 1 >>" % (*a, *b)
                      for a, b in zip(stops, stops[1:])]
            f = f"<< /FunctionType 3 /Domain [0 1] /Bounds [0.5] /Encode [0 1 0 1] /Functions [{' '.join(halves)}] >>"
            shades.append(f"/S{k} << /ShadingType 2 /ColorSpace /DeviceRGB /Coords [0 {y0:.1f} 0 {y1:.1f}] /Extend [true true] /Function {f} >>")
        data = "\n".join(p.ops).encode("cp1252")
        content = add(b"<< /Length %d >>\nstream\n" % len(data) + data + b"\nendstream")
        refs.append(add(f"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {W} {H}] /Contents {content} 0 R /Resources << "
                        f"/Font << /F1 3 0 R /F2 4 0 R >> /ExtGState << {states} >> /Shading << {' '.join(shades)} >> >> >>"))

    marks = [(t["contents"], 1)] + [(tour[0], 2 + 2 * i) for i, tour in enumerate(t["tours"])]
    root = len(objs) + 1
    for k, (title, page) in enumerate(marks):
        links = (f" /Prev {root + k}" + " 0 R" if k else "") + (f" /Next {root + k + 2} 0 R" if k < len(marks) - 1 else "")
        if k == 0:
            add(f"<< /Type /Outlines /First {root + 1} 0 R /Last {root + len(marks)} 0 R /Count {len(marks)} >>")
        add(f"<< /Title ({title}) /Parent {root} 0 R /Dest [{refs[page]} 0 R /XYZ 0 {H} 0]{links} >>")
    info = add(f"<< /Title ({t['title']}) /Producer (make-demo-pdf.py) >>")
    objs[0] = f"<< /Type /Catalog /Pages 2 0 R /Outlines {root} 0 R /Lang ({lang}) >>".encode()
    objs[1] = f"<< /Type /Pages /Count {len(refs)} /Kids [{' '.join(f'{r} 0 R' for r in refs)}] >>".encode()

    out, offsets = bytearray(b"%PDF-1.7\n%\xe2\xe3\xcf\xd3\n"), []
    for n, o in enumerate(objs, 1):
        offsets.append(len(out))
        out += b"%d 0 obj\n" % n + o + b"\nendobj\n"
    xref = len(out)
    out += b"xref\n0 %d\n0000000000 65535 f \n" % (len(objs) + 1) + b"".join(b"%010d 00000 n \n" % o for o in offsets)
    out += b"trailer\n<< /Size %d /Root 1 0 R /Info %d 0 R >>\nstartxref\n%d\n%%%%EOF\n" % (len(objs) + 1, info, xref)
    return bytes(out)


def main():
    args = sys.argv[1:]
    lang = args.pop(0) if args and args[0] in TEXTS else "de"
    path = args[0] if args else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "artifacts", TEXTS[lang]["file"])
    os.makedirs(os.path.dirname(os.path.abspath(path)), exist_ok=True)
    with open(path, "wb") as f:
        f.write(build(lang))
    print(os.path.abspath(path))


if __name__ == "__main__":
    main()
