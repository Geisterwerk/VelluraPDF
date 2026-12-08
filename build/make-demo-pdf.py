"""Erzeugt das Demo-Dokument für Screenshots und Bildschirmaufnahmen ohne Fremdbibliotheken.

Aufruf: python build/make-demo-pdf.py [de|en] [ausgabe.pdf]
  de (Standard) -> artifacts/Demo-Handbuch.pdf
  en            -> artifacts/Demo-Manual.pdf
Inhalt: 24 Seiten A4 mit Blindtext, 6 Kapitel zu je 4 Seiten (als Lesezeichen), auf jeder Seite ein Balkendiagramm
in der Markenfarbe #007D7D. Kein echter Text, keine Namen oder Pfade – sicher für öffentliche Bilder.
"""
import os
import sys
import textwrap

TEXTS = {
    "de": dict(file="Demo-Handbuch.pdf", chapter="Kapitel", section="Abschnitt", page="Seite", of="von"),
    "en": dict(file="Demo-Manual.pdf", chapter="Chapter", section="Section", page="Page", of="of"),
}
PAGES = 24
PAGES_PER_CHAPTER = 4

LOREM = ("Lorem ipsum dolor sit amet, consectetur adipiscing elit. Sed do eiusmod tempor incididunt ut labore et dolore "
         "magna aliqua. Ut enim ad minim veniam, quis nostrud exercitation ullamco laboris nisi ut aliquip ex ea commodo "
         "consequat. ") * 6


def build(t):
    objs = []

    def add(obj):
        objs.append(obj)
        return len(objs)

    catalog, pages = add(None), add(None)
    font = add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>")
    bold = add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>")

    kids = []
    for i in range(PAGES):
        c = ["0 0.49 0.49 rg 56 770 6 40 re f",
             f"BT /F2 24 Tf 0.1 0.1 0.12 rg 72 780 Td ({t['chapter']} {i // PAGES_PER_CHAPTER + 1}) Tj ET",
             f"BT /F1 12 Tf 0.45 0.45 0.5 rg 72 758 Td "
             f"({t['section']} {i % PAGES_PER_CHAPTER + 1} - {t['page']} {i + 1}) Tj ET",
             "BT /F1 11 Tf 0.15 0.15 0.18 rg 14 TL 72 720 Td"]
        c += [f"({line}) Tj T*" for line in textwrap.wrap(LOREM, 88)]
        c.append("ET")
        # Diagramm: heller Kasten mit Rahmen und sechs Balken
        c.append("0.9 0.96 0.96 rg 72 260 451 180 re f 0 0.49 0.49 RG 1.5 w 72 260 451 180 re S")
        for k, h in enumerate([60, 110, 80, 150, 95, 130]):
            c.append(f"0 0.49 0.49 rg {100 + k * 68} 280 40 {h} re f")
        c.append(f"BT /F1 9 Tf 0.5 0.5 0.55 rg 72 60 Td "
                 f"(VelluraPDF Demo - {t['page']} {i + 1} {t['of']} {PAGES}) Tj ET")
        data = "\n".join(c).encode("latin-1")
        stream = add(b"<< /Length %d >>\nstream\n" % len(data) + data + b"\nendstream")
        kids.append(add(f"<< /Type /Page /Parent {pages} 0 R /MediaBox [0 0 595 842] "
                        f"/Resources << /Font << /F1 {font} 0 R /F2 {bold} 0 R >> >> /Contents {stream} 0 R >>"))

    # Lesezeichen: ein Eintrag pro Kapitel
    outlines = len(objs) + 1
    items = [(f"{t['chapter']} {k + 1}", kids[k * PAGES_PER_CHAPTER]) for k in range(PAGES // PAGES_PER_CHAPTER)]
    first = outlines + 1
    add(f"<< /Type /Outlines /First {first} 0 R /Last {first + len(items) - 1} 0 R /Count {len(items)} >>")
    for k, (title, page) in enumerate(items):
        prev = f"/Prev {first + k - 1} 0 R " if k else ""
        nxt = f"/Next {first + k + 1} 0 R " if k < len(items) - 1 else ""
        add(f"<< /Title ({title}) /Parent {outlines} 0 R {prev}{nxt}/Dest [{page} 0 R /Fit] >>")

    objs[catalog - 1] = f"<< /Type /Catalog /Pages {pages} 0 R /Outlines {outlines} 0 R /PageMode /UseOutlines >>"
    objs[pages - 1] = f"<< /Type /Pages /Kids [{' '.join(f'{k} 0 R' for k in kids)}] /Count {PAGES} >>"

    buf = bytearray(b"%PDF-1.4\n")
    offsets = []
    for n, obj in enumerate(objs, 1):
        offsets.append(len(buf))
        body = obj if isinstance(obj, bytes) else obj.encode("latin-1")
        buf += f"{n} 0 obj\n".encode() + body + b"\nendobj\n"
    xref = len(buf)
    buf += f"xref\n0 {len(objs) + 1}\n0000000000 65535 f \n".encode()
    buf += b"".join(f"{o:010d} 00000 n \n".encode() for o in offsets)
    buf += f"trailer\n<< /Size {len(objs) + 1} /Root {catalog} 0 R >>\nstartxref\n{xref}\n%%EOF\n".encode()
    return bytes(buf)


def main():
    lang = sys.argv[1] if len(sys.argv) > 1 else "de"
    if lang not in TEXTS:
        sys.exit(f"Unbekannte Sprache '{lang}', erlaubt: {', '.join(TEXTS)}")
    t = TEXTS[lang]
    out = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(__file__), "..", "artifacts", t["file"])
    os.makedirs(os.path.dirname(os.path.abspath(out)), exist_ok=True)
    with open(out, "wb") as f:
        f.write(build(t))
    print(os.path.normpath(out))


if __name__ == "__main__":
    main()
