using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Views;

/// <summary>Maus-Interaktion für Anmerkungen: auswählen, verschieben, zeichnen.</summary>
public partial class DocumentView
{
    private enum Gesture { None, Move, Draw, Click, Text }

    private Gesture _gesture;
    private int _gPage;
    private PdfPoint _gStart, _gLast;
    private Annotation? _moving;
    private readonly List<PdfPoint> _ink = [];
    private IReadOnlyList<PdfRect> _textRects = [];
    private int _textRequest;
    private int _selectRequest;

    private void InitAnnotationInput()
    {
        Canvas.PointerPressed += OnCanvasPressed;
        Canvas.PointerMoved += OnCanvasMoved;
        Canvas.PointerReleased += OnCanvasReleased;
        Canvas.PointerCaptureLost += (_, _) => CancelGesture();
        Canvas.PointerExited += (_, _) =>
        {
            if (_vm is { Tool: AnnotationTool.Signature or AnnotationTool.Stamp } && _gesture == Gesture.None) { Canvas.Preview = null; Canvas.InvalidateVisual(); }
            SetLinkTip(null);
        };
        Canvas.DoubleTapped += OnCanvasDoubleTapped;
        // Seitentasten der Maus: Zurück/Vor wie im Browser
        AddHandler(PointerPressedEvent, OnHistoryButton, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        InitFormInput();
    }

    private void OnHistoryButton(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null) return;
        var props = e.GetCurrentPoint(this).Properties;
        var command = props.IsXButton1Pressed ? _vm.GoBackCommand : props.IsXButton2Pressed ? _vm.GoForwardCommand : null;
        if (command is null) return;
        if (command.CanExecute(null)) command.Execute(null);
        e.Handled = true;
    }

    private void OnAnnotationsChanged()
    {
        if (_vm?.SelectedAnnotation is { } s && _vm.FindAnnotation(s.Page, s.Id) is { } a)
            Canvas.Selection = (s.Page, _moving is { } m && m.Id == a.Id ? Offset(a.Bounds, _gLast.X - _gStart.X, _gLast.Y - _gStart.Y) : a.Bounds);
        else Canvas.Selection = null;
        Canvas.SelectionBrush = this.FindResource(ActualThemeVariant, "AccentBrush") as IBrush ?? Brushes.Teal;
        Canvas.InvalidateVisual();
    }

    private void OnTextSelectionChanged()
    {
        Canvas.TextSelection = _vm?.SelectedText is { } t ? (t.Page, t.Span.Rects) : null;
        if (this.FindResource(ActualThemeVariant, "AccentBrush") is ISolidColorBrush accent)
            Canvas.TextSelectionBrush = new SolidColorBrush(accent.Color, 0.35);
        Canvas.InvalidateVisual();
    }

    /// <summary>Strg+C / Strg+A in der Dokumentfläche. true = behandelt.</summary>
    private bool HandleTextKey(Key key)
    {
        if (_vm is not { HasDocument: true, FormFocused: false }) return false;
        switch (key)
        {
            case Key.C when _vm.HasTextSelection:
                _vm.CopyTextCommand.Execute(null);
                return true;
            case Key.A:
                _vm.SelectPageTextCommand.Execute(null);
                return true;
        }
        return false;
    }

    private static readonly Cursor IbeamCursor = new(StandardCursorType.Ibeam), CrossCursor = new(StandardCursorType.Cross);

    /// <summary>Mauszeiger je Werkzeug; im Auswahl-Werkzeug über Text (ohne Anmerkung darüber) ein Textcursor.</summary>
    private void UpdateCursor(Point? pos = null)
    {
        var cursor = _vm?.Tool switch
        {
            AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.StrikeOut => IbeamCursor,
            AnnotationTool.Select when pos is { } p && OverText(p) => IbeamCursor,
            AnnotationTool.Select or null => Cursor.Default,
            _ => CrossCursor,
        };
        if (Canvas.Cursor != cursor) Canvas.Cursor = cursor;
    }

