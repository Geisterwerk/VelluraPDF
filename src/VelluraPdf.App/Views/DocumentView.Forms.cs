using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Views;

/// <summary>Formulare: Maus und Tastatur an PDFium weiterreichen, solange ein Feld bedient wird.</summary>
public partial class DocumentView
{
    private static readonly Cursor TextCursor = new(StandardCursorType.Ibeam), HandCursor = new(StandardCursorType.Hand);
    private bool _formGesture;

    private void InitFormInput()
    {
        Scroller.AddHandler(TextInputEvent, OnFormTextInput, RoutingStrategies.Tunnel);
    }

    private static FormModifiers Modifiers(KeyModifiers m) =>
        (m.HasFlag(KeyModifiers.Shift) ? FormModifiers.Shift : 0) |
        (m.HasFlag(KeyModifiers.Control) ? FormModifiers.Control : 0) |
        (m.HasFlag(KeyModifiers.Alt) ? FormModifiers.Alt : 0);

    /// <summary>Mausklick auf ein Feld (oder irgendwohin, solange ein Feld den Fokus hat). true = Formular übernimmt.</summary>
    private bool TryBeginFormGesture(int page, PdfPoint pt, PointerPressedEventArgs e)
    {
        if (_vm is null || !_vm.CanEdit) return false;
        bool onField = _vm.FormFieldAt(page, pt) is { ReadOnly: false };
        if (!onField && !_vm.FormFocused) return false;
        _formGesture = true;
        _gPage = page;
        var action = e.ClickCount == 2 ? FormMouseAction.DoubleClick : FormMouseAction.Down;
        _ = _vm.FormMouseAsync(page, action, pt, Modifiers(e.KeyModifiers));
        _vm.SelectAnnotation(null);
        e.Pointer.Capture(Canvas);
        e.Handled = true;
        return true;
    }

    private bool ContinueFormGesture(PointerEventArgs e)
    {
        if (!_formGesture || _vm is null) return false;
        _ = _vm.FormMouseAsync(_gPage, FormMouseAction.Move, ToPagePoint(_gPage, e.GetPosition(Canvas)), Modifiers(e.KeyModifiers));
        e.Handled = true;
        return true;
    }

    private bool EndFormGesture(PointerReleasedEventArgs e)
    {
        if (!_formGesture || _vm is null) return false;
        _formGesture = false;
        e.Pointer.Capture(null);
        _ = _vm.FormMouseAsync(_gPage, FormMouseAction.Up, ToPagePoint(_gPage, e.GetPosition(Canvas)), Modifiers(e.KeyModifiers));
        e.Handled = true;
        return true;
    }

    /// <summary>Mauszeiger über Feldern: Textcursor bzw. Hand. Liefert false, wenn kein Feld darunter liegt.</summary>
    private bool UpdateFormCursor(Point pos)
    {
        if (_vm is not { Tool: AnnotationTool.Select } || PageUnder(pos) is not { } page) return false;
        if (_vm.FormFieldAt(page, ToPagePoint(page, pos)) is not { ReadOnly: false } field) return false;
        var cursor = field.Kind is FormFieldKind.Text ? TextCursor : HandCursor;
        if (Canvas.Cursor != cursor) Canvas.Cursor = cursor;
        return true;
    }

    private void OnFormTextInput(object? sender, TextInputEventArgs e)
    {
        if (_vm is not { FormFocused: true } || string.IsNullOrEmpty(e.Text) || e.Source is Avalonia.Controls.TextBox) return;
        // Steuerzeichen (z. B. Strg+Buchstabe) kommen über KeyDown.
        var text = new string(e.Text.Where(c => !char.IsControl(c)).ToArray());
        if (text.Length > 0) _ = _vm.FormTextAsync(text);
        e.Handled = true;
    }

    /// <summary>
    /// Tasten für das fokussierte Feld. true = das Feld ist zuständig (keine Kürzel der Ansicht); ob die Taste
    /// als verarbeitet gilt, steht in <see cref="RoutedEventArgs.Handled"/>.
    /// </summary>
    private bool HandleFormKey(KeyEventArgs e)
    {
        if (_vm is not { FormFocused: true } || e.Source is Avalonia.Controls.TextBox) return false;
        e.Handled = true;
        var mods = e.KeyModifiers;
        var command = Shortcuts.Normalize(mods); // auf dem Mac ⌘ statt Strg
        if (command == KeyModifiers.Control || command == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            switch (e.Key)
            {
                case Key.A: _ = _vm.FormCommandAsync(FormEditCommand.SelectAll); return true;
                case Key.C: _ = CopyFormSelectionAsync(cut: false); return true;
                case Key.X: _ = CopyFormSelectionAsync(cut: true); return true;
                case Key.V: _ = PasteIntoFormAsync(); return true;
                case Key.Z when command == KeyModifiers.Control: _ = _vm.FormCommandAsync(FormEditCommand.Undo); return true;
                case Key.Y or Key.Z: _ = _vm.FormCommandAsync(FormEditCommand.Redo); return true;
            }
        }
        if (e.Key == Key.Escape)
        {
            _ = _vm.FormKillFocusAsync();
            return true;
        }
        int vk = e.Key switch
        {
            Key.Back => 0x08, Key.Tab => 0x09, Key.Enter => 0x0D, Key.PageUp => 0x21, Key.PageDown => 0x22,
            Key.End => 0x23, Key.Home => 0x24, Key.Left => 0x25, Key.Up => 0x26, Key.Right => 0x27, Key.Down => 0x28,
            Key.Delete => 0x2E,
            _ => 0,
        };
        if (vk != 0)
        {
            _ = _vm.FormKeyAsync(vk, Modifiers(mods));
            return true;
        }
        // Buchstaben usw. kommen als Texteingabe: nicht als verarbeitet markieren, sonst unterdrückt Windows
        // das Zeichen (WM_CHAR). Strg-/Alt-Kombinationen gehen an die Tastenkürzel des Fensters.
        e.Handled = false;
        return (mods & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta)) == 0;
    }

    private async Task CopyFormSelectionAsync(bool cut)
    {
        if (_vm is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = await _vm.FormSelectedTextAsync();
        if (text.Length == 0) return;
        await clipboard.SetTextAsync(text);
        if (cut) await _vm.FormCommandAsync(FormEditCommand.Cut);
    }

    private async Task PasteIntoFormAsync()
    {
        if (_vm is null || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        var text = await clipboard.TryGetTextAsync();
        if (!string.IsNullOrEmpty(text)) await _vm.FormPasteAsync(text.Replace("\r\n", "\n"));
    }
}
