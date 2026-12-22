using System.Runtime.InteropServices;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Formularfelder anlegen und entfernen: Der aktuelle Stand wird (mit allen ungespeicherten Änderungen) in eine
/// private Temp-Datei geschrieben, dort ändert <see cref="PdfFormFieldWriter"/> das Formular, dann wird sie neu
/// geöffnet – PDFium kann Felder selbst nicht anlegen, liest sie aber beim Öffnen ein.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    private const int FormFlagRequired = 1 << 1, FormFlagMultiline = 1 << 12;

    public void AddFormField(FormFieldDefinition field)
    {
        var name = field.Name.Trim();
        if (name.Length == 0) throw new PdfEditException(Strings.Field_NameEmpty);
        if (name.Contains('.')) name = name.Replace('.', '_'); // Punkte trennen im PDF Feldebenen
        if (!FormFieldDefinition.IsSupported(field.Kind)) throw new ArgumentException("Nicht unterstützte Feldart", nameof(field));
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Field_Encrypted);
            if (GetFormFieldNames().Contains(name)) throw new PdfEditException(string.Format(Strings.Field_NameTaken, name));
            var (rect, quarter) = WidgetPlace(field);
            int count = Native.FPDF_GetPageCount(Doc);
            var named = field with { Name = name };
            RewriteAndReopen(bytes => PdfFormFieldWriter.Add(bytes, count, named, rect, quarter));
        }
    }

    /// <summary>Lage des Felds in PDF-Koordinaten und Drehung seiner Seite in Vierteln.</summary>
    private ((float, float, float, float) Rect, int Quarter) WidgetPlace(FormFieldDefinition field)
    {
        var page = LoadPage(field.PageIndex);
        try
        {
            var r = new Geometry(page).ToPage(field.Bounds);
            return ((r.Left, r.Bottom, r.Right, r.Top), Native.FPDFPage_GetRotation(page));
        }
        finally
        {
            Native.FPDF_ClosePage(page);
        }
    }

    public object ReplaceFormField(string name, FormFieldDefinition field)
    {
        var newName = field.Name.Trim();
        if (newName.Length == 0) throw new PdfEditException(Strings.Field_NameEmpty);
        if (newName != name) newName = newName.Replace('.', '_'); // unverändert bleibt das Feld in seiner Gruppe
        if (!FormFieldDefinition.IsSupported(field.Kind)) throw new ArgumentException("Nicht unterstützte Feldart", nameof(field));
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Field_Encrypted);
            var (rect, quarter) = WidgetPlace(field);
            int count = Native.FPDF_GetPageCount(Doc);
            var named = field with { Name = newName };
            // Beides in einem Schritt: Geht das Anlegen nicht (z. B. Name vergeben), bleibt auch das alte Feld.
            return WithFileState(() => RewriteAndReopen(bytes =>
                PdfFormFieldWriter.Add(PdfFormFieldWriter.Remove(bytes, count, name), count, named, rect, quarter)));
        }
    }

    public object RemoveFormFieldForUndo(string name)
    {
        lock (Pdfium.Sync) return WithFileState(() => RemoveFormField(name));
    }

    public void RestoreFormFields(object state) => RestoreOrThrow(state);

    public void RemoveFormField(string name)
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Field_Encrypted);
            int count = Native.FPDF_GetPageCount(Doc);
            RewriteAndReopen(bytes => PdfFormFieldWriter.Remove(bytes, count, name));
        }
    }

    public IReadOnlySet<string> GetFormFieldNames()
    {
        lock (Pdfium.Sync)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            if (_form == 0) return names;
            for (int p = 0, n = Native.FPDF_GetPageCount(Doc); p < n; p++)
                foreach (var f in GetFormFields(p)) names.Add(f.Name);
            // Auch Feldgruppen („Person“ bei „Person.Name“) belegen einen Namen, haben aber kein Widget.
            if (names.Count > 0 && !IsEncrypted) names.UnionWith(PdfFormFieldWriter.AllNames(PlainBytes()));
            return names;
        }
    }

    public FormFieldDefinition? GetFormFieldAt(int pageIndex, PdfPoint point)
    {
        lock (Pdfium.Sync)
        {
            if (_form == 0) return null;
            var page = AcquirePage(pageIndex, out bool owned);
            try
            {
                var geo = new Geometry(page);
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = n - 1; i >= 0; i--) // oben liegende zuerst
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    try
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) != Native.FPDF_ANNOT_WIDGET) continue;
                        FS_RECTF r;
                        if (Native.FPDFAnnot_GetRect(annot, &r) == 0) continue;
                        var bounds = geo.ToDisplay(r.Left, r.Top, r.Right, r.Bottom);
                        if (point.X < bounds.X0 || point.X > bounds.X1 || point.Y < bounds.Y0 || point.Y > bounds.Y1) continue;
                        var kind = Native.FPDFAnnot_GetFormFieldType(_form, annot) switch
                        {
                            Native.FPDF_FORMFIELD_CHECKBOX => FormFieldKind.CheckBox,
                            Native.FPDF_FORMFIELD_COMBOBOX => FormFieldKind.ComboBox,
                            Native.FPDF_FORMFIELD_TEXTFIELD => FormFieldKind.Text,
                            _ => FormFieldKind.Unknown,
                        };
                        // Nur Felder mit einem einzigen Widget: Entfernen und neu Anlegen gibt sie dann vollständig wieder
                        if (kind == FormFieldKind.Unknown || Native.FPDFAnnot_GetFormControlCount(_form, annot) != 1) return null;
                        int flags = Native.FPDFAnnot_GetFormFieldFlags(_form, annot);
                        var options = new List<string>();
                        if (kind == FormFieldKind.ComboBox)
                            for (int k = 0, c = Native.FPDFAnnot_GetOptionCount(_form, annot); k < c; k++)
                                options.Add(ReadOption(annot, k));
                        var value = kind == FormFieldKind.CheckBox
                            ? (Native.FPDFAnnot_IsChecked(_form, annot) != 0 ? "ja" : "")
                            : ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldValue);
                        return new FormFieldDefinition(ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldName), kind, pageIndex, bounds,
                            Multiline: (flags & FormFlagMultiline) != 0, Required: (flags & FormFlagRequired) != 0,
                            Options: kind == FormFieldKind.ComboBox ? options : null, Value: value);
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                }
                return null;
            }
            finally
            {
                ReturnPage(page, owned);
            }
        }
    }

    private string ReadOption(nint annot, int index)
    {
        int bytes = (int)Native.FPDFAnnot_GetOptionLabel(_form, annot, index, null, new CULong(0)).Value;
        if (bytes <= 2) return "";
        var buf = new char[bytes / 2];
        fixed (char* p = buf) Native.FPDFAnnot_GetOptionLabel(_form, annot, index, p, new CULong((nuint)bytes));
        return new string(buf, 0, buf.Length - 1);
    }

    /// <summary>Aktuellen Stand schreiben, umformen und als private Temp-Datei neu öffnen (Pfad bleibt).</summary>
    private void RewriteAndReopen(Func<byte[], byte[]> change)
    {
        ReleaseFormPage();
        var transform = SaveTransform();
        var temp = WriteTemp(Doc, System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vellura.pdf"), bytes =>
        {
            if (transform is not null) bytes = transform(bytes);
            return ApplyLayerOverrides(change(bytes)); // ausgeblendete Ebenen bleiben ausgeblendet
        });
        var oldBacking = _backingTemp;
        CloseHandles(deleteBackingTemp: false);
        _clearedFields.Clear();
        try
        {
            Reopen(temp);
        }
        catch
        {
            // Zurück zum bisherigen Stand
            Reopen(oldBacking ?? Path);
            TryDelete(temp);
            throw;
        }
        _backingTemp = temp;
        if (oldBacking != null) TryDelete(oldBacking);
    }
}