    private bool OverText(Point p)
    {
        if (_vm is null || PageUnder(p) is not { } page) return false;
        var pt = ToPagePoint(page, p);
        return HitTest(page, pt) is null && _vm.IsTextAt(page, pt);
    }

    /// <summary>Im Auswahl-Werkzeug über einem Link (ohne Anmerkung darüber): Hand und Ziel als Tooltip. true = Link.</summary>
    private bool UpdateLinkCursor(Point pos)
    {
        PdfLink? link = null;
        if (_vm is { Tool: AnnotationTool.Select } && PageUnder(pos) is { } page)
        {
            var pt = ToPagePoint(page, pos);
            if (HitTest(page, pt) is null) link = _vm.LinkAt(page, pt);
        }
        SetLinkTip(link is null ? null : MainViewModel.LinkTip(link));
        if (link is null) return false;
        if (Canvas.Cursor != HandCursor) Canvas.Cursor = HandCursor;
        return true;
    }

    private string? _linkTip;

    private void SetLinkTip(string? tip)
    {
        if (tip == _linkTip) return;
        _linkTip = tip;
        ToolTip.SetTip(Canvas, tip);
        if (tip is null) ToolTip.SetIsOpen(Canvas, false);
    }

    /// <summary>Canvas-Punkt → (Seite, Anzeige-Koordinaten in Punkten), auf die Seite begrenzt.</summary>
    private PdfPoint ToPagePoint(int page, Point p)
    {
        var r = Canvas.PageRect(page);
        double s = Canvas.Scale;
        var info = Canvas.Pages[page];
        return new PdfPoint(Math.Clamp((p.X - r.X) / s, 0, info.Width), Math.Clamp((p.Y - r.Y) / s, 0, info.Height));
    }

    private int? PageUnder(Point p)
    {
        return Canvas.PageAt(p);
    }

