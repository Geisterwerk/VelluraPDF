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
    private int _dragIndex = -1;
    private ListBoxItem? _dropHighlight;

    public MainWindow()
    {
        InitializeComponent();

        AddHandler(DragDrop.DragOverEvent, OnWindowDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => SetDropHighlight(false));
        AddHandler(DragDrop.DropEvent, OnWindowDrop);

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
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        _vm = DataContext as MainViewModel;
        if (_vm is null) return;
        _vm.Dialogs = new DialogService(this);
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
        _dragIndex = ThumbList.IndexFromContainer(item);
    }

    private async void OnThumbPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragStart is not { } start || _dragIndex < 0 || _vm?.CanEdit != true) return;
        var delta = e.GetPosition(ThumbList) - start;
        if (Math.Abs(delta.X) + Math.Abs(delta.Y) < 8) return;
        _dragStart = null;
        var data = new DataTransfer();
        data.Add(DataTransferItem.Create(PageDragFormat, _dragIndex.ToString()));
        await DragDrop.DoDragDropAsync(e, data, DragDropEffects.Move);
        ClearDropHighlight();
    }

    private (int Target, ListBoxItem? Item) DropTarget(DragEventArgs e)
    {
        if (ItemFromSource(e.Source) is not { } item) return (_vm?.PageCount - 1 ?? 0, null);
        int index = ThumbList.IndexFromContainer(item);
        bool lowerHalf = e.GetPosition(item).Y > item.Bounds.Height / 2;
        return (lowerHalf && index < _dragIndex ? index + 1 : !lowerHalf && index > _dragIndex ? index - 1 : index, item);
    }

    private void OnThumbDragOver(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(PageDragFormat)) return; // Dateien laufen zum Fenster weiter
        e.DragEffects = DragDropEffects.Move;
        var (_, item) = DropTarget(e);
        if (item != _dropHighlight)
        {
            ClearDropHighlight();
            _dropHighlight = item;
            _dropHighlight?.Classes.Add("dropTarget");
        }
        e.Handled = true;
    }

    private async void OnThumbDrop(object? sender, DragEventArgs e)
    {
        if (!e.DataTransfer.Contains(PageDragFormat) || _vm is null) return;
        e.Handled = true;
        ClearDropHighlight();
        if (e.DataTransfer.TryGetValue(PageDragFormat) is { } s && int.TryParse(s, out var source))
        {
            var (target, _) = DropTarget(e);
            await _vm.MovePage(source, Math.Clamp(target, 0, _vm.PageCount - 1));
        }
    }

    private void ClearDropHighlight()
    {
        _dropHighlight?.Classes.Remove("dropTarget");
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
        if (_vm is null || e.DataTransfer.Contains(PageDragFormat)) return;
        var files = PdfFiles(e).ToList();
        if (files.Count == 0) return;
        await _vm.OpenFileAsync(files[0]);
        if (files.Count > 1) _vm.StatusText = "Nur die erste Datei wurde geöffnet – Zusammenführen folgt in der nächsten Ausbaustufe.";
    }

    private void SetDropHighlight(bool on) =>
        DropOutline.Stroke = on ? (IBrush?)this.FindResource("AccentBrush") : (IBrush?)this.FindResource(ActualThemeVariant, "DividerBrush");

    // ================================================================== Schließen
    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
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
