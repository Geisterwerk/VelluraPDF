using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace VelluraPdf.Tests;

/// <summary>Erzeugt minimale, gültige Test-PDFs ohne externe Bibliothek (optional RC4-40-verschlüsselt).</summary>
internal static class TestPdf
{
    public static string Create(string path, int pages = 5, bool outline = true, string? password = null, string? catalogExtra = null)
    {
        var objects = new List<string>(); // Index i -> Objekt i+1
        int fontId = 3;
        int firstPage = 4;
        int outlineRoot = firstPage + pages * 2;

        objects.Add($"<< /Type /Catalog /Pages 2 0 R{(outline && password == null ? $" /Outlines {outlineRoot} 0 R" : "")}{(catalogExtra is null ? "" : " " + catalogExtra)} >>");
        var kids = string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{firstPage + i * 2} 0 R"));
        objects.Add($"<< /Type /Pages /Kids [{kids}] /Count {pages} >>");
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        var streams = new Dictionary<int, string>();
        for (int i = 0; i < pages; i++)
        {
            int pageId = firstPage + i * 2, contentId = pageId + 1;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 {fontId} 0 R >> >> /Contents {contentId} 0 R >>");
            var marker = i % 2 == 1 ? "SuchwortX" : "Suchwort";
            streams[contentId] = $"BT /F1 14 Tf 72 742 Td (Seite {i + 1} Inhalt {marker}) Tj ET";
            objects.Add("");
        }
        if (outline && password == null)
        {
            int a = outlineRoot + 1, b = outlineRoot + 2, c = outlineRoot + 3;
            objects.Add($"<< /Type /Outlines /First {a} 0 R /Last {c} 0 R /Count 3 >>");
            objects.Add($"<< /Title (Kapitel 1) /Parent {outlineRoot} 0 R /Next {c} 0 R /First {b} 0 R /Last {b} 0 R /Count 1 /Dest [{firstPage} 0 R /Fit] >>");
            objects.Add($"<< /Title (Abschnitt) /Parent {a} 0 R /Dest [{firstPage + 2} 0 R /Fit] >>");
            objects.Add($"<< /Title (Kapitel 2) /Parent {outlineRoot} 0 R /Prev {a} 0 R /Dest [{firstPage + Math.Min(2, pages - 1) * 2} 0 R /Fit] >>");
        }

        byte[] id = MD5.HashData(Encoding.ASCII.GetBytes(path));
        Encryption? enc = password != null ? new Encryption(password, id) : null;

        var ms = new MemoryStream();
        void W(string s) { var b = Encoding.Latin1.GetBytes(s); ms.Write(b); }
        W("%PDF-1.4\n%\xE2\xE3\xCF\xD3\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            int num = i + 1;
            offsets.Add(ms.Position);
            W($"{num} 0 obj\n");
            if (streams.TryGetValue(num, out var content))
            {
                byte[] data = Encoding.Latin1.GetBytes(content);
                if (enc != null) data = enc.EncryptObject(num, data);
                W($"<< /Length {data.Length} >>\nstream\n");
                ms.Write(data);
                W("\nendstream");
            }
            else W(objects[i]);
            W("\nendobj\n");
        }
        int encId = 0;
        if (enc != null)
        {
            encId = objects.Count + 1;
            offsets.Add(ms.Position);
            W($"{encId} 0 obj\n<< /Filter /Standard /V 1 /R 2 /O <{Convert.ToHexString(enc.O)}> /U <{Convert.ToHexString(enc.U)}> /P {Encryption.P} >>\nendobj\n");
        }
        long xref = ms.Position;
        W($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        var idHex = Convert.ToHexString(id);
        W($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R /ID [<{idHex}> <{idHex}>]{(enc != null ? $" /Encrypt {encId} 0 R" : "")} >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>PDF mit frei vorgegebenem Seiteninhalt (je Seite ein Content-Stream, Schrift /F1 = Helvetica, A4).</summary>
    public static string Body(double y) =>
        $"BT /F1 11 Tf 72 {y} Td (Dies ist ganz normaler Fliesstext mit vielen Woertern in einer Zeile.) Tj ET ";

    /// <summary>Bericht für „Lesezeichen aus Überschriften“: zwei Kapitel (18 pt fett), Abschnitte (14 pt), fette Zwischenzeile, Kopfzeile und Seitenzahl auf jeder Seite.</summary>
    public static string CreateReport(string path)
    {
        string Page(int n, string content) =>
            $"BT /F1 9 Tf 72 810 Td (Jahresbericht 2026) Tj ET BT /F1 9 Tf 290 30 Td ({n}) Tj ET " + content;
        return TestPdf.CreateWithContent(path,
            Page(1, "BT /F2 1 Tf 18 0 0 18 72 760 Tm (1 Einleitung) Tj ET " + Body(730) + Body(716) + Body(702)
                    + "BT /F1 14 Tf 72 660 Td (1.1 Ziele) Tj ET " + Body(640) + Body(626)),
            Page(2, Body(780) + Body(766) + "BT /F1 14 Tf 72 720 Td (1.2 Vorgehen und Methoden fuer) Tj ET "
                    + "BT /F1 14 Tf 72 703 Td (die Auswertung) Tj ET " + Body(680) + "BT /F2 11 Tf 72 650 Td (Hinweis zur Methode) Tj ET " + Body(630)),
            Page(3, "BT /F2 18 Tf 72 760 Td (2 Ergebnisse) Tj ET " + Body(730) + Body(716)),
            Page(4, Body(780) + Body(766) + Body(752)));
    }

    public static string CreateWithContent(string path, params string[] pageContents)
    {
        int pages = pageContents.Length;
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            $"<< /Type /Pages /Kids [{string.Join(" ", Enumerable.Range(0, pages).Select(i => $"{4 + i * 2} 0 R"))}] /Count {pages} >>",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",
        };
        int boldId = 3 + pages * 2 + 1; // /F2 = Helvetica-Bold, als letztes Objekt
        foreach (var content in pageContents)
        {
            int contentId = objects.Count + 2;
            objects.Add($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 3 0 R /F2 {boldId} 0 R >> >> /Contents {contentId} 0 R >>");
            var data = Encoding.Latin1.GetBytes(content);
            objects.Add($"<< /Length {data.Length} >>\nstream\n{content}\nendstream");
        }
        objects.Add("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica-Bold /Encoding /WinAnsiEncoding >>");
        var ms = new MemoryStream();
        void W(string text) => ms.Write(Encoding.Latin1.GetBytes(text));
        W("%PDF-1.4\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            W($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        long xref = ms.Position;
        W($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>Einfaches PDF aus frei vorgegebenen Objekten (Nummer = Position + 1, Objekt 1 ist der Katalog).</summary>
    public static string FromObjects(string path, params string[] objects) => FromObjectsWithTrailer(path, "", objects);

    /// <summary>Wie <see cref="FromObjects"/>, mit zusätzlichen Trailer-Einträgen (z. B. „/Info 4 0 R“).</summary>
    public static string FromObjectsWithTrailer(string path, string trailerExtra, params string[] objects)
    {
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.7\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Length; i++)
        {
            offsets.Add(ms.Position);
            W($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        long xref = ms.Position;
        W($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R {trailerExtra}>>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>
    /// Einseitiges PDF mit Ebenen: Gruppe „Plan“ mit „Grundriss“ (rotes Rechteck oben, sichtbar) und „Maße“ (blaues
    /// Rechteck unten, anfangs aus), dazu „Notizen“ ohne Eintrag in /Order (grünes Rechteck in der Mitte, sichtbar).
    /// Rechtecke in Anzeige-Koordinaten: <see cref="LayerLayout"/>.
    /// </summary>
    public static string CreateLayers(string path)
    {
        const string content =
            "/OC /g BDC 1 0 0 rg 100 642 200 100 re f EMC\n/OC /m BDC 0 0 1 rg 100 142 200 100 re f EMC\n/OC /n BDC 0 0.6 0 rg 100 392 200 100 re f EMC";
        const string stream = content;
        return FromObjects(path,
            "<< /Type /Catalog /Pages 2 0 R /OCProperties << /OCGs [5 0 R 6 0 R 7 0 R] /D << /Name (Standard) /OFF [6 0 R] /Order [[(Plan) 5 0 R 6 0 R]] >> >> >>", // 1
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                                                                      // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Properties << /g 5 0 R /m 6 0 R /n 7 0 R >> >> >>",          // 3
            $"<< /Length {stream.Length} >>\nstream\n{stream}\nendstream",                                                                                   // 4
            "<< /Type /OCG /Name (Grundriss) >>",                                                                                                             // 5
            "<< /Type /OCG /Name (Ma\\337e) >>",                                                                                                             // 6
            "<< /Type /OCG /Name (Notizen) >>");                                                                                                              // 7
    }

    /// <summary>Lage der Rechtecke in <see cref="CreateLayers"/> (Anzeige-Koordinaten, y nach unten).</summary>
    public static class LayerLayout
    {
        public static readonly VelluraPdf.Engine.PdfRect Floor = new(110, 110, 290, 190);
        public static readonly VelluraPdf.Engine.PdfRect Notes = new(110, 360, 290, 440);
        public static readonly VelluraPdf.Engine.PdfRect Dimensions = new(110, 610, 290, 690);
    }

    /// <summary>
    /// Dreiseitiges PDF mit Links auf Seite 1 (Rechtecke in Anzeige-Koordinaten in <see cref="LinkLayout"/>):
    /// /Dest auf Seite 3 (Position 200 pt von oben), /URI, /Launch (darf nicht geliefert werden), /GoTo auf Seite 2,
    /// javascript:-Adresse sowie die nur als Text geschriebene Adresse „www.example.com“. Unter dem /URI-Link steht
    /// dieselbe Adresse noch einmal als Text (darf nicht doppelt erscheinen).
    /// </summary>
    public static string CreateLinks(string path)
    {
        const string content = "BT /F1 14 Tf 72 655 Td (https://example.org/a) Tj ET\nBT /F1 14 Tf 72 442 Td (Mehr unter www.example.com heute) Tj ET";
        return FromObjects(path,
            "<< /Type /Catalog /Pages 2 0 R >>",                                                                          // 1
            "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",                                                       // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 6 0 R >> >> /Contents 7 0 R /Annots [8 0 R 9 0 R 10 0 R 11 0 R 12 0 R] >>", // 3
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",                                                     // 4
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] >>",                                                     // 5
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                          // 6
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",                                            // 7
            "<< /Type /Annot /Subtype /Link /Rect [72 700 200 720] /Border [0 0 0] /Dest [5 0 R /XYZ 0 642 null] >>",     // 8
            "<< /Type /Annot /Subtype /Link /Rect [72 650 260 670] /Border [0 0 0] /A << /S /URI /URI (https://example.org/a) >> >>", // 9
            "<< /Type /Annot /Subtype /Link /Rect [72 600 200 620] /Border [0 0 0] /A << /S /Launch /F (calc.exe) >> >>", // 10
            "<< /Type /Annot /Subtype /Link /Rect [72 550 200 570] /Border [0 0 0] /A << /S /GoTo /D [4 0 R /Fit] >> >>", // 11
            "<< /Type /Annot /Subtype /Link /Rect [72 500 200 520] /Border [0 0 0] /A << /S /URI /URI (javascript:alert\\(1\\)) >> >>"); // 12
    }

    /// <summary>
    /// Zweiseitiges PDF mit Kommentaren: Seite 1 „Das ist wichtig hier“ mit Hervorhebung über „wichtig“ (Verfasser Anna,
    /// geändert am 1.12.2026 10:30 +01:00, Kommentar „Bitte pruefen“); Seite 2 eine Notiz von Bert über zwei Zeilen.
    /// </summary>
    public static string CreateComments(string path)
    {
        const string content = "BT /F1 14 Tf 72 742 Td (Das ist wichtig hier) Tj ET";
        return FromObjects(path,
            "<< /Type /Catalog /Pages 2 0 R >>",                                                                          // 1
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",                                                             // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 5 0 R >> >> /Contents 6 0 R /Annots [7 0 R] >>", // 3
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [8 0 R] >>",                                    // 4
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                          // 5
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",                                            // 6
            "<< /Type /Annot /Subtype /Highlight /Rect [118 738 162 756] /QuadPoints [118 756 162 756 118 738 162 738] /C [1 1 0] /T (Anna) /M (D:20261201103000+01'00') /Contents (Bitte pruefen) >>", // 7
            "<< /Type /Annot /Subtype /Text /Rect [300 500 320 520] /C [1 0.8 0] /T (Bert) /Contents (Zeile eins\rZeile zwei) >>"); // 8
    }

    /// <summary>Einseitiges PDF mit Unterschriftfeld; signiert ist es nur mit /V.</summary>
    public static string CreateSigned(string path, bool signed) => FromObjects(path,
        "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [4 0 R] /SigFlags 3 >> >>",
        "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [4 0 R] >>",
        $"<< /Type /Annot /Subtype /Widget /FT /Sig /T (Unterschrift) /Rect [72 72 200 100] /F 4 /P 3 0 R {(signed ? "/V 5 0 R" : "")} >>",
        "<< /Type /Sig /Filter /Adobe.PPKLite /SubFilter /adbe.pkcs7.detached /ByteRange [0 10 20 10] /Contents <3082010A> >>");

    /// <summary>
    /// Einseitiges PDF voller versteckter Daten: Dokumentinfo (Titel, Autor), XMP-Metadaten, Programmdaten der Seite,
    /// ein eingebetteter Anhang „geheim.txt“ (auch als Dateianhang-Kommentar), Dokument-JavaScript, ein Skript beim
    /// Öffnen und als Seitenaktion, eine Markierung mit Kommentar, ein Web-Link und ein Link, der ein Skript startet.
    /// </summary>
    public static string CreateHidden(string path)
    {
        const string content = "BT /F1 14 Tf 72 742 Td (Sichtbarer Text) Tj ET";
        const string xmp = "<x:xmpmeta><dc:creator>Geheimer Autor</dc:creator></x:xmpmeta>";
        const string attachment = "Vertraulicher Anhang";
        return FromObjectsWithTrailer(path, "/Info 17 0 R ",
            "<< /Type /Catalog /Pages 2 0 R /Metadata 9 0 R /Names << /EmbeddedFiles 10 0 R /JavaScript 13 0 R >> /OpenAction 15 0 R /AA << /WC 15 0 R >> >>", // 1
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                                  // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R /Annots [6 0 R 7 0 R 8 0 R 16 0 R] /AA << /O 15 0 R >> /PieceInfo << /App << /Private (Programmdaten) >> >> >>", // 3
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                          // 4
            $"<< /Length {content.Length} >>\nstream\n{content}\nendstream",                                            // 5
            "<< /Type /Annot /Subtype /Highlight /Rect [70 738 180 756] /QuadPoints [70 756 180 756 70 738 180 738] /C [1 1 0] /T (Anna) /Contents (Interner Kommentar) >>", // 6
            "<< /Type /Annot /Subtype /Link /Rect [72 600 200 620] /Border [0 0 0] /A << /S /URI /URI (https://example.org/) >> >>", // 7
            "<< /Type /Annot /Subtype /Link /Rect [72 550 200 570] /Border [0 0 0] /A 15 0 R >>",                         // 8
            $"<< /Type /Metadata /Subtype /XML /Length {xmp.Length} >>\nstream\n{xmp}\nendstream",                       // 9
            "<< /Names [(geheim.txt) 11 0 R] >>",                                                                          // 10
            "<< /Type /Filespec /F (geheim.txt) /UF (geheim.txt) /EF << /F 12 0 R >> >>",                                // 11
            $"<< /Type /EmbeddedFile /Length {attachment.Length} >>\nstream\n{attachment}\nendstream",                   // 12
            "<< /Names [(init) 14 0 R] >>",                                                                                // 13
            "<< /S /JavaScript /JS (app.alert\\(1\\)) >>",                                                                // 14
            "<< /S /JavaScript /JS (app.alert\\(2\\)) >>",                                                                // 15
            "<< /Type /Annot /Subtype /FileAttachment /Rect [300 500 320 520] /FS 11 0 R /Contents (Anhang) >>",         // 16
            "<< /Title (Geheimer Titel) /Author (Max Mustermann) >>");                                                    // 17
    }

    /// <summary>Mittelpunkte der Links aus <see cref="CreateLinks"/> (Anzeige-Koordinaten, Seite 842 pt hoch).</summary>
    public static class LinkLayout
    {
        public static readonly (double X, double Y) ToPage3 = (136, 842 - 710);
        public static readonly (double X, double Y) Web = (166, 842 - 660);
        public static readonly (double X, double Y) Launch = (136, 842 - 610);
        public static readonly (double X, double Y) ToPage2 = (136, 842 - 560);
        public static readonly (double X, double Y) Script = (136, 842 - 510);
        public static readonly (double X, double Y) TextUrl = (200, 842 - 446);
    }

    /// <summary>Textzeile für <see cref="CreateWithContent"/>: Grundlinie <paramref name="y"/> von oben (Anzeige-Koordinaten).</summary>
    public static string Line(string text, double y, double x = 72) =>
        FormattableString.Invariant($"BT /F1 14 Tf {x} {842 - y} Td ({text}) Tj ET\n");

    /// <summary>
    /// Einseitiges AcroForm-Formular: Textfeld „Name“ (ohne Erscheinungsbild, NeedAppearances),
    /// Kontrollkästchen „Zustimmung“ (mit Erscheinungsbild) und Auswahlliste „Land“.
    /// Feldpositionen in Anzeige-Koordinaten (y nach unten) stehen in <see cref="FormLayout"/>.
    /// </summary>
    public static string CreateForm(string path)
    {
        string Stream(string dict, string data) => $"<< {dict} /Length {data.Length} >>\nstream\n{data}\nendstream";
        var objects = new List<string>
        {
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 5 0 R >>",                                                         // 1
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                                   // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 6 0 R /Annots [7 0 R 8 0 R 9 0 R] >>", // 3
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                          // 4
            "<< /Fields [7 0 R 8 0 R 9 0 R] /NeedAppearances true /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 4 0 R >> >> >>", // 5
            Stream("", "BT /F1 12 Tf 40 748 Td (Name:) Tj 0 -50 Td (Zustimmung:) Tj 0 -50 Td (Land:) Tj ET"),           // 6
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /Rect [140 742 440 766] /F 4 /P 3 0 R /DA (/Helv 12 Tf 0 g) /MK << /BC [0 0 0] >> >>", // 7
            "<< /Type /Annot /Subtype /Widget /FT /Btn /T (Zustimmung) /Rect [140 692 158 710] /F 4 /P 3 0 R /V /Off /AS /Off /MK << /BC [0 0 0] >> /AP << /N << /Yes 10 0 R /Off 11 0 R >> >> >>", // 8
            "<< /Type /Annot /Subtype /Widget /FT /Ch /Ff 131072 /T (Land) /Rect [140 642 340 666] /F 4 /P 3 0 R /DA (/Helv 12 Tf 0 g) /Opt [(Deutschland) (Schweiz) (Liechtenstein)] /V (Deutschland) /MK << /BC [0 0 0] >> >>", // 9
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 18 18]", "0 g 0.5 w 0.25 0.25 17.5 17.5 re S 4 4 10 10 re f"), // 10
            Stream("/Type /XObject /Subtype /Form /BBox [0 0 18 18]", "0 g 0.5 w 0.25 0.25 17.5 17.5 re S"),                // 11
        };
        var ms = new MemoryStream();
        void W(string s) => ms.Write(Encoding.Latin1.GetBytes(s));
        W("%PDF-1.7\n%\xE2\xE3\xCF\xD3\n");
        var offsets = new List<long>();
        for (int i = 0; i < objects.Count; i++)
        {
            offsets.Add(ms.Position);
            W($"{i + 1} 0 obj\n{objects[i]}\nendobj\n");
        }
        long xref = ms.Position;
        W($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) W($"{o:D10} 00000 n \n");
        W($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    /// <summary>Mittelpunkte der Felder aus <see cref="CreateForm"/> (Anzeige-Koordinaten, Seite 842 pt hoch).</summary>
    public static class FormLayout
    {
        public static readonly (double X, double Y) Name = (290, 842 - 754);
        public static readonly (double X, double Y) Zustimmung = (149, 842 - 701);
        public static readonly (double X, double Y) Land = (240, 842 - 654);
        public static readonly (double X, double Y) Outside = (500, 400);
    }

    /// <summary>PDF Standard Security Handler, Revision 2 (RC4, 40 Bit) – nur für Tests.</summary>
    private sealed class Encryption
    {
        public const int P = -44;
        private static readonly byte[] Pad = Convert.FromHexString("28BF4E5E4E758A4164004E56FFFA01082E2E00B6D0683E802F0CA9FE6453697A");
        public byte[] O { get; }
        public byte[] U { get; }
        private readonly byte[] _key;

        public Encryption(string password, byte[] id)
        {
            byte[] user = Padded(password), owner = Padded(password + "-owner");
            O = Rc4(MD5.HashData(owner)[..5], user);
            var buf = new List<byte>(user);
            buf.AddRange(O);
            buf.AddRange(BitConverter.GetBytes(P));
            buf.AddRange(id);
            _key = MD5.HashData(buf.ToArray())[..5];
            U = Rc4(_key, Pad);
        }

        public byte[] EncryptObject(int num, byte[] data)
        {
            var k = new byte[_key.Length + 5];
            _key.CopyTo(k, 0);
            k[5] = (byte)num; k[6] = (byte)(num >> 8); k[7] = (byte)(num >> 16); k[8] = 0; k[9] = 0;
            return Rc4(MD5.HashData(k)[..10], data);
        }

        private static byte[] Padded(string pw)
        {
            var b = Encoding.Latin1.GetBytes(pw);
            return b.Concat(Pad).Take(32).ToArray();
        }

        private static byte[] Rc4(byte[] key, byte[] data)
        {
            var s = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
            for (int i = 0, j = 0; i < 256; i++)
            {
                j = (j + s[i] + key[i % key.Length]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
            }
            var outp = new byte[data.Length];
            for (int n = 0, i = 0, j = 0; n < data.Length; n++)
            {
                i = (i + 1) & 255;
                j = (j + s[i]) & 255;
                (s[i], s[j]) = (s[j], s[i]);
                outp[n] = (byte)(data[n] ^ s[(s[i] + s[j]) & 255]);
            }
            return outp;
        }
    }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vellura-tests-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { /* egal */ }
    }
}

/// <summary>Gemeinsame Prüfungen für geschriebene PDF-Dateien.</summary>
internal static class PdfAssert
{
    /// <summary>
    /// Prüft die Querverweistabelle streng: Jeder Eintrag zeigt genau auf „n g obj“. PDFium repariert defekte Tabellen
    /// stillschweigend – andere Programme nicht unbedingt.
    /// </summary>
    public static void ValidXref(string path, int minObjects = 6)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Encoding.Latin1.GetString(bytes);
        int sx = text.LastIndexOf("startxref", StringComparison.Ordinal);
        int xref = int.Parse(Regex.Match(text[(sx + 9)..], @"\d+").Value, CultureInfo.InvariantCulture);
        Assert.StartsWith("xref", text[xref..]);
        var lines = text[(xref + 4)..text.IndexOf("trailer", xref, StringComparison.Ordinal)].Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        int num = 0, checkedObjects = 0;
        foreach (var line in lines)
        {
            var parts = line.Trim().Split(' ');
            if (parts.Length == 2) { num = int.Parse(parts[0], CultureInfo.InvariantCulture); continue; }
            if (parts[2] == "n")
            {
                int offset = int.Parse(parts[0], CultureInfo.InvariantCulture), gen = int.Parse(parts[1], CultureInfo.InvariantCulture);
                Assert.Matches($"^{num} {gen} obj", text.Substring(offset, 20));
                checkedObjects++;
            }
            num++;
        }
        Assert.True(checkedObjects >= minObjects);
        Assert.Contains("/Root", text[text.LastIndexOf("trailer", StringComparison.Ordinal)..]);
    }
}
