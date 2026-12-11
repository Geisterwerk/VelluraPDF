using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Formularfelder anlegen, ausfüllen, ändern, entfernen und speichern.</summary>
public sealed class FormFieldTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly PdfiumEngine _engine = new();

    public void Dispose() => _tmp.Dispose();

    private static readonly PdfRect Box = new(72, 100, 272, 124);

    [Fact]
    public void Creates_text_check_and_combo_fields_that_survive_saving()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 2);
        using (var doc = _engine.Open(path).Document)
        {
            Assert.False(doc.HasForm);
            doc.AddFormField(new FormFieldDefinition("Vorname", FormFieldKind.Text, 0, Box, Required: true, Value: "Anna"));
            doc.AddFormField(new FormFieldDefinition("Zustimmung", FormFieldKind.CheckBox, 0, new PdfRect(72, 140, 88, 156), Value: "ja"));
            doc.AddFormField(new FormFieldDefinition("Land", FormFieldKind.ComboBox, 1, Box, Options: ["Deutschland", "Österreich", "Schweiz"], Value: "Schweiz"));
            doc.AddFormField(new FormFieldDefinition("Bemerkung", FormFieldKind.Text, 1, new PdfRect(72, 200, 400, 300), Multiline: true, FontSize: 10));
            Assert.True(doc.HasForm);
            Assert.Equal(["Bemerkung", "Land", "Vorname", "Zustimmung"], doc.GetFormFieldNames().Order());

            var fields = doc.GetFormFields(0);
            var text = fields.Single(f => f.Name == "Vorname");
            Assert.Equal((FormFieldKind.Text, "Anna"), (text.Kind, text.Value));
            Assert.Equal(Box.X0, text.Bounds.X0, 0.5);
            Assert.Equal(Box.Y1, text.Bounds.Y1, 0.5);
            Assert.True(fields.Single(f => f.Name == "Zustimmung").IsChecked);
            Assert.Equal("Schweiz", doc.GetFormFields(1).Single(f => f.Name == "Land").Value);
            doc.Save(path);
        }
        using (var doc = _engine.Open(path).Document)
        {
            var land = doc.GetFormFieldAt(1, new PdfPoint(100, 110))!;
            Assert.Equal((FormFieldKind.ComboBox, "Schweiz"), (land.Kind, land.Value));
            Assert.Equal(["Deutschland", "Österreich", "Schweiz"], land.Options);
            var note = doc.GetFormFieldAt(1, new PdfPoint(100, 250))!;
            Assert.True(note.Multiline);
            var name = doc.GetFormFieldAt(0, new PdfPoint(100, 110))!;
            Assert.True(name.Required);
            Assert.Null(doc.GetFormFieldAt(0, new PdfPoint(500, 700)));
        }
    }

    [Fact]
    public void New_field_can_be_filled_in()
    {
        var path = TestPdf.Create(_tmp.File("a.pdf"), pages: 1);
        using var doc = _engine.Open(path).Document;
        doc.AddFormField(new FormFieldDefinition("Ort", FormFieldKind.Text, 0, Box));
        doc.FormMouse(0, FormMouseAction.Down, new PdfPoint(100, 112), FormModifiers.None);
        doc.FormMouse(0, FormMouseAction.Up, new PdfPoint(100, 112), FormModifiers.None);
        Assert.True(doc.FormText("Berlin").Handled);
        doc.FormKillFocus();
        Assert.Equal("Berlin", doc.GetFormFields(0).Single().Value);
        doc.Save(path);
        using var saved = _engine.Open(path).Document;
        Assert.Equal("Berlin", saved.GetFormFields(0).Single().Value);
        Assert.Contains("Berlin", saved.GetPageText(0).Text + string.Join("", saved.GetFormFields(0).Select(f => f.Value)));
    }

    [Fact]
    public void Keeps_unsaved_changes_and_existing_form()
    {
        var path = TestPdf.CreateForm(_tmp.File("f.pdf"));
        using var doc = _engine.Open(path).Document;
        var before = doc.GetFormFieldNames();
        doc.AddAnnotation(0, new Annotation(Annotation.NewId(), AnnotationKind.Note, new PdfRect(400, 400, 420, 420), new PdfColor(255, 200, 0), "bleibt"));
        doc.AddFormField(new FormFieldDefinition("Neu", FormFieldKind.CheckBox, 0, new PdfRect(400, 300, 416, 316)));
        Assert.Equal(before.Count + 1, doc.GetFormFieldNames().Count);
        Assert.Contains(doc.GetAnnotations(0), a => a.Contents == "bleibt");
        Assert.Equal(path, doc.Path);
        Assert.Throws<PdfEditException>(() => doc.AddFormField(new FormFieldDefinition("Name", FormFieldKind.Text, 0, Box)));

        doc.RemoveFormField("Name"); // fremdes Feld
        Assert.DoesNotContain("Name", doc.GetFormFieldNames());
        Assert.Throws<PdfEditException>(() => doc.RemoveFormField("Name"));
    }

    [Fact]
    public void Commands_undo_and_redo()
    {
        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        var field = new FormFieldDefinition("Datum", FormFieldKind.Text, 0, Box, Value: "1.1.2027");
        var add = new AddFormFieldCommand(field);
        add.Do(doc);
        var current = doc.GetFormFieldAt(0, new PdfPoint(100, 110))!;
        var changed = current with { Name = "Termin", Kind = FormFieldKind.ComboBox, Options = ["heute", "morgen"], Value = "morgen" };
        var replace = new ReplaceFormFieldCommand(current, changed);
        replace.Do(doc);
        Assert.Equal(["Termin"], doc.GetFormFieldNames());
        Assert.Equal("morgen", doc.GetFormFields(0).Single().Value);
        replace.Undo(doc);
        Assert.Equal("1.1.2027", doc.GetFormFields(0).Single(f => f.Name == "Datum").Value);
        var remove = new RemoveFormFieldCommand(current);
        remove.Do(doc);
        Assert.Empty(doc.GetFormFieldNames());
        remove.Undo(doc);
        add.Undo(doc);
        Assert.Empty(doc.GetFormFieldNames());
    }

    [Fact]
    public void Rejects_encrypted_documents_bad_names_and_empty_lists()
    {
        using var secret = _engine.Open(TestPdf.Create(_tmp.File("s.pdf"), pages: 1, password: "pw"), "pw").Document;
        Assert.Throws<PdfEditException>(() => secret.AddFormField(new FormFieldDefinition("x", FormFieldKind.Text, 0, Box)));

        using var doc = _engine.Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1)).Document;
        Assert.Throws<PdfEditException>(() => doc.AddFormField(new FormFieldDefinition("  ", FormFieldKind.Text, 0, Box)));
        Assert.Throws<PdfEditException>(() => doc.AddFormField(new FormFieldDefinition("Liste", FormFieldKind.ComboBox, 0, Box, Options: [" "])));
        Assert.False(doc.HasForm);
        doc.AddFormField(new FormFieldDefinition("a.b", FormFieldKind.Text, 0, Box));
        Assert.Equal(["a_b"], doc.GetFormFieldNames());
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Works_on_rotated_pages(int degrees)
    {
        var path = TestPdf.Create(_tmp.File("r.pdf"), pages: 1);
        using var doc = _engine.Open(path).Document;
        doc.RotatePages([0], degrees);
        var info = doc.GetPageInfos()[0];
        var box = new PdfRect(50, 60, 200, 90);
        doc.AddFormField(new FormFieldDefinition("Feld", FormFieldKind.Text, 0, box, Value: "Text"));
        var f = doc.GetFormFields(0).Single();
        Assert.Equal(box.X0, f.Bounds.X0, 0.5);
        Assert.Equal(box.Y0, f.Bounds.Y0, 0.5);
        Assert.Equal(box.X1, f.Bounds.X1, 0.5);
        Assert.Equal(box.Y1, f.Bounds.Y1, 0.5);
        Assert.True(info.Width > 0);
    }
}
