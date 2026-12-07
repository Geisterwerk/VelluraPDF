using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace VelluraPdf.App.Views;

/// <summary>
/// Schwebende Navigations- und Zoomleiste: sie soll das Dokument nicht dauerhaft verdecken. Sie erscheint, sobald
/// die Maus in den unteren Bereich der Dokumentfläche kommt oder gezoomt wird, und blendet sich nach kurzer Ruhe
/// oder beim Scrollen wieder aus – außer die Maus steht auf ihr, die Seitenzahl wird gerade eingegeben oder eines
/// ihrer Menüs ist offen. Unter der letzten Seite liegt so viel Freiraum, wie die Leiste hoch ist.
/// </summary>
public partial class DocumentView
{
    /// <summary>Höhe des Bereichs am unteren Rand, in dem die Maus die Leiste einblendet.</summary>
    public const double NavRevealZone = 120;

    private DispatcherTimer? _navTimer;
    private bool _pointerInNavZone;

    /// <summary>Ruhezeit, nach der sich die Leiste ausblendet.</summary>
    public TimeSpan NavBarIdleDelay { get; set; } = TimeSpan.FromSeconds(2.5);

    /// <summary>Ob die Leiste gerade eingeblendet ist.</summary>
    public bool IsNavBarShown { get; private set; } = true;

    private void InitNavBar()
    {
        _navTimer = new DispatcherTimer { Interval = NavBarIdleDelay };
        _navTimer.Tick += (_, _) => HideNavBarIfIdle();
        AddHandler(PointerMovedEvent, OnNavPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        PointerExited += (_, _) => _pointerInNavZone = false;
        NavBar.SizeChanged += (_, e) => Canvas.BottomSpace = e.NewSize.Height + NavBar.Margin.Bottom;
    }

    /// <summary>Der Nutzer scrollt (Mausrad, Tasten): zum Lesen verschwindet die Leiste sofort, wenn die Maus nicht
    /// bei ihr ist. Scrollen durch Zoomen oder Seitensprünge blendet sie dagegen nicht aus.</summary>
    private void HideNavBarForReading()
    {
        if (!_pointerInNavZone && !NavBarPinned) SetNavBar(false);
    }

    private bool NavBarPinned =>
        NavBar.IsPointerOver || NavBar.IsKeyboardFocusWithin
        || ZoomButton.Flyout is { IsOpen: true } || LayoutButton.Flyout is { IsOpen: true };

    private void OnNavPointerMoved(object? sender, PointerEventArgs e)
    {
        _pointerInNavZone = e.GetPosition(this).Y >= Bounds.Height - NavRevealZone;
        if (_pointerInNavZone) ShowNavBar();
    }

    /// <summary>Leiste einblenden; sie bleibt mindestens <see cref="NavBarIdleDelay"/> sichtbar.</summary>
    public void ShowNavBar()
    {
        SetNavBar(true);
        if (_navTimer is null) return;
        _navTimer.Stop();
        _navTimer.Interval = NavBarIdleDelay;
        _navTimer.Start();
    }

    /// <summary>Ruhezeit abgelaufen: Leiste ausblenden, außer Maus, Eingabe oder ein Menü halten sie.
    /// Dann wartet der Zeitgeber weiter.</summary>
    public void HideNavBarIfIdle()
    {
        if (NavBarPinned) return;
        _navTimer?.Stop();
        SetNavBar(false);
    }

    private void SetNavBar(bool show)
    {
        IsNavBarShown = show;
        NavBar.Opacity = show ? 1 : 0;
        // Ausgeblendet gehen Klicks an das Dokument darunter.
        NavBar.IsHitTestVisible = show;
    }
}
