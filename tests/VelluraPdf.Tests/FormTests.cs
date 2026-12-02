using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

public sealed class FormTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private IPdfDocument OpenForm(string name = "form.pdf") => _engine.Open(TestPdf.CreateForm(_tmp.File(name))).Document;

    private static PdfPoint P((double X, double Y) p) => new(p.X, p.Y);

    private static FormField Field(IPdfDocument doc, string name) => doc.GetFormFields(0).Single(f => f.Name == name);

    private static void Click(IPdfDocument doc, (double X, double Y) at)
    {
        doc.FormMouse(0, FormMouseAction.Down, P(at), FormModifiers.None);
        doc.FormMouse(0, FormMouseAction.Up, P(at), FormModifiers.None);
    }

    /// <summary>Zahl deutlich veränderter Pixel im Bereich zwischen zwei Darstellungen (Maßstab 2).</summary>
    private static int Changed(RasterImage a, RasterImage b, PdfRect area)
    {
        int n = 0;
        for (int y = (int)(area.Y0 * 2); y < (int)(area.Y1 * 2); y++)
            for (int x = (int)(area.X0 * 2); x < (int)(area.X1 * 2); x++)
            {
                int i = y * a.Stride + x * 4;
                if (Math.Abs(a.Pixels[i] - b.Pixels[i]) + Math.Abs(a.Pixels[i + 1] - b.Pixels[i + 1]) + Math.Abs(a.Pixels[i + 2] - b.Pixels[i + 2]) > 90) n++;
            }
        return n;
    }

    private static RasterImage Render(IPdfDocument doc) => doc.Render(0, 2);

    private static PdfRect Inner(PdfRect r) => new(r.X0 + 3, r.Y0 + 3, r.X1 - 3, r.Y1 - 3);

    [Fact]
    public void Fields_are_listed_with_kind_value_and_position()
    {
        using var doc = OpenForm();
        Assert.True(doc.HasForm);
        var fields = doc.GetFormFields(0);
        Assert.Equal(["Name", "Zustimmung", "Land"], fields.Select(f => f.Name));
        Assert.Equal([FormFieldKind.Text, FormFieldKind.CheckBox, FormFieldKind.ComboBox], fields.Select(f => f.Kind));
        Assert.Equal("Deutschland", fields[2].Value);
        Assert.False(fields[1].IsChecked);
        var name = fields[0].Bounds;
        Assert.InRange(name.X0, 139, 141);
        Assert.InRange(name.Y0, 842 - 767, 842 - 765);

        using var plain = _engine.Open(TestPdf.Create(_tmp.File("plain.pdf"), 1)).Document;
        Assert.False(plain.HasForm);
        Assert.Empty(plain.GetFormFields(0));
    }

    [Fact]
    public void Typing_into_a_text_field_changes_value_and_rendering()
    {
        using var doc = OpenForm();
        var box = Inner(Field(doc, "Name").Bounds);
        var empty = Render(doc);

        Click(doc, TestPdf.FormLayout.Name);
        var typed = doc.FormText("Max Müller");
        Assert.True(typed.Handled);
        Assert.Equal(0, typed.FocusPage);
        Assert.Contains(0, typed.Repaint);
        Assert.True(Changed(empty, Render(doc), box) > 100, "Eingegebener Text muss sichtbar sein");

        var back = doc.FormKey(0x08, FormModifiers.None); // Rücktaste
        Assert.True(back.Handled);
        var done = doc.FormKillFocus();
        Assert.Null(done.FocusPage);
        Assert.Equal("Max Mülle", Field(doc, "Name").Value);
        Assert.True(Changed(empty, Render(doc), box) > 100, "Wert bleibt nach dem Verlassen sichtbar");
    }

    [Fact]
    public void Clicking_a_checkbox_toggles_it()
    {
        using var doc = OpenForm();
        var box = Inner(Field(doc, "Zustimmung").Bounds);
        var before = Render(doc);
        Click(doc, TestPdf.FormLayout.Zustimmung);
        Assert.True(Field(doc, "Zustimmung").IsChecked);
        Assert.True(Changed(before, Render(doc), box) > 30, "Häkchen muss sichtbar sein");
        Click(doc, TestPdf.FormLayout.Zustimmung);
        Assert.False(Field(doc, "Zustimmung").IsChecked);
    }

    [Fact]
    public void Tab_moves_focus_to_the_next_field()
    {
        using var doc = OpenForm();
        Click(doc, TestPdf.FormLayout.Name);
        doc.FormText("Tab");
        Assert.True(doc.FormKey(0x09, FormModifiers.None).Handled);
        doc.FormText(" "); // Leertaste kreuzt das nun fokussierte Kontrollkästchen an
        Assert.Equal("Tab", Field(doc, "Name").Value);
        Assert.True(Field(doc, "Zustimmung").IsChecked);
    }

    [Fact]
    public void Clipboard_commands_work_in_focused_field()
    {
        using var doc = OpenForm();
        Click(doc, TestPdf.FormLayout.Name);
        doc.FormText("Hallo Welt");
        doc.FormCommand(FormEditCommand.SelectAll);
        Assert.Equal("Hallo Welt", doc.FormSelectedText());
        doc.FormPaste("Neu");
        doc.FormCommand(FormEditCommand.Undo);
        doc.FormCommand(FormEditCommand.Redo);
        doc.FormKillFocus();
        Assert.Equal("Neu", Field(doc, "Name").Value);
        Assert.Equal("", doc.FormSelectedText());
    }

    [Fact]
    public void Filled_values_survive_saving_and_page_edits()
    {
        var path = _tmp.File("form.pdf");
        RasterImage empty;
        using (var doc = OpenForm())
        {
            empty = Render(doc);
            Click(doc, TestPdf.FormLayout.Name);
            doc.FormText("Erika");
            Click(doc, TestPdf.FormLayout.Zustimmung); // wechselt den Fokus, übernimmt „Erika“
            Assert.Equal("Erika", Field(doc, "Name").Value);

            Click(doc, TestPdf.FormLayout.Name);
            doc.FormText(" M.");
            doc.RotatePages([0], 90); // schließt die aktive Formularseite und übernimmt die Eingabe
            doc.RotatePages([0], -90);
            Assert.Equal("Erika M.", Field(doc, "Name").Value);

            Click(doc, TestPdf.FormLayout.Name);
            doc.FormText("!");
            doc.Save(path); // Speichern übernimmt die laufende Eingabe und öffnet neu
            Assert.Equal("Erika M.!", Field(doc, "Name").Value);
            Assert.True(doc.HasForm);
        }

        using var reopened = _engine.Open(path).Document;
        Assert.Equal("Erika M.!", Field(reopened, "Name").Value);
        Assert.True(Field(reopened, "Zustimmung").IsChecked);
        Assert.True(Changed(empty, Render(reopened), Inner(Field(reopened, "Name").Bounds)) > 100);
    }

    [Fact]
    public void Events_without_form_or_focus_are_ignored()
    {
        using var plain = _engine.Open(TestPdf.Create(_tmp.File("plain.pdf"), 1)).Document;
        Assert.False(plain.FormMouse(0, FormMouseAction.Down, new PdfPoint(10, 10), FormModifiers.None).Handled);
        Assert.False(plain.FormText("x").Handled);

        using var doc = OpenForm();
        Assert.False(doc.FormText("x").Handled); // nichts fokussiert
        Click(doc, TestPdf.FormLayout.Outside);
        Assert.False(doc.FormKey(0x08, FormModifiers.None).Handled);
        Assert.Equal("", Field(doc, "Name").Value);
    }
}
