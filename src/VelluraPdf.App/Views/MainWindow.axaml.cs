using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.App.Views;

public partial class MainWindow : Window
{
    private static readonly DataFormat<string> PageDragFormat = DataFormat.CreateStringApplicationFormat("vellura-page");
    private MainViewModel? _vm;
    private TabsViewModel? _tabs;
    private readonly Dictionary<MainViewModel, DocumentView> _views = [];
    private DialogService? _dialogs;
    private Services.Printing.IPrintService? _printing;
    private bool _closingConfirmed;

    // Seitenumsortierung per Drag-and-Drop
    private Point? _dragStart;
    private PointerPressedEventArgs? _dragPress; // Avalonia 12: Drag&Drop startet aus dem Drück-Ereignis
    private int _dragIndex = -1;
    private ListBoxItem? _dropHighlight;

    /// <summary>
    /// Startgröße: die gewünschte (hoch genug für die einspaltige Werkzeugleiste), auf kleinen oder stark skalierten
    /// Bildschirmen aber höchstens der Arbeitsbereich mit etwas Rand – sonst läge die Titelleiste außerhalb.
    /// </summary>
    public static Size StartSize(Size wanted, Size workArea) =>
        new(Math.Min(wanted.Width, workArea.Width - 32), Math.Min(wanted.Height, workArea.Height - 32));

