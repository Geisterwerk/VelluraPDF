using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;

namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Formulare (fpdf_formfill.h): PDFium übernimmt Darstellung und Bedienung der Felder, wir reichen nur
/// Maus und Tastatur weiter. Die Seite mit dem bearbeiteten Feld bleibt geöffnet, solange sie aktiv ist,
/// damit Fokus, Schreibmarke und Markierung erhalten bleiben. Jede strukturelle Änderung schließt sie vorher.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    private const int FormFlagReadOnly = 1;
    private const byte HighlightAlpha = 70;
    private const uint HighlightColor = 0xFF8C7A; // COLORREF 0xBBGGRR (= #7A8CFF), mit HighlightAlpha überlagert

    private nint _form;
    private FormFillInfoWithContext* _formInfo;
    private GCHandle _formSelf;
    private nint _formPage;
    private int _formPageIndex = -1;
    // Während eines Ereignisses von PDFium gemeldet
    private bool _formChanged, _formInvalidated;

    public bool HasForm
    {
        get { lock (Pdfium.Sync) return _form != 0; }
    }

    /// <summary>Formularumgebung anlegen (nach jedem Laden des Dokuments).</summary>
    private void InitForm()
    {
        if (Native.FPDF_GetFormType(Doc) == Native.FORMTYPE_NONE) return;
        if (!_formSelf.IsAllocated) _formSelf = GCHandle.Alloc(this, GCHandleType.Weak);
        if (_formInfo == null)
        {
            _formInfo = (FormFillInfoWithContext*)NativeMemory.AllocZeroed((nuint)sizeof(FormFillInfoWithContext));
            _formInfo->Base.Version = 1;
            _formInfo->Base.FFI_Invalidate = &OnInvalidate;
            _formInfo->Base.FFI_OnChange = &OnChange;
            _formInfo->Handle = GCHandle.ToIntPtr(_formSelf);
        }
        _form = Native.FPDFDOC_InitFormFillEnvironment(Doc, &_formInfo->Base);
        if (_form == 0) return;
        Native.FPDF_SetFormFieldHighlightColor(_form, Native.FPDF_FORMFIELD_UNKNOWN, new CULong(HighlightColor));
        Native.FPDF_SetFormFieldHighlightAlpha(_form, HighlightAlpha);
    }

    /// <summary>Formularumgebung beenden (vor dem Schließen des Dokuments).</summary>
    private void ExitForm()
    {
        if (_form == 0) return;
        ReleaseFormPage();
        Native.FPDFDOC_ExitFormFillEnvironment(_form);
        _form = 0;
    }

    private void FreeFormInfo()
    {
        if (_formInfo != null) NativeMemory.Free(_formInfo);
        _formInfo = null;
        if (_formSelf.IsAllocated) _formSelf.Free();
    }

    private static PdfiumDocument? From(FPDF_FORMFILLINFO* info) =>
        GCHandle.FromIntPtr(((FormFillInfoWithContext*)info)->Handle).Target as PdfiumDocument;

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnInvalidate(FPDF_FORMFILLINFO* info, nint page, double left, double top, double right, double bottom)
    {
        if (From(info) is { } doc) doc._formInvalidated = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static void OnChange(FPDF_FORMFILLINFO* info)
    {
        if (From(info) is { } doc) doc._formChanged = true;
    }

    /// <summary>
    /// Laufende Eingabe übernehmen und die aktive Formularseite schließen. Vor jeder Änderung an Seiten,
    /// Anmerkungen oder Inhalten aufrufen (PDFium hält sonst veraltete Seitenansichten).
    /// </summary>
    private void ReleaseFormPage()
    {
        if (_form == 0 || _formPage == 0) return;
        Native.FORM_ForceToKillFocus(_form);
        Native.FORM_OnBeforeClosePage(_formPage, _form);
        Native.FPDF_ClosePage(_formPage);
        _formPage = 0;
        _formPageIndex = -1;
    }

    /// <summary>Seite für die Darstellung leihen: die aktive Formularseite oder eine frisch geladene.</summary>
    private nint AcquirePage(int index, out bool owned)
    {
        if (_formPage != 0 && index == _formPageIndex)
        {
            owned = false;
            return _formPage;
        }
        owned = true;
        var page = LoadPage(index);
        if (_form != 0) Native.FORM_OnAfterLoadPage(page, _form);
        return page;
    }

    private void ReturnPage(nint page, bool owned)
    {
        if (!owned) return;
        if (_form != 0) Native.FORM_OnBeforeClosePage(page, _form);
        Native.FPDF_ClosePage(page);
    }

    /// <summary>Formularfelder über die normale Seitendarstellung zeichnen, auf Wunsch ohne die farbige Hervorhebung.</summary>
    private void DrawForm(nint bitmap, nint page, int x, int y, int width, int height, bool highlight = true)
    {
        if (_form == 0) return;
        if (!highlight) Native.FPDF_SetFormFieldHighlightAlpha(_form, 0);
        try { Native.FPDF_FFLDraw(_form, bitmap, page, x, y, width, height, 0, Native.FPDF_ANNOT); }
        finally { if (!highlight) Native.FPDF_SetFormFieldHighlightAlpha(_form, HighlightAlpha); }
    }

    /// <summary>Seite für ein Ereignis aktivieren (bleibt bis zum Wechsel geöffnet).</summary>
    private nint ActivateFormPage(int index, List<int> repaint)
    {
        if (_formPageIndex == index) return _formPage;
        if (_formPage != 0)
        {
            repaint.Add(_formPageIndex); // Fokusrahmen/Schreibmarke dort entfernen
            ReleaseFormPage();
        }
        _formPage = LoadPage(index);
        _formPageIndex = index;
        Native.FORM_OnAfterLoadPage(_formPage, _form);
        return _formPage;
    }

    private int? FocusedPage()
    {
        int pageIndex = -1;
        nint annot = 0;
        if (Native.FORM_GetFocusedAnnot(_form, &pageIndex, &annot) == 0 || annot == 0) return null;
        Native.FPDFPage_CloseAnnot(annot);
        return pageIndex >= 0 ? pageIndex : _formPageIndex;
    }

    /// <summary>Ein Formular-Ereignis ausführen und Änderungen/Neuzeichnen einsammeln.</summary>
    private FormResult RunForm(Func<List<int>, bool> action)
    {
        if (_form == 0) return FormResult.None;
        _formChanged = _formInvalidated = false;
        var repaint = new List<int>();
        bool handled = action(repaint);
        if ((_formInvalidated || handled) && _formPageIndex >= 0) repaint.Add(_formPageIndex);
        return new FormResult(handled, _formChanged, FocusedPage(), repaint.Distinct().ToArray());
    }

    public IReadOnlyList<FormField> GetFormFields(int pageIndex)
    {
        lock (Pdfium.Sync)
        {
            if (_form == 0) return [];
            var page = AcquirePage(pageIndex, out bool owned);
            try
            {
                var geo = new Geometry(page);
                var result = new List<FormField>();
                int n = Native.FPDFPage_GetAnnotCount(page);
                for (int i = 0; i < n; i++)
                {
                    var annot = Native.FPDFPage_GetAnnot(page, i);
                    if (annot == 0) continue;
                    try
                    {
                        if (Native.FPDFAnnot_GetSubtype(annot) != Native.FPDF_ANNOT_WIDGET) continue;
                        if ((Native.FPDFAnnot_GetFlags(annot) & Native.FPDF_ANNOT_FLAG_HIDDEN) != 0) continue;
                        FS_RECTF r;
                        if (Native.FPDFAnnot_GetRect(annot, &r) == 0) continue;
                        var kind = Native.FPDFAnnot_GetFormFieldType(_form, annot) switch
                        {
                            Native.FPDF_FORMFIELD_PUSHBUTTON => FormFieldKind.PushButton,
                            Native.FPDF_FORMFIELD_CHECKBOX => FormFieldKind.CheckBox,
                            Native.FPDF_FORMFIELD_RADIOBUTTON => FormFieldKind.RadioButton,
                            Native.FPDF_FORMFIELD_COMBOBOX => FormFieldKind.ComboBox,
                            Native.FPDF_FORMFIELD_LISTBOX => FormFieldKind.ListBox,
                            Native.FPDF_FORMFIELD_TEXTFIELD => FormFieldKind.Text,
                            Native.FPDF_FORMFIELD_SIGNATURE => FormFieldKind.Signature,
                            _ => FormFieldKind.Unknown,
                        };
                        bool readOnly = (Native.FPDFAnnot_GetFormFieldFlags(_form, annot) & FormFlagReadOnly) != 0;
                        result.Add(new FormField(ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldName), geo.ToDisplay(r.Left, r.Top, r.Right, r.Bottom),
                            kind, readOnly, ReadFormString(annot, &Native.FPDFAnnot_GetFormFieldValue), Native.FPDFAnnot_IsChecked(_form, annot) != 0));
                    }
                    finally
                    {
                        Native.FPDFPage_CloseAnnot(annot);
                    }
                }
                return result;
            }
            finally
            {
                ReturnPage(page, owned);
            }
        }
    }

    private string ReadFormString(nint annot, delegate*<nint, nint, char*, CULong, CULong> getter)
    {
        int bytes = (int)getter(_form, annot, null, new CULong(0)).Value;
        if (bytes <= 2) return "";
        var buf = new char[bytes / 2];
        fixed (char* p = buf) getter(_form, annot, p, new CULong((nuint)bytes));
        return new string(buf, 0, buf.Length - 1);
    }

    public FormResult FormMouse(int pageIndex, FormMouseAction action, PdfPoint point, FormModifiers modifiers)
    {
        lock (Pdfium.Sync)
        {
            return RunForm(repaint =>
            {
                var page = ActivateFormPage(pageIndex, repaint);
                var (x, y) = new Geometry(page).ToPage(point);
                int m = (int)modifiers;
                // PDFium ermittelt das Feld unter dem Zeiger bei der Mausbewegung – ohne sie ignoriert es Klicks.
                if (action != FormMouseAction.Move) Native.FORM_OnMouseMove(_form, page, m, x, y);
                return action switch
                {
                    FormMouseAction.Move => Native.FORM_OnMouseMove(_form, page, m, x, y),
                    FormMouseAction.Down => Native.FORM_OnLButtonDown(_form, page, m, x, y),
                    FormMouseAction.Up => Native.FORM_OnLButtonUp(_form, page, m, x, y),
                    _ => Native.FORM_OnLButtonDoubleClick(_form, page, m, x, y),
                } != 0;
            });
        }
    }

    public FormResult FormKey(int virtualKey, FormModifiers modifiers)
    {
        lock (Pdfium.Sync)
        {
            return RunForm(_ =>
            {
                if (_formPage == 0) return false;
                bool handled = Native.FORM_OnKeyDown(_form, _formPage, virtualKey, (int)modifiers) != 0;
                // Rücktaste und Eingabe kommen bei Windows zusätzlich als Zeichen (WM_CHAR) – PDFium wertet sie nur dort aus.
                if (virtualKey is 0x08 or 0x0D) handled |= Native.FORM_OnChar(_form, _formPage, virtualKey, (int)modifiers) != 0;
                Native.FORM_OnKeyUp(_form, _formPage, virtualKey, (int)modifiers);
                return handled;
            });
        }
    }

    public FormResult FormText(string text)
    {
        lock (Pdfium.Sync)
        {
            return RunForm(_ =>
            {
                if (_formPage == 0) return false;
                bool handled = false;
                // UTF-16-Codeeinheiten einzeln, wie WM_CHAR – PDFium setzt Ersatzpaare selbst zusammen.
                foreach (char c in text) handled |= Native.FORM_OnChar(_form, _formPage, c, 0) != 0;
                return handled;
            });
        }
    }

    public FormResult FormCommand(FormEditCommand command)
    {
        lock (Pdfium.Sync)
        {
            return RunForm(_ =>
            {
                if (_formPage == 0) return false;
                switch (command)
                {
                    case FormEditCommand.SelectAll: return Native.FORM_SelectAllText(_form, _formPage) != 0;
                    case FormEditCommand.Undo: return Native.FORM_Undo(_form, _formPage) != 0;
                    case FormEditCommand.Redo: return Native.FORM_Redo(_form, _formPage) != 0;
                    case FormEditCommand.Cut:
                        fixed (char* empty = "\0") Native.FORM_ReplaceSelection(_form, _formPage, empty);
                        return true;
                    default: return false;
                }
            });
        }
    }

    /// <summary>Text an der Schreibmarke einfügen bzw. die Markierung ersetzen (Einfügen aus der Zwischenablage).</summary>
    public FormResult FormPaste(string text)
    {
        lock (Pdfium.Sync)
        {
            return RunForm(_ =>
            {
                if (_formPage == 0) return false;
                fixed (char* t = text + "\0") Native.FORM_ReplaceSelection(_form, _formPage, t);
                return true;
            });
        }
    }

    public string FormSelectedText()
    {
        lock (Pdfium.Sync)
        {
            if (_form == 0 || _formPage == 0) return "";
            int len = (int)Native.FORM_GetSelectedText(_form, _formPage, null, new CULong(0)).Value;
            if (len <= 2) return "";
            var buf = new byte[len];
            fixed (byte* p = buf) Native.FORM_GetSelectedText(_form, _formPage, p, new CULong((nuint)len));
            return Encoding.Unicode.GetString(buf, 0, len - 2);
        }
    }

    public FormResult FormKillFocus()
    {
        lock (Pdfium.Sync)
        {
            return RunForm(repaint =>
            {
                if (_formPage == 0) return false;
                repaint.Add(_formPageIndex);
                return Native.FORM_ForceToKillFocus(_form) != 0;
            });
        }
    }
}
