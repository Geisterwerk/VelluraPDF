using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;

namespace VelluraPdf.App.Views;

public partial class MainWindow : Window
{
    private static readonly DataFormat<string> PageDragFormat = DataFormat.CreateStringApplicationFormat("vellura-page");
    private MainViewModel? _vm;
    private bool _closingConfirmed;

    // Seitenumsortierung per Drag-and-Drop
    private Point? _dragStart;
    private PointerPressedEventArgs? _dragPress; // Avalonia 12: Drag&Drop startet aus dem Drück-Ereignis
    private int _dragIndex = -1;
    private ListBoxItem? _dropHighlight;

    public MainWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => { SetDropHighlight(false); ClearDropHighlight(); });
        AddHandler(DragDrop.DropEvent, OnWindowDrop);
        // Werkzeug-Kürzel (Buchstaben ohne Modifikator) auch, wenn der Fokus nicht in der Dokumentfläche liegt –
        // aber nie beim Tippen in Textfeldern.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Handled || e.KeyModifiers != KeyModifiers.None || e.Source is TextBox) return;
            if (DocView.HandleAnnotationKey(e.Key)) e.Handled = true;
        });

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
            if (OutlineTree.SelectedItem is OutlineNode { PageIndex: >= 0 } node) _vm?.GoToPage(node.PageIndex);
        };
        SearchList.SelectionChanged += (_, _) =>
        {
            if (SearchList.SelectedItem is SearchResultItem item) _vm?.ShowResult(item);
        };
        AnnotationList.SelectionChanged += (_, _) =>
        {
            if (AnnotationList.SelectedItem is AnnotationItem item) _vm?.ShowAnnotation(item);
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as MainViewModel;
        if (_vm is null) return;
        _vm.Dialogs = new DialogService(this);
        _vm.Printing = Services.Printing.PrintServices.Create(this);
        _vm.SelectedPages = () => ThumbList.Selection.SelectedIndexes.Order().ToList();
        _vm.FocusSearchRequested += () => Dispatcher.UIThread.Post(() => { SearchBox.Focus(); SearchBox.SelectAll(); });
        _vm.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName is nameof(MainViewModel.CurrentPage) or nameof(MainViewModel.PageCount))
                Dispatcher.UIThread.Post(SyncThumbnailSelection);
        };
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
            .Where(p => p.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase));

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
        // Ohne Dokument: öffnen (mehrere = zusammenführen). Mit Dokument: hinten anhängen (rückgängig machbar).
        if (_vm.CanEdit) await _vm.InsertFilesAsync(files, _vm.PageCount);
        else await _vm.OpenFilesAsync(files);
    }

    private void SetDropHighlight(bool on) =>
        DropOutline.Stroke = on ? (IBrush?)this.FindResource("AccentBrush") : (IBrush?)this.FindResource(ActualThemeVariant, "DividerBrush");

    // ================================================================== Schließen
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        _vm?.RememberPosition();
        if (_closingConfirmed || _vm is null || (!_vm.Session.IsDirty && !_vm.Session.IsSaving)) return;
        e.Cancel = true;
        if (_vm.Session.IsSaving) return;
        if (await _vm.ConfirmDiscardAsync())
        {
            _closingConfirmed = true;
            Close();
        }
    }
}