    public MainWindow()
    {
        InitializeComponent();
        UpdateTitleBar();
        if (Screens.Primary is { } screen) (Width, Height) = StartSize(new Size(Width, Height), screen.WorkingArea.Size.ToSize(screen.Scaling));
        // Zurück aus den Windows-Einstellungen: Stand „Standard-PDF-Programm“ neu lesen
        Activated += (_, _) => { foreach (var tab in _tabs?.Items ?? []) tab.RefreshDefaultApp(); };

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => { SetDropHighlight(false); ClearDropHighlight(); });
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
        // Werkzeug-Kürzel (Buchstaben ohne Modifikator) auch, wenn der Fokus nicht in der Dokumentfläche liegt –
        // aber nie beim Tippen in Textfeldern.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
            if (CurrentView?.HandleAnnotationKey(e.Key) == true) e.Handled = true;
        });
        // Untermenüs „Stempel“ und „Gespeicherte Unterschrift“ im Menü „Kommentieren“: Einträge kommen aus Listen,
        // ihr DataContext ist der Stempel bzw. die Unterschrift – gesetzt wird wie mit der Werkzeugleiste.
        StampMenuItem.AddHandler(MenuItem.ClickEvent, (_, e) =>
        {
            if (e.Source is MenuItem { DataContext: StampPreset preset }) _vm?.UseStampCommand.Execute(preset);
        });
        SignatureMenuItem.AddHandler(MenuItem.ClickEvent, (_, e) =>
        {
            if (e.Source is MenuItem { DataContext: SignatureChoice choice }) _vm?.UseSignatureCommand.Execute(choice);
        });
        // Die Aktionsleiste nimmt dem Baum unten Platz weg – das ausgewählte Lesezeichen bleibt trotzdem sichtbar.
        BookmarkActions.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty && BookmarkActions.IsVisible)
                Dispatcher.UIThread.Post(() =>
                {
                    if (OutlineTree.SelectedItem is { } item) OutlineTree.TreeContainerFromItem(item)?.BringIntoView();
                }, DispatcherPriority.Background);
        };
        // Tab-Kürzel vor allem anderen (Strg+Tab würde sonst den Fokus weiterreichen).
        AddHandler(KeyDownEvent, OnTabKeyDown, RoutingStrategies.Tunnel);
        InitTabDrag();
        TabList.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            // Mittlere Maustaste schließt den Tab – wie im Browser.
            if (e.InitialPressMouseButton == MouseButton.Middle && ItemFromSource(e.Source)?.DataContext is MainViewModel tab)
            {
                _ = Tabs.CloseAsync(tab);
                e.Handled = true;
            }
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        // Sichtbare Miniaturen selbst mitführen: Nur diese werden gerendert, beim schnellen Scrollen
        // verworfene Aufträge kosten nichts. Erst als sichtbar melden, dann anfordern.
        ThumbList.ContainerPrepared += (_, e) =>
        {
            _realizedThumbs[e.Container] = e.Index;
            PublishVisibleThumbnails();
            if (e.Container.DataContext is ThumbnailItem item) _vm?.RequestThumbnail(item);
        };
        ThumbList.ContainerIndexChanged += (_, e) =>
        {
            _realizedThumbs[e.Container] = e.NewIndex;
            PublishVisibleThumbnails();
        };
        ThumbList.ContainerClearing += (_, e) =>
        {
            _realizedThumbs.Remove(e.Container);
            PublishVisibleThumbnails();
        };
        ThumbList.SelectionChanged += (_, _) =>
        {
            if (ThumbList.Selection.SelectedIndexes.Count == 1 && _syncingThumbs == false)
                _vm?.GoToPage(ThumbList.Selection.SelectedIndex);
        };
        ThumbList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && _vm?.DeletePagesCommand.CanExecute(null) == true)
            {
                _vm.DeletePagesCommand.Execute(null);
                e.Handled = true;
            }
        };
        ThumbList.AddHandler(PointerPressedEvent, OnThumbPointerPressed, RoutingStrategies.Tunnel);
        ThumbList.AddHandler(PointerMovedEvent, OnThumbPointerMoved, RoutingStrategies.Tunnel);
        ThumbList.AddHandler(PointerReleasedEvent, (_, _) => _dragStart = null, RoutingStrategies.Tunnel);
        ThumbList.AddHandler(DragDrop.DragOverEvent, OnThumbDragOver);
        ThumbList.AddHandler(DragDrop.DropEvent, OnThumbDrop);

        OutlineTree.SelectionChanged += (_, _) =>
        {
            if (OutlineTree.SelectedItem is OutlineNode node) _vm?.OpenBookmark(node);
        };
        // Erneuter Klick auf das schon ausgewählte Lesezeichen springt ebenfalls hin
        OutlineTree.Tapped += (_, e) =>
        {
            if (e.Source is Visual v && v.FindAncestorOfType<TreeViewItem>(includeSelf: true) is { DataContext: OutlineNode node } && node == OutlineTree.SelectedItem)
                _vm?.OpenBookmark(node);
        };
        SearchList.SelectionChanged += (_, _) =>
        {
            if (SearchList.SelectedItem is SearchResultItem item) _vm?.ShowResult(item);
        };
        AttachmentList.DoubleTapped += (_, _) => { if (_vm?.SelectedAttachment is { } a) _vm.OpenAttachmentCommand.Execute(a); };
        AnnotationList.SelectionChanged += (_, _) =>
        {
            if (AnnotationList.SelectedItem is AnnotationItem item) _vm?.ShowAnnotation(item);
        };
    }

    /// <summary>
    /// Auf dem Mac liegen die Fensterknöpfe links: dort Platz lassen (im Vollbild blendet macOS sie aus) und die für
    /// Windows und Linux freigehaltene Spalte rechts schließen.
    /// </summary>
    private void UpdateTitleBar()
    {
        if (!Shortcuts.IsMac) return;
        TitleBar.Margin = new Thickness(WindowState == WindowState.FullScreen ? 0 : 66, 0, 0, 0);
        TitleBar.ColumnDefinitions[4].Width = new GridLength(0);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == WindowStateProperty && TitleBar is not null) UpdateTitleBar();
    }

    // ================================================================== Tabs
    /// <summary>Die Tabs dieses Fensters. Der DataContext des Fensters ist immer der aktuelle Tab.</summary>
    public TabsViewModel Tabs
    {
        get => _tabs ?? AttachTabs(new TabsViewModel(CreateTab));
        set => AttachTabs(value);
    }

    /// <summary>Dokumentansicht des aktuellen Tabs.</summary>
    public DocumentView? CurrentView => _vm is not null && _views.TryGetValue(_vm, out var v) ? v : null;

    private MainViewModel CreateTab() =>
        new(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Recent = _tabs?.Items.FirstOrDefault()?.Recent, Colors = _tabs?.Items.FirstOrDefault()?.Colors, Signatures = _tabs?.Items.FirstOrDefault()?.Signatures, DefaultApp = _tabs?.Items.FirstOrDefault()?.DefaultApp };

    private TabsViewModel AttachTabs(TabsViewModel tabs)
    {
        if (_tabs == tabs) return tabs;
        if (_tabs is not null) throw new InvalidOperationException("Die Tabs eines Fensters lassen sich nicht austauschen.");
        _tabs = tabs;
        TabStrip.DataContext = tabs;
        foreach (var tab in tabs.Items) Wire(tab);
        tabs.Items.CollectionChanged += (_, e) =>
        {
            // Verschieben meldet den Tab in NewItems und OldItems – die Ansicht muss bleiben.
            if (e.Action == NotifyCollectionChangedAction.Move) return;
            foreach (var tab in e.NewItems?.OfType<MainViewModel>() ?? []) Wire(tab);
            foreach (var tab in e.OldItems?.OfType<MainViewModel>() ?? []) Unwire(tab);
            if (e.Action == NotifyCollectionChangedAction.Reset)
                foreach (var gone in _views.Keys.Except(tabs.Items).ToList()) Unwire(gone);
        };
        tabs.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TabsViewModel.Current) && tabs.Current is { } current && current != DataContext)
                DataContext = current;
        };
        if (tabs.Current is { } c && c != DataContext) DataContext = c;
        return tabs;
    }

    /// <summary>Einmal je Tab: Dienste setzen, eigene Dokumentansicht anlegen.</summary>
    private void Wire(MainViewModel tab)
    {
        if (_views.ContainsKey(tab)) return;
        tab.Dialogs ??= _dialogs ??= new DialogService(this);
        tab.Printing ??= _printing ??= Services.Printing.PrintServices.Create(this);
        tab.SelectedPages = () => tab == _vm ? ThumbList.Selection.SelectedIndexes.Order().ToList() : [];
        tab.FocusSearchRequested += () =>
        {
            if (tab == _vm) Dispatcher.UIThread.Post(() => { SearchBox.Focus(); SearchBox.SelectAll(); });
        };
        tab.PropertyChanged += (_, args) =>
        {
            if (tab == _vm && args.PropertyName is nameof(MainViewModel.CurrentPage) or nameof(MainViewModel.PageCount))
                Dispatcher.UIThread.Post(SyncThumbnailSelection);
            if (tab == _vm && args.PropertyName == nameof(MainViewModel.ShowSidebar)) UpdateSidebarColumn();
        };
        var view = new DocumentView { DataContext = tab, IsVisible = tab == _vm };
        _views[tab] = view;
        DocHost.Children.Add(view);
    }

    /// <summary>Zuletzt eingestellte Breite der Seitenleiste (Trenner), gilt für alle Tabs des Fensters.</summary>
    private double _sidebarWidth = 270;

    /// <summary>
    /// Spalte der Seitenleiste an den aktuellen Tab anpassen: Ausgeblendet hat sie die Breite 0 – sonst bliebe links
    /// ein leerer Streifen, weil eine feste Spaltenbreite auch ohne sichtbaren Inhalt Platz belegt.
    /// </summary>
    private void UpdateSidebarColumn()
    {
        var column = ContentGrid.ColumnDefinitions[0];
        if (_vm?.ShowSidebar == true)
            column.Width = new GridLength(_sidebarWidth);
        else
        {
            if (column.Width.Value > 0) _sidebarWidth = column.Width.Value;
            column.Width = new GridLength(0);
        }
    }

    private void Unwire(MainViewModel tab)
    {
        if (!_views.Remove(tab, out var view)) return;
        DocHost.Children.Remove(view);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as MainViewModel;
        if (_vm is null) return;
        var tabs = Tabs;
        if (!tabs.Items.Contains(_vm)) tabs.Add(_vm);
        tabs.Current = _vm;
        foreach (var (tab, view) in _views) view.IsVisible = tab == _vm;
        UpdateSidebarColumn();
        _vm.RefreshRecent(); // die Liste teilen sich alle Tabs
        Dispatcher.UIThread.Post(SyncThumbnailSelection);
        if (_vm.HasDocument) Dispatcher.UIThread.Post(() => CurrentView?.FocusDocument());
    }

    private void OnTabKeyDown(object? sender, KeyEventArgs e)
    {
        // Tabs wechseln geht auch auf dem Mac mit Ctrl+Tab: ⌘Tab gehört dem System.
        var mods = e.Key == Key.Tab ? e.KeyModifiers : Shortcuts.Normalize(e.KeyModifiers);
        if (!mods.HasFlag(KeyModifiers.Control) || mods.HasFlag(KeyModifiers.Alt)) return;
        bool shift = mods.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.Tab:
                if (shift) Tabs.PreviousTabCommand.Execute(null);
                else Tabs.NextTabCommand.Execute(null);
                break;
            case Key.T when !shift:
                Tabs.NewTab();
                break;
            case Key.W or Key.F4 when !shift:
                _ = Tabs.CloseAsync(Tabs.Current);
                break;
            case Key.PageUp when shift:
                Tabs.MoveTabLeftCommand.Execute(null);
                break;
            case Key.PageDown when shift:
                Tabs.MoveTabRightCommand.Execute(null);
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    // ================================================================== Tabs ziehen
    private MainViewModel? _tabDrag;
    private Point _tabDragStart;
    private bool _tabDragging;

    /// <summary>Tabs mit der Maus verschieben: Der gezogene Tab tauscht den Platz, sobald der Zeiger die Mitte des Nachbarn überquert.</summary>
    private void InitTabDrag()
    {
        TabList.AddHandler(PointerPressedEvent, (_, e) =>
        {
            _tabDrag = null;
            if (!e.GetCurrentPoint(TabList).Properties.IsLeftButtonPressed) return;
            if ((e.Source as Visual)?.FindAncestorOfType<Button>(includeSelf: true) is not null) return; // Schließen-Knopf
            if (ItemFromSource(e.Source)?.DataContext is not MainViewModel tab) return;
            _tabDrag = tab;
            _tabDragStart = e.GetPosition(TabList);
            _tabDragging = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        TabList.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (_tabDrag is null || !e.GetCurrentPoint(TabList).Properties.IsLeftButtonPressed) return;
            var pos = e.GetPosition(TabList);
            if (!_tabDragging)
            {
                if (Math.Abs(pos.X - _tabDragStart.X) < 6) return;
                _tabDragging = true;
                e.Pointer.Capture(TabList);
                TabList.Cursor = new Cursor(StandardCursorType.SizeWestEast);
            }
            int index = Tabs.Items.IndexOf(_tabDrag);
            if (Neighbour(index + 1) is { } right && pos.X > right.Center.X) Tabs.Move(_tabDrag, index + 1);
            else if (Neighbour(index - 1) is { } left && pos.X < left.Center.X) Tabs.Move(_tabDrag, index - 1);
            e.Handled = true;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);

        TabList.AddHandler(PointerReleasedEvent, (_, e) =>
        {
            if (_tabDragging)
            {
                e.Pointer.Capture(null);
                TabList.Cursor = Cursor.Default;
                e.Handled = true;
            }
            _tabDrag = null;
            _tabDragging = false;
        }, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Rechteck des Tabs an Position <paramref name="index"/> in Koordinaten der Tab-Liste.</summary>
    private Rect? Neighbour(int index)
    {
        if (index < 0 || index >= Tabs.Items.Count || TabList.ContainerFromIndex(index) is not { } item) return null;
        return item.TranslatePoint(new Point(0, 0), TabList) is { } p ? new Rect(p, item.Bounds.Size) : null;
    }

    // ================================================================== Miniaturen
    private bool _syncingThumbs;

    private void SyncThumbnailSelection()
    {
        if (_vm is null || ThumbList.Selection.SelectedIndexes.Count > 1) return;
        if (ThumbList.Selection.SelectedIndex == _vm.CurrentPage) return;
        _syncingThumbs = true;
        ThumbList.Selection.Select(_vm.CurrentPage);
        ThumbList.Selection.Clear();
        ThumbList.Selection.Select(_vm.CurrentPage);
        ThumbList.ScrollIntoView(_vm.CurrentPage);
        _syncingThumbs = false;
    }

    private readonly Dictionary<Control, int> _realizedThumbs = [];

    private void PublishVisibleThumbnails() =>
        _vm?.Session.Render.SetVisible(VelluraPdf.Core.RenderChannel.Thumbnail, _realizedThumbs.Values);

    private static ListBoxItem? ItemFromSource(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true);

    private void OnThumbPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(ThumbList).Properties.IsLeftButtonPressed || ItemFromSource(e.Source) is not { } item) return;
        _dragStart = e.GetPosition(ThumbList);
        _dragPress = e;
        _dragIndex = ThumbList.IndexFromContainer(item);
    }

    private async void OnThumbPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || _dragPress is not { } press || _dragIndex < 0 || _vm?.CanEdit != true) return;
        var delta = e.GetPosition(ThumbList) - start;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 8) return;
        _dragStart = null;
        _dragPress = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(PageDragFormat, _dragIndex.ToString()));
        await DragDrop.DoDragDropAsync(press, data, DragDropEffects.Move);
        ClearDropHighlight();
    }

    private (int Target, ListBoxItem? Item) DropTarget(DragEventArgs e)
    {
        if (ItemFromSource(e.Source) is not { } item) return (_vm?.PageCount - 1 ?? 0, null);
        int index = ThumbList.IndexFromContainer(item);
        bool lowerHalf = e.GetPosition(item).Y > item.Bounds.Height / 2;
        return (lowerHalf && index < _dragIndex ? index + 1 : !lowerHalf && index > _dragIndex ? index - 1 : index, item);
    }

    /// <summary>Einfügeposition für abgelegte Dateien: vor oder hinter der Miniatur unter dem Zeiger.</summary>
    private (int At, ListBoxItem? Item, bool After) FileDropTarget(DragEventArgs e)
    {
        if (ItemFromSource(e.Source) is not { } item) return (_vm?.PageCount ?? 0, null, true);
        int index = ThumbList.IndexFromContainer(item);
        bool after = e.GetPosition(item).Y > item.Bounds.Height / 2;
        return (after ? index + 1 : index, item, after);
    }

    private void OnThumbDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(PageDragFormat))
        {
            e.DragEffects = DragDropEffects.Move;
            var (_, item) = DropTarget(e);
            HighlightDrop(item, after: false);
        }
        else if (_vm?.CanEdit == true && PdfFiles(e).Any())
        {
            e.DragEffects = DragDropEffects.Copy;
            var (_, item, after) = FileDropTarget(e);
            HighlightDrop(item, after);
        }
        else return;
        e.Handled = true;
    }

    private async void OnThumbDrop(object? sender, DragEventArgs e)
    {
        if (_vm is null) return;
        if (e.DataTransfer.Contains(PageDragFormat))
        {
            e.Handled = true;
            ClearDropHighlight();
            if (e.DataTransfer.TryGetValue(PageDragFormat) is { } s && int.TryParse(s, out var source))
            {
                var (target, _) = DropTarget(e);
                await _vm.MovePage(source, Math.Clamp(target, 0, _vm.PageCount - 1));
            }
            return;
        }
        var files = PdfFiles(e).ToList();
        if (files.Count == 0 || !_vm.CanEdit) return;
        e.Handled = true;
        ClearDropHighlight();
        SetDropHighlight(false);
        var (at, _, _) = FileDropTarget(e);
        await _vm.InsertFilesAsync(files, at);
    }

    private void HighlightDrop(ListBoxItem? item, bool after)
    {
        var cls = after ? "dropAfter" : "dropTarget";
        if (item == _dropHighlight && item?.Classes.Contains(cls) != false) return;
        ClearDropHighlight();
        _dropHighlight = item;
        _dropHighlight?.Classes.Add(cls);
    }

    private void ClearDropHighlight()
    {
        _dropHighlight?.Classes.Remove("dropTarget");
        _dropHighlight?.Classes.Remove("dropAfter");
        _dropHighlight = null;
    }

    // ================================================================== Dateien ablegen
    private static IEnumerable<string> PdfFiles(DragEventArgs e) =>
        (e.DataTransfer.TryGetFiles() ?? []).Select(f => f.TryGetLocalPath()).OfType<string>()
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || ImagePages.IsImage(p)); // Bilder werden zu Seiten

    private void OnWindowDragOver(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer.Contains(PageDragFormat)) return;
        bool ok = PdfFiles(e).Any();
        e.DragEffects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        SetDropHighlight(ok);
    }

    private async void OnWindowDrop(object? sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        ClearDropHighlight();
        if (_vm is null || e.DataTransfer.Contains(PageDragFormat)) return;
        var files = PdfFiles(e).ToList();
        if (files.Count == 0) return;
        // Auf die Startseite: öffnen (mehrere = zusammenführen). Auf ein offenes Dokument: jede Datei in einem
        // eigenen Tab. Einfügen ins Dokument geht über die Seitenleiste.
        if (_vm.HasDocument) await Tabs.OpenEachAsync(files);
        else await Tabs.OpenAsync(files);
    }

    private void SetDropHighlight(bool on) =>
        DropOutline.Stroke = on ? (IBrush?)this.FindResource(ActualThemeVariant, "AccentBrush") : (IBrush?)this.FindResource(ActualThemeVariant, "DividerBrush");

    // ================================================================== Schließen
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_tabs is null) return;
        foreach (var tab in _tabs.Items) tab.RememberPosition();
        if (_closingConfirmed || !_tabs.Dirty.Any())
        {
            _tabs.SaveSession(); // offene Tabs für den nächsten Start merken
            return;
        }
        e.Cancel = true;
        if (_tabs.Items.Any(t => t.Session.IsSaving)) return;
        foreach (var tab in _tabs.Dirty.ToList())
        {
            _tabs.Current = tab; // zeigen, worum es geht
            // „Nicht speichern“ erst wirksam, wenn das Fenster wirklich schließt: Bricht der Benutzer bei einem
            // späteren Tab ab, behalten die schon beantworteten Tabs ihre Änderungen samt Rückgängig.
            if (!await tab.ConfirmDiscardAsync(keepHistory: true)) return;
        }
        _closingConfirmed = true;
        Close();
    }
}