    private Annotation? HitTest(int page, PdfPoint p)
    {
        if (_vm is null) return null;
        var list = _vm.AnnotationsOf(page);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            var a = list[i];
            if (LineShape.IsLine(a.Kind))
            {
                // Linie/Pfeil: nur nahe am Strich treffen, nicht im ganzen (bei Schrägen großen) Rechteck
                if (LineShape.Distance(a, p) <= a.LineWidth / 2 + 4 / Math.Max(Canvas.Zoom, 0.1)) return a;
                continue;
            }
            var boxes = a.IsTextMarkup && a.Quads is { Count: > 0 } q ? q : [a.Bounds];
            if (boxes.Any(b => p.X >= b.X0 - 3 && p.X <= b.X1 + 3 && p.Y >= b.Y0 - 3 && p.Y <= b.Y1 + 3)) return a;
        }
        return null;
    }

    private void OnCanvasPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_vm is null || !e.GetCurrentPoint(Canvas).Properties.IsLeftButtonPressed) return;
        var pos = e.GetPosition(Canvas);
        SetLinkTip(null);
        if (PageUnder(pos) is not { } page) { _vm.SelectAnnotation(null); return; }
        Scroller.Focus();
        var pt = ToPagePoint(page, pos);
        if (_vm.Tool == AnnotationTool.Select && HitTest(page, pt) is null && TryBeginFormGesture(page, pt, e)) return;
        if (_vm.FormFocused) _ = _vm.FormKillFocusAsync(); // anderes Werkzeug: Feldeingabe abschließen
        _gPage = page;
        _gStart = _gLast = pt;

        switch (_vm.Tool)
        {
            case AnnotationTool.Select:
                var hit = HitTest(page, pt);
                _vm.SelectAnnotation(hit is null ? null : (page, hit.Id));
                _vm.ClearTextSelection();
                if (hit is null)
                {
                    // Neben Anmerkungen: Text auswählen (zum Kopieren)
                    if (e.ClickCount > 1) return;
                    _gesture = Gesture.Text;
                    _selectRequest++;
                    break;
                }
                if (!_vm.CanEdit || !hit.IsEditable || e.ClickCount > 1) return;
                _moving = hit;
                _gesture = Gesture.Move;
                break;
            case AnnotationTool.Note or AnnotationTool.Text:
                if (!_vm.CanEdit) return;
                _gesture = Gesture.Click;
                break;
            default:
                if (!_vm.CanEdit) return;
                _gesture = Gesture.Draw;
                _ink.Clear();
                _ink.Add(pt);
                _textRects = [];
                break;
        }
        e.Pointer.Capture(Canvas);
        e.Handled = true;
        UpdatePreview();
    }

    private void OnCanvasMoved(object? sender, PointerEventArgs e)
    {
        if (ContinueFormGesture(e)) return;
        if (_gesture == Gesture.None && !UpdateFormCursor(e.GetPosition(Canvas)) && !UpdateLinkCursor(e.GetPosition(Canvas)))
            UpdateCursor(e.GetPosition(Canvas));
        UpdateSignatureHover(e.GetPosition(Canvas));
        if (_gesture == Gesture.None || _vm is null) return;
        var pt = SnapLine(ToPagePoint(_gPage, e.GetPosition(Canvas)), e.KeyModifiers);
        if (pt == _gLast) return;
        _gLast = pt;
        if (_vm.Tool == AnnotationTool.Ink && Distance(_ink[^1], pt) >= 1.2 / Math.Max(Canvas.Zoom, 0.1)) _ink.Add(pt);
        if (_gesture == Gesture.Text) { _ = RequestTextSelection(_gPage, _gStart, pt); e.Handled = true; return; }
        if (_vm.Tool is AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.StrikeOut) _ = RequestTextRects();
        UpdatePreview();
        e.Handled = true;
    }

    private async Task RequestTextRects()
    {
        if (_vm is null) return;
        int req = ++_textRequest;
        var rects = await _vm.TextRectsAsync(_gPage, _gStart, _gLast);
        if (req != _textRequest || _gesture != Gesture.Draw) return;
        _textRects = rects;
        UpdatePreview();
    }

    /// <summary>Textauswahl während des Ziehens nachführen; nur die jeweils neueste Anfrage zählt.</summary>
    private async Task RequestTextSelection(int page, PdfPoint from, PdfPoint to)
    {
        if (_vm is null) return;
        int req = ++_selectRequest;
        var span = await _vm.TextAsync(page, from, to);
        if (req != _selectRequest) return;
        _vm.SelectText(page, span);
    }

    private async void OnCanvasReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (EndFormGesture(e)) return;
        if (_gesture == Gesture.None || _vm is null) return;
        if (_gesture == Gesture.Text)
        {
            int tp = _gPage;
            var from = _gStart;
            var to = ToPagePoint(tp, e.GetPosition(Canvas));
            CancelGesture();
            e.Pointer.Capture(null);
            e.Handled = true;
            if (Distance(from, to) < 1.5)
            {
                // einfacher Klick: Link folgen bzw. Auswahl aufheben (Ziehen über einen Link markiert weiterhin Text)
                _selectRequest++;
                _vm.ClearTextSelection();
                if (_vm.LinkAt(tp, from) is { } link) _vm.OpenLink(link);
                return;
            }
            await RequestTextSelection(tp, from, to);
            if (_vm.HasTextSelection) _vm.StatusText = Strings.View_TextSelected;
            return;
        }
        var gesture = _gesture;
        int page = _gPage;
        var start = _gStart;
        var end = SnapLine(ToPagePoint(page, e.GetPosition(Canvas)), e.KeyModifiers);
        var moving = _moving;
        var tool = _vm.Tool;
        var ink = _ink.ToList();
        // Form bleibt sichtbar, bis das neue Seitenbild mit der fertigen Anmerkung gerendert ist (kein Aufblitzen).
        var pending = gesture == Gesture.Move || tool is AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.StrikeOut
            or AnnotationTool.Rectangle or AnnotationTool.Ellipse or AnnotationTool.Line or AnnotationTool.Arrow or AnnotationTool.Ink or AnnotationTool.Signature or AnnotationTool.Stamp ? Canvas.Preview : null;
        int revision = _vm.Session.Revision;
        CancelGesture();
        if (pending is { } pv) Canvas.Pending = (pv.Page, pv.Shape, revision);
        e.Pointer.Capture(null);
        e.Handled = true;
        try
        {
            await FinishGesture(gesture, page, start, end, moving, tool, ink);
        }
        finally
        {
            // Nichts geändert (z. B. kein Text getroffen, abgebrochen): Vorschau sofort entfernen.
            if (Canvas.Pending is { } p && p.Revision == _vm.Session.Revision)
            {
                Canvas.Pending = null;
                Canvas.InvalidateVisual();
            }
        }
    }

    private async Task FinishGesture(Gesture gesture, int page, PdfPoint start, PdfPoint end, Annotation? moving, AnnotationTool tool, List<PdfPoint> ink)
    {
        if (_vm is null) return;

        var bounds = new PdfRect(Math.Min(start.X, end.X), Math.Min(start.Y, end.Y), Math.Max(start.X, end.X), Math.Max(start.Y, end.Y));
        var color = PdfColor.FromHex(_vm.CurrentColor);
        switch (gesture)
        {
            case Gesture.Move when moving is not null:
                await _vm.MoveAnnotation(page, moving, end.X - start.X, end.Y - start.Y);
                break;
            case Gesture.Click when tool == AnnotationTool.Note:
                await _vm.CreateNoteAsync(page, end);
                break;
            case Gesture.Click when tool == AnnotationTool.Text:
                await _vm.InsertTextAsync(page, end);
                break;
            case Gesture.Draw:
                switch (tool)
                {
                    case AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.StrikeOut:
                        var rects = await _vm.TextRectsAsync(page, start, end);
                        if (rects.Count > 0)
                            await _vm.AddAnnotation(page, _vm.Styled(new Annotation(Annotation.NewId(), MainViewModel.KindOf(tool)!.Value, rects[0], color, Quads: rects)));
                        else _vm.StatusText = Strings.View_NoTextHere;
                        break;
                    case AnnotationTool.Rectangle or AnnotationTool.Ellipse when bounds.Width > 3 && bounds.Height > 3:
                        await _vm.AddAnnotation(page, _vm.Styled(new Annotation(Annotation.NewId(), MainViewModel.KindOf(tool)!.Value, bounds, color, LineWidth: _vm.LineWidth)));
                        break;
                    case AnnotationTool.Line or AnnotationTool.Arrow when Distance(start, end) >= LineShape.MinLength:
                        await _vm.AddAnnotation(page, _vm.Styled(LineShape.Create(Annotation.NewId(), MainViewModel.KindOf(tool)!.Value, start, end, color, _vm.LineWidth)));
                        break;
                    case AnnotationTool.Ink when ink.Count > 1:
                        await _vm.AddAnnotation(page, _vm.Styled(new Annotation(Annotation.NewId(), AnnotationKind.Ink, bounds, color, LineWidth: _vm.LineWidth, Strokes: [ink])));
                        break;
                    case AnnotationTool.Image:
                        bool fit = bounds.Width > 10 && bounds.Height > 10;
                        await _vm.InsertImageAsync(page, fit ? bounds : new PdfRect(end.X, end.Y, end.X, end.Y), fit);
                        break;
                    case AnnotationTool.Signature:
                        await _vm.PlaceSignatureAsync(page, SignatureFrame(bounds), end);
                        break;
                    case AnnotationTool.Stamp:
                        await _vm.PlaceStampAsync(page, SignatureFrame(bounds), end);
                        break;
                    case AnnotationTool.Link:
                        if (bounds.Width > 4 && bounds.Height > 4) await _vm.CreateLinkAsync(page, bounds);
                        else if (_vm.LinkAt(page, end) is { Id: not null } link) await _vm.EditLinkAsync(page, link);
                        else _vm.StatusText = Strings.Annot_HintLink;
                        break;
                    case AnnotationTool.FormField:
                        if (bounds.Width > 6 && bounds.Height > 6) await _vm.CreateFormFieldAsync(page, bounds);
                        else await _vm.EditFormFieldAsync(page, end);
                        break;
                    case AnnotationTool.Redact:
                        if (bounds.Width > 2 && bounds.Height > 2) _vm.AddRedaction(page, bounds);
                        else if (!_vm.RemoveRedactionAt(page, end)) _vm.StatusText = Strings.View_RedactDragHint;
                        break;
                    case AnnotationTool.FreeText:
                        bool sized = bounds.Width > 20 && bounds.Height > 10;
                        await _vm.CreateFreeTextAsync(page, sized ? bounds : new PdfRect(end.X, end.Y, end.X, end.Y), sized, Canvas.Pages[page].Width);
                        break;
                }
                break;
        }
    }

    private void OnCanvasDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (_vm is not { Tool: AnnotationTool.Select, FormFocused: false } || PageUnder(e.GetPosition(Canvas)) is not { } page) return;
        if (HitTest(page, ToPagePoint(page, e.GetPosition(Canvas))) is { Kind: AnnotationKind.Note or AnnotationKind.FreeText or AnnotationKind.Stamp } a)
        {
            e.Handled = true;
            _ = _vm.EditAnnotationTextAsync(page, a);
        }
    }

    private void CancelGesture()
    {
        _formGesture = false;
        _gesture = Gesture.None;
        _moving = null;
        _textRequest++;
        Canvas.Preview = null;
        OnAnnotationsChanged();
    }

    private void UpdatePreview()
    {
        if (_vm is null) return;
        var color = PdfColor.FromHex(_vm.CurrentColor);
        var bounds = new PdfRect(Math.Min(_gStart.X, _gLast.X), Math.Min(_gStart.Y, _gLast.Y), Math.Max(_gStart.X, _gLast.X), Math.Max(_gStart.Y, _gLast.Y));
        Canvas.Preview = _gesture switch
        {
            Gesture.Move when _moving is not null => (_gPage, _moving.Offset(_gLast.X - _gStart.X, _gLast.Y - _gStart.Y) is var m && m.Kind is AnnotationKind.Note or AnnotationKind.FreeText or AnnotationKind.Other
                ? m with { Kind = AnnotationKind.Other } : m),
            Gesture.Draw => _vm.Tool switch
            {
                AnnotationTool.Highlight or AnnotationTool.Underline or AnnotationTool.StrikeOut =>
                    (_gPage, _vm.Styled(new Annotation("", MainViewModel.KindOf(_vm.Tool)!.Value, bounds, color, Quads: _textRects))),
                AnnotationTool.Ink => (_gPage, _vm.Styled(new Annotation("", AnnotationKind.Ink, bounds, color, LineWidth: _vm.LineWidth, Strokes: [_ink.ToArray()]))),
                AnnotationTool.Signature when _vm.SignatureAnnotation(_gPage, SignatureFrame(bounds), _gLast) is { } sig => (_gPage, sig),
                AnnotationTool.Stamp when _vm.StampAnnotation(_gPage, SignatureFrame(bounds), _gLast) is { } st => (_gPage, st),
                AnnotationTool.Rectangle => (_gPage, _vm.Styled(new Annotation("", AnnotationKind.Rectangle, bounds, color, LineWidth: _vm.LineWidth))),
                AnnotationTool.Redact => (_gPage, new Annotation("", AnnotationKind.Rectangle, bounds, new PdfColor(229, 57, 53), LineWidth: 1, Opacity: 0.9, Fill: new PdfColor(0, 0, 0))),
                AnnotationTool.Link => (_gPage, new Annotation("", AnnotationKind.Rectangle, bounds, new PdfColor(10, 132, 255), LineWidth: 1, Opacity: 0.9, Fill: new PdfColor(10, 132, 255))),
                AnnotationTool.FormField => (_gPage, new Annotation("", AnnotationKind.Rectangle, bounds, new PdfColor(230, 126, 34), LineWidth: 1, Opacity: 0.9, Fill: new PdfColor(230, 126, 34))),
                AnnotationTool.Ellipse => (_gPage, _vm.Styled(new Annotation("", AnnotationKind.Ellipse, bounds, color, LineWidth: _vm.LineWidth))),
                AnnotationTool.Line or AnnotationTool.Arrow =>
                    (_gPage, _vm.Styled(LineShape.Create("", MainViewModel.KindOf(_vm.Tool)!.Value, _gStart, _gLast, color, _vm.LineWidth))),
                _ => (_gPage, new Annotation("", AnnotationKind.Other, bounds, color)),
            },
            _ => null,
        };
        OnAnnotationsChanged();
    }

    /// <summary>Aufgezogener Rahmen für die Unterschrift – nur, wenn er groß genug ist; sonst Standardgröße am Klickpunkt.</summary>
    private static PdfRect? SignatureFrame(PdfRect bounds) => bounds.Width > 20 && bounds.Height > 8 ? bounds : null;

    /// <summary>Unterschrift bzw. Stempel folgt als Vorschau dem Mauszeiger, solange er noch nicht gesetzt ist.</summary>
    private void UpdateSignatureHover(Point pos)
    {
        if (_vm is not { Tool: AnnotationTool.Signature or AnnotationTool.Stamp } || _gesture != Gesture.None) return;
        Canvas.Preview = PageUnder(pos) is not { } page ? null
            : (_vm.Tool == AnnotationTool.Stamp ? _vm.StampAnnotation(page, null, ToPagePoint(page, pos)) : _vm.SignatureAnnotation(page, null, ToPagePoint(page, pos))) is { } shape
                ? (page, shape) : null;
        Canvas.InvalidateVisual();
    }

    /// <summary>Linie/Pfeil zeichnen: mit Umschalt rastet der Endpunkt in 15°-Schritten ein.</summary>
    private PdfPoint SnapLine(PdfPoint pt, KeyModifiers modifiers) =>
        _gesture == Gesture.Draw && _vm?.Tool is AnnotationTool.Line or AnnotationTool.Arrow && modifiers.HasFlag(KeyModifiers.Shift)
            ? LineShape.Snap(_gStart, pt) : pt;

    private static PdfRect Offset(PdfRect r, double dx, double dy) => new(r.X0 + dx, r.Y0 + dy, r.X1 + dx, r.Y1 + dy);
    private static double Distance(PdfPoint a, PdfPoint b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    /// <summary>Werkzeug-Tastenkürzel ohne Modifikatoren. true = behandelt.</summary>
    public bool HandleAnnotationKey(Key key)
    {
        if (_vm is null || !_vm.HasDocument || _vm.FormFocused) return false; // Buchstaben gehören dann ins Feld
        AnnotationTool? tool = key switch
        {
            Key.V => AnnotationTool.Select,
            Key.H => AnnotationTool.Highlight,
            Key.U => AnnotationTool.Underline,
            Key.S => AnnotationTool.StrikeOut,
            Key.R => AnnotationTool.Rectangle,
            Key.E => AnnotationTool.Ellipse,
            Key.I => AnnotationTool.Line,
            Key.A => AnnotationTool.Arrow,
            Key.P => AnnotationTool.Ink,
            Key.N => AnnotationTool.Note,
            Key.T => AnnotationTool.FreeText,
            Key.B => AnnotationTool.Image,
            Key.F => AnnotationTool.Text,
            Key.X => AnnotationTool.Redact,
            Key.L => AnnotationTool.Link,
            Key.D => AnnotationTool.FormField,
            _ => null,
        };
        if (tool is { } t) { _vm.Tool = t; return true; }
        switch (key)
        {
            case Key.Escape when _gesture != Gesture.None:
                CancelGesture();
                return true;
            case Key.Escape when _vm.HasTextSelection:
                _vm.ClearTextSelection();
                return true;
            case Key.Escape when _vm.Tool != AnnotationTool.Select || _vm.SelectedAnnotation is not null:
                _vm.Tool = AnnotationTool.Select;
                _vm.SelectAnnotation(null);
                return true;
            case Key.Delete or Key.Back when _vm.SelectedAnnotation is not null:
                _vm.DeleteAnnotationCommand.Execute(null);
                return true;
        }
        return false;
    }
}
