using CommunityToolkit.Mvvm.Input;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Zurück/Vor wie im Browser: Sprünge (Links, Lesezeichen, Notizen-Liste, Seitenzahl, erste/letzte Seite) merken die
/// Stelle davor. Zurück (Alt+←, Maustaste „Zurück“) kehrt dorthin zurück, Vor (Alt+→) wieder zum Sprungziel. Ein neuer
/// Sprung verwirft den Vor-Verlauf. Gilt je Tab; Öffnen, Schließen und Seitenumbauten (verschieben, löschen, drehen,
/// einfügen) leeren den Verlauf, weil die gemerkten Stellen dann nicht mehr passen.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Höchstzahl gemerkter Stellen je Richtung.</summary>
    public const int MaxHistory = 50;

    private readonly List<(int Page, double Top)> _back = [], _forward = [];

    public bool CanGoBack => _back.Count > 0;
    public bool CanGoForward => _forward.Count > 0;
    /// <summary>Knöpfe Zurück/Vor in der Navigationsleiste zeigen.</summary>
    public bool HasHistory => CanGoBack || CanGoForward;

    /// <summary>Zu einer Stelle springen und die bisherige für „Zurück“ merken. <paramref name="top"/> null = Seitenanfang.</summary>
    public void JumpTo(int page, double? top = null)
    {
        if (Viewport is not { } view || page < 0 || page >= PageCount) return;
        var here = view.CurrentPosition;
        if (top is { } t) view.GoToPosition(page, t);
        else view.GoToPage(page);
        if (IsSamePlace(here, view.CurrentPosition)) return; // kein echter Sprung (schon dort)
        Push(_back, here);
        _forward.Clear();
        NotifyHistory();
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private void GoBack() => Step(_back, _forward);

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private void GoForward() => Step(_forward, _back);

    private void Step(List<(int Page, double Top)> from, List<(int Page, double Top)> to)
    {
        if (Viewport is not { } view || from.Count == 0) return;
        var target = from[^1];
        from.RemoveAt(from.Count - 1);
        Push(to, view.CurrentPosition);
        view.GoToPosition(Math.Clamp(target.Page, 0, Math.Max(0, PageCount - 1)), target.Top);
        NotifyHistory();
    }

    private static void Push(List<(int Page, double Top)> list, (int Page, double Top) pos)
    {
        if (list.Count > 0 && IsSamePlace(list[^1], pos)) return;
        list.Add(pos);
        if (list.Count > MaxHistory) list.RemoveAt(0);
    }

    /// <summary>Gleiche Seite und höchstens ein paar Punkte versetzt (Rundung beim Scrollen).</summary>
    private static bool IsSamePlace((int Page, double Top) a, (int Page, double Top) b) =>
        a.Page == b.Page && Math.Abs(a.Top - b.Top) < 2;

    private void ClearHistory()
    {
        if (!HasHistory) return;
        _back.Clear();
        _forward.Clear();
        NotifyHistory();
    }

    private void NotifyHistory()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(HasHistory));
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
    }
}
