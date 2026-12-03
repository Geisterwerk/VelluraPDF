using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Controls;

/// <summary>Zeichenfeld für die Unterschrift: weiße Fläche mit Unterschriftslinie, Striche per Maus, Stift oder Finger.</summary>
public sealed class SignaturePad : Control
{
    public const double Thickness = 2.5;
    private static readonly IBrush Paper = Brushes.White;
    private static readonly IPen LinePen = new Pen(new SolidColorBrush(Color.FromRgb(200, 200, 208)), 1, new DashStyle([4, 4], 0));
    private static readonly IPen BorderPen = new Pen(new SolidColorBrush(Color.FromRgb(214, 214, 222)), 1);

    private readonly List<List<Point>> _strokes = [];
    private List<Point>? _current;
    private Color _ink = Color.Parse("#1A1A1A");

    public SignaturePad()
    {
        Height = 170;
        Cursor = new Cursor(StandardCursorType.Cross);
        ClipToBounds = true;
    }

    /// <summary>Tintenfarbe; ändert auch bereits Gezeichnetes.</summary>
    public Color Ink
    {
        get => _ink;
        set { _ink = value; InvalidateVisual(); }
    }

    public bool IsEmpty => _strokes.Count == 0;

    /// <summary>Wird nach jedem Strich und beim Leeren ausgelöst.</summary>
    public event Action? Changed;

    public IReadOnlyList<IReadOnlyList<PdfPoint>> Strokes =>
        _strokes.Select(s => (IReadOnlyList<PdfPoint>)s.Select(p => new PdfPoint(p.X, p.Y)).ToArray()).ToArray();

    public void Clear()
    {
        _strokes.Clear();
        _current = null;
        InvalidateVisual();
        Changed?.Invoke();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        _current = [e.GetPosition(this)];
        _strokes.Add(_current);
        e.Pointer.Capture(this);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_current is null) return;
        var p = e.GetPosition(this);
        p = new Point(Math.Clamp(p.X, 0, Bounds.Width), Math.Clamp(p.Y, 0, Bounds.Height));
        var last = _current[^1];
        if (Math.Abs(p.X - last.X) + Math.Abs(p.Y - last.Y) < 0.8) return;
        _current.Add(p);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_current is null) return;
        _current = null;
        e.Pointer.Capture(null);
        Changed?.Invoke();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_current is null) return;
        _current = null;
        Changed?.Invoke();
    }

    public override void Render(DrawingContext ctx)
    {
        var r = new Rect(Bounds.Size);
        ctx.DrawRectangle(Paper, BorderPen, new RoundedRect(r.Deflate(0.5), 8));
        double lineY = Math.Round(r.Height * 0.72) + 0.5;
        ctx.DrawLine(LinePen, new Point(24, lineY), new Point(r.Width - 24, lineY));

        var pen = new Pen(new SolidColorBrush(_ink), Thickness, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (var stroke in _strokes)
        {
            if (stroke.Count == 1)
            {
                ctx.DrawEllipse(pen.Brush, null, stroke[0], Thickness / 2, Thickness / 2);
                continue;
            }
            var g = new StreamGeometry();
            using (var c = g.Open())
            {
                c.BeginFigure(stroke[0], false);
                for (int i = 1; i < stroke.Count; i++) c.LineTo(stroke[i]);
                c.EndFigure(false);
            }
            ctx.DrawGeometry(null, pen, g);
        }
    }
}
