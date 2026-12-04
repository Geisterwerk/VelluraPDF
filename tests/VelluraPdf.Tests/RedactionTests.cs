using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class RedactionTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    /// <summary>Zeile „Seite n Inhalt Suchwort…“ der Test-PDFs (Anzeige-Koordinaten).</summary>
    private static readonly PdfRect TextLine = new(60, 82, 330, 106);

    /// <summary>Gesamter Dateiinhalt plus alle entpackbaren Streams als Text – hier darf nichts Geschwärztes stehen.</summary>
    private static string Everything(string file)
    {
        var bytes = File.ReadAllBytes(file);
        var raw = Encoding.Latin1.GetString(bytes);
        var all = new StringBuilder(raw);
        foreach (Match m in Regex.Matches(raw, @"stream\r?\n"))
        {
            int start = m.Index + m.Length, end = raw.IndexOf("endstream", start, StringComparison.Ordinal);
            if (end < 0) continue;
            try
            {
                using var z = new ZLibStream(new MemoryStream(bytes, start, end - start), CompressionMode.Decompress);
                using var r = new StreamReader(z, Encoding.Latin1);
                all.Append('\n').Append(r.ReadToEnd());
            }
            catch (InvalidDataException) { /* nicht komprimiert */ }
        }
        // Texte in PDF-Strings können als UTF-16 vorliegen
        return all.ToString().Replace("\0", "");
    }

    private static int Dark(RasterImage img, PdfRect area)
    {
        int n = 0;
        for (int y = (int)(area.Y0 * img.Scale); y < (int)(area.Y1 * img.Scale); y++)
            for (int x = (int)(area.X0 * img.Scale); x < (int)(area.X1 * img.Scale); x++)
            {
                int i = y * img.Stride + x * 4;
                if (img.Pixels[i] < 40 && img.Pixels[i + 1] < 40 && img.Pixels[i + 2] < 40) n++;
            }
        return n;
    }

    [Fact]
    public void Redacted_text_and_annotations_are_gone_from_the_saved_file()
    {
        var src = TestPdf.Create(_tmp.File("geheim.pdf"), 3);
        var output = _tmp.File("geschwaerzt.pdf");
        using (var doc = _engine.Open(src).Document)
        {
            doc.AddAnnotation(0, new Annotation("n", AnnotationKind.Note, new PdfRect(400, 300, 424, 324), new PdfColor(255, 214, 0), "GeheimeNotiz"));
            Assert.Contains("Seite 1 Inhalt", doc.GetPageText(0).Text);
            doc.Redact(0, [TextLine]);

            Assert.Equal(3, doc.PageCount);
            Assert.True(doc.GetPageText(0).IsEmpty, "Auf der geschwärzten Seite ist kein Text mehr");
            Assert.Empty(doc.GetAnnotations(0));
            Assert.Contains("Seite 2 Inhalt", doc.GetPageText(1).Text); // andere Seiten unverändert
            var img = doc.Render(0, 1);
            double area = TextLine.Width * TextLine.Height;
            Assert.True(Dark(img, TextLine) > area * 0.95, "Bereich ist schwarz");
            Assert.True(Dark(img, new PdfRect(60, 300, 330, 400)) == 0, "Rest der Seite bleibt hell");
            Assert.Equal(595, doc.GetPageInfos()[0].Width, 1);
            doc.Save(output);
        }

        var text = Everything(output);
        Assert.DoesNotContain("Seite 1 Inhalt", text);
        Assert.DoesNotContain("GeheimeNotiz", text);
        Assert.Contains("Seite 2 Inhalt", text);

        using var reopened = _engine.Open(output).Document;
        Assert.Equal(3, reopened.PageCount);
        Assert.True(reopened.GetPageText(0).IsEmpty);
        Assert.True(Dark(reopened.Render(0, 1), TextLine) > TextLine.Width * TextLine.Height * 0.95);
    }

    [Fact]
    public void Redacting_the_same_page_twice_leaves_no_earlier_page_image_behind()
    {
        var output = _tmp.File("zweimal.pdf");
        using (var doc = _engine.Open(TestPdf.Create(_tmp.File("zweimal-quelle.pdf"), 1)).Document)
        {
            doc.AddAnnotation(0, new Annotation("t", AnnotationKind.FreeText, new PdfRect(72, 300, 400, 330), new PdfColor(0, 0, 0), "ZweiterBereich", FontSize: 14));
            doc.Redact(0, [TextLine]);              // erstes Bild enthält „ZweiterBereich“ noch sichtbar
            doc.Redact(0, [new PdfRect(60, 290, 420, 340)]);
            doc.Save(output);
        }
        // Das erste Seitenbild darf nicht als verwaistes Objekt in der Datei stehen: genau ein Bild bleibt.
        var raw = Encoding.Latin1.GetString(File.ReadAllBytes(output));
        Assert.Single(Regex.Matches(raw, @"/Subtype\s*/Image"));
        Assert.DoesNotContain("ZweiterBereich", Everything(output));
        using var reopened = _engine.Open(output).Document;
        var img = reopened.Render(0, 1);
        Assert.True(Dark(img, TextLine) > TextLine.Width * TextLine.Height * 0.95);
        Assert.True(Dark(img, new PdfRect(72, 300, 400, 330)) > 328 * 30 * 0.95);
    }

    [Fact]
    public void Saving_a_redacted_document_keeps_outline_and_other_pages_intact()
    {
        var output = _tmp.File("gliederung.pdf");
        var opened = _engine.Open(TestPdf.Create(_tmp.File("gliederung-quelle.pdf"), 4));
        using (var doc = opened.Document)
        {
            doc.Redact(2, [TextLine]);
            doc.Save(output);
        }
        var again = _engine.Open(output);
        using var reopened = again.Document;
        Assert.Empty(again.Warnings);
        Assert.Equal(4, reopened.PageCount);
        Assert.Equal(opened.Outline.Select(o => o.Title), again.Outline.Select(o => o.Title));
        Assert.Contains("Seite 4 Inhalt", reopened.GetPageText(3).Text);
        Assert.True(reopened.GetPageText(2).IsEmpty);
    }

    [Fact]
    public void Redaction_keeps_the_page_upright_on_rotated_pages()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("quer.pdf"), 2)).Document;
        doc.RotatePages([0], 90);
        var info = doc.GetPageInfos()[0];
        Assert.Equal(842, info.Width, 1);
        var corner = new PdfRect(20, 20, 120, 60);
        doc.Redact(0, [corner]);
        var after = doc.GetPageInfos()[0];
        Assert.Equal(842, after.Width, 1);
        Assert.Equal(595, after.Height, 1);
        var img = doc.Render(0, 1);
        Assert.True(Dark(img, corner) > corner.Width * corner.Height * 0.95);
        Assert.Equal(0, Dark(img, new PdfRect(20, 200, 120, 240)));
    }

    [Fact]
    public void Redacted_form_field_values_do_not_survive()
    {
        var output = _tmp.File("formular-geschwaerzt.pdf");
        using (var doc = _engine.Open(TestPdf.CreateForm(_tmp.File("formular.pdf"))).Document)
        {
            var at = new PdfPoint(TestPdf.FormLayout.Name.X, TestPdf.FormLayout.Name.Y);
            doc.FormMouse(0, FormMouseAction.Down, at, FormModifiers.None);
            doc.FormMouse(0, FormMouseAction.Up, at, FormModifiers.None);
            doc.FormText("Erika Geheim");
            doc.FormKillFocus();
            var name = doc.GetFormFields(0).Single(f => f.Name == "Name").Bounds;
            doc.Redact(0, [name]);
            Assert.Empty(doc.GetFormFields(0));
            doc.Save(output);
        }
        Assert.DoesNotContain("Erika Geheim", Everything(output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)] // schreibgeschützt: nicht über das Formular änderbar, erst das Speichern leert den Elternwert
    public void A_field_shown_on_several_pages_loses_its_value_everywhere(bool readOnly)
    {
        // Ein Feld „Name“ mit je einem Widget auf Seite 1 und 2; beide zeigen den Wert über ihr Erscheinungsbild.
        string Stream(string dict, string data) => $"<< {dict} /Length {data.Length} >>\nstream\n{data}\nendstream";
        const string Ap = "/Type /XObject /Subtype /Form /BBox [0 0 300 24] /Resources << /Font << /Helv 5 0 R >> >>";
        var src = Build(_tmp.File("zweiseitig.pdf"),
            "<< /Type /Catalog /Pages 2 0 R /AcroForm << /Fields [6 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 5 0 R >> >> >> >>", // 1
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 >>",                                                                  // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [7 0 R] >>",                                         // 3
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Annots [8 0 R] >>",                                         // 4
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                               // 5
            "<< /FT /Tx /T (Name) /V (MehrseitenGeheim) /DA (/Helv 12 Tf 0 g) /Kids [7 0 R 8 0 R]" + (readOnly ? " /Ff 1" : "") + " >>",                         // 6
            "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /Rect [140 600 440 624] /F 4 /P 3 0 R /AP << /N 9 0 R >> >>",     // 7
            "<< /Type /Annot /Subtype /Widget /Parent 6 0 R /Rect [140 600 440 624] /F 4 /P 4 0 R /AP << /N 10 0 R >> >>",    // 8
            Stream(Ap, "BT /Helv 12 Tf 2 6 Td (MehrseitenGeheim) Tj ET"),                                                       // 9
            Stream(Ap, "BT /Helv 12 Tf 2 6 Td (MehrseitenGeheim) Tj ET"));                                                      // 10
        var output = _tmp.File("zweiseitig-geschwaerzt.pdf");
        using (var doc = _engine.Open(src).Document)
        {
            Assert.Equal("MehrseitenGeheim", doc.GetFormFields(1).Single().Value);
            doc.Redact(0, [new PdfRect(0, 0, 595, 842)]);
            if (!readOnly) Assert.Equal("", doc.GetFormFields(1).Single().Value);
            doc.Save(output);
        }
        Assert.DoesNotContain("MehrseitenGeheim", Everything(output));
        using var reopened = _engine.Open(output).Document;
        var field = reopened.GetFormFields(1).Single();
        Assert.Equal(("Name", ""), (field.Name, field.Value));                             // Feld auf Seite 2 bleibt nutzbar
    }

    [Fact]
    public void Tags_xfa_thumbnails_and_default_values_do_not_keep_redacted_text()
    {
        // Getaggtes PDF: Text der Seite steht zusätzlich als /ActualText und /Alt in der Struktur, als XFA-Daten,
        // im Vorschaubild, in /PieceInfo und als Vorgabe- bzw. Rich-Text-Wert (/DV, /RV) des Felds.
        string Stream(string dict, string data) => $"<< {dict} /Length {data.Length} >>\nstream\n{data}\nendstream";
        var src = Build(_tmp.File("getaggt.pdf"),
            "<< /Type /Catalog /Pages 2 0 R /AcroForm 5 0 R /StructTreeRoot 8 0 R /MarkInfo << /Marked true >> >>",        // 1
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",                                                                          // 2
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 4 0 R >> >> /Contents 6 0 R"
                + " /Annots [7 0 R] /StructParents 0 /Thumb 10 0 R /PieceInfo << /Vellura << /Private (PieceGeheim) >> >> >>", // 3
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>",                                 // 4
            "<< /Fields [7 0 R] /XFA [(datasets) 9 0 R] /DA (/Helv 0 Tf 0 g) /DR << /Font << /Helv 4 0 R >> >> >>",           // 5
            Stream("", TestPdf.Line("Seite 1 Inhalt", 100)),                                                                      // 6
            "<< /Type /Annot /Subtype /Widget /FT /Tx /T (Name) /Rect [140 600 440 624] /F 4 /P 3 0 R /DA (/Helv 12 Tf 0 g)"
                + " /V (WertGeheim) /DV (VorgabeGeheim) /RV (RichGeheim) >>",                                                    // 7
            "<< /Type /StructTreeRoot /K 11 0 R >>",                                                                              // 8
            Stream("", "<xfa:datasets><Name>XfaGeheim</Name></xfa:datasets>"),                                                     // 9
            Stream("/Type /XObject /Subtype /Image /Width 11 /Height 1 /ColorSpace /DeviceGray /BitsPerComponent 8", "ThumbGeheim"), // 10
            "<< /Type /StructElem /S /P /P 8 0 R /Pg 3 0 R /K 0 /ActualText (StrukturGeheim) /Alt (AltGeheim) >>");           // 11
        var output = _tmp.File("getaggt-geschwaerzt.pdf");
        using (var doc = _engine.Open(src).Document)
        {
            doc.Redact(0, [TextLine]);
            doc.Save(output);
        }

        var text = Everything(output);
        foreach (var secret in new[] { "Seite 1 Inhalt", "PieceGeheim", "XfaGeheim", "ThumbGeheim", "StrukturGeheim", "AltGeheim", "WertGeheim", "VorgabeGeheim", "RichGeheim" })
            Assert.DoesNotContain(secret, text);
        PdfAssert.ValidXref(output);
        using var reopened = _engine.Open(output).Document;
        Assert.Equal(1, reopened.PageCount);
        Assert.True(Dark(reopened.Render(0, 1), TextLine) > TextLine.Width * TextLine.Height * 0.95);
    }

    /// <summary>Einfaches PDF aus den angegebenen Objekten (Nummer = Position + 1).</summary>
    private static string Build(string path, params string[] objects)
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
        W($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF\n");
        File.WriteAllBytes(path, ms.ToArray());
        return path;
    }

    [Fact]
    public void Redact_command_undo_restores_the_original_page()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("rueck.pdf"), 3)).Document;
        var cmd = new RedactCommand(new Dictionary<int, IReadOnlyList<PdfRect>> { [1] = [TextLine], [2] = [TextLine, new PdfRect(10, 10, 20, 20)] });
        Assert.Equal("3 Bereiche schwärzen", cmd.Label);
        cmd.Do(doc);
        Assert.True(doc.GetPageText(1).IsEmpty);
        Assert.True(doc.GetPageText(2).IsEmpty);
        cmd.Undo(doc);
        Assert.Equal(3, doc.PageCount);
        Assert.Contains("Seite 1 Inhalt", doc.GetPageText(0).Text);
        Assert.Contains("Seite 2 Inhalt", doc.GetPageText(1).Text);
        Assert.Contains("Seite 3 Inhalt", doc.GetPageText(2).Text);
        cmd.Do(doc); // Wiederholen
        Assert.True(doc.GetPageText(1).IsEmpty);
    }

    [Fact]
    public void Redaction_on_a_single_page_document_can_be_undone()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("eine.pdf"), 1)).Document;
        var cmd = new RedactCommand(new Dictionary<int, IReadOnlyList<PdfRect>> { [0] = [TextLine] });
        cmd.Do(doc);
        Assert.True(doc.GetPageText(0).IsEmpty);
        cmd.Undo(doc);
        Assert.Equal(1, doc.PageCount);
        Assert.Contains("Seite 1 Inhalt", doc.GetPageText(0).Text);
        cmd.Do(doc);
        Assert.Equal(1, doc.PageCount);
        Assert.True(doc.GetPageText(0).IsEmpty);
    }
}
