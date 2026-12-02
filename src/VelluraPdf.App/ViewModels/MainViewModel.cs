using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public const string AppName = "VelluraPDF";
    private static readonly Size ThumbBox = new(120, 160);

    public DocumentSession<Bitmap> Session { get; }
    public IDialogService? Dialogs { get; set; }
    public IViewport? Viewport { get; set; }
    /// <summary>Von der Ansicht gesetzt: aktuell markierte Miniaturen.</summary>
    public Func<IReadOnlyList<int>>? SelectedPages { get; set; }

    public ObservableCollection<ThumbnailItem> Thumbnails { get; } = [];
    public ObservableCollection<OutlineNode> Outline { get; } = [];
    public ObservableCollection<SearchResultItem> SearchResults { get; } = [];

    [ObservableProperty] private bool _hasDocument;
    [ObservableProperty] private string _windowTitle = AppName;
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isEncrypted;
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private string _undoTip = "Rückgängig (Strg+Z)";
    [ObservableProperty] private string _redoTip = "Wiederholen (Strg+Y)";
    [ObservableProperty] private int _pageCount;
    [ObservableProperty] private int _currentPage; // 0-basiert, von der Ansicht gemeldet
    [ObservableProperty] private string _pageInput = "";
    [ObservableProperty] private double _zoom = 1;
    [ObservableProperty] private FitMode _fitMode = FitMode.Width;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Bereit";
    [ObservableProperty] private string? _warningText;
    [ObservableProperty] private bool _isSidebarOpen = true;
    [ObservableProperty] private int _sidebarTab;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _searchStatus = "";
    [ObservableProperty] private bool _hasOutline;

    public string ZoomText => FitMode switch
    {
        FitMode.Width => "Breite",
        FitMode.Page => "Seite",
        _ => $"{Zoom * 100:0} %",
    };

    public event Action? FocusSearchRequested;

    // Suchzustand
    private readonly Dictionary<int, IReadOnlyList<PdfRect>> _hits = [];
    private readonly List<(int Page, int Index)> _hitOrder = [];
    private int _hitPos = -1;
    private string _lastQuery = "";

    public MainViewModel(DocumentSession<Bitmap> session)
    {
        Session = session;
        session.Opened += OnOpened;
        session.Closed += OnClosed;
        session.PagesChanged += OnPagesChanged;
        session.StateChanged += RefreshState;
        session.BusyChanged += (busy, msg) =>
        {
            IsBusy = busy;
            if (busy) StatusText = msg;
            else if (StatusText.EndsWith('…')) StatusText = "Bereit";
        };
        session.EditFailed += msg => _ = Dialogs?.ShowErrorAsync("Bearbeitung fehlgeschlagen", msg);
        session.Render.Rendered += OnRendered;
        session.Render.RenderFailed += (page, msg) => StatusText = $"Seite {page + 1} konnte nicht dargestellt werden: {msg}";

        var search = session.Search;
        search.PageHits += OnPageHits;
        search.Progress += (done, total) => SearchStatus = $"Suche … {done} / {total} Seiten";
        search.Finished += total => SearchStatus = total == 0 ? $"Keine Treffer für „{_lastQuery}“" : HitStatus();
        search.Failed += msg => SearchStatus = $"Suche fehlgeschlagen: {msg}";
    }

    partial void OnZoomChanged(double value) => OnPropertyChanged(nameof(ZoomText));
    partial void OnFitModeChanged(FitMode value) => OnPropertyChanged(nameof(ZoomText));
    partial void OnCurrentPageChanged(int value) => PageInput = (value + 1).ToString();

    // ================================================================== Datei
    [RelayCommand]
    private async Task Open()
    {
        if (Dialogs is null) return;
        if (await Dialogs.PickOpenFileAsync() is { } path) await OpenFileAsync(path);
    }

    public async Task OpenFileAsync(string path)
    {
        if (!await ConfirmDiscardAsync()) return;
        var result = await Session.OpenAsync(path);
        while (result.Outcome is OpenOutcome.PasswordRequired or OpenOutcome.WrongPassword)
        {
            var pw = Dialogs is null ? null : await Dialogs.AskPasswordAsync(Path.GetFileName(path), result.Outcome == OpenOutcome.WrongPassword);
            if (pw is null) return;
            result = await Session.OpenAsync(path, pw);
        }
        if (result.Outcome == OpenOutcome.Failed && Dialogs is not null)
            await Dialogs.ShowErrorAsync("PDF kann nicht geöffnet werden", result.Error ?? "Unbekannter Fehler.");
    }

    /// <summary>true = fortfahren (gespeichert oder verworfen), false = abgebrochen.</summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!Session.IsDirty || Dialogs is null) return true;
        switch (await Dialogs.AskSaveChangesAsync(Session.DisplayName))
        {
            case SaveChoice.Save:
                return await SaveToAsync(null);
            case SaveChoice.Discard:
                Session.History.Clear();
                return true;
            default:
                return false;
        }
    }

    [RelayCommand]
    private async Task Save() => await SaveToAsync(null);

    [RelayCommand]
    private async Task SaveAs()
    {
        if (!HasDocument || Dialogs is null) return;
        if (await Dialogs.PickSaveFileAsync(Session.DisplayName) is { } path) await SaveToAsync(path);
    }

    private async Task<bool> SaveToAsync(string? path)
    {
        if (!HasDocument) return false;
        var error = await Session.SaveAsync(path);
        if (error is null)
        {
            StatusText = $"Gespeichert: {Session.FilePath}";
            return true;
        }
        if (Dialogs is not null)
            await Dialogs.ShowErrorAsync("Speichern fehlgeschlagen",
                error + "\n\nIhre Änderungen sind weiterhin im Programm vorhanden. Versuchen Sie „Speichern unter …“.");
        return false;
    }

    [RelayCommand]
    private async Task CloseDocument()
    {
        if (HasDocument && await ConfirmDiscardAsync()) Session.Close();
    }

    // ================================================================== Bearbeiten
    [RelayCommand] private Task Undo() => Session.Undo();
    [RelayCommand] private Task Redo() => Session.Redo();

    private IReadOnlyList<int> TargetPages()
    {
        var sel = SelectedPages?.Invoke() ?? [];
        return sel.Count > 1 ? sel : HasDocument ? [CurrentPage] : [];
    }

    [RelayCommand] private Task RotateRight() => Rotate(90);
    [RelayCommand] private Task RotateLeft() => Rotate(-90);

    private Task Rotate(int delta) => TargetPages() is { Count: > 0 } pages ? Session.Execute(new RotatePagesCommand(pages, delta)) : Task.CompletedTask;

    [RelayCommand]
    private async Task DeletePages()
    {
        var pages = TargetPages();
        if (pages.Count == 0) return;
        if (pages.Count >= PageCount)
        {
            if (Dialogs is not null) await Dialogs.ShowErrorAsync("Löschen nicht möglich", "Ein PDF muss mindestens eine Seite behalten.");
            return;
        }
        await Session.Execute(new DeletePagesCommand(pages));
        StatusText = pages.Count == 1 ? "Seite gelöscht – Strg+Z macht das rückgängig" : $"{pages.Count} Seiten gelöscht – Strg+Z macht das rückgängig";
    }

    private int? _keepPageAfterEdit;

    public Task MovePage(int source, int target)
    {
        if (source == target || !CanEdit) return Task.CompletedTask;
        _keepPageAfterEdit = target;
        return Session.Execute(new MovePageCommand(source, target));
    }

    // ================================================================== Ansicht
    [RelayCommand] private void ZoomIn() => Viewport?.SetZoom(Zoom * 1.25);
    [RelayCommand] private void ZoomOut() => Viewport?.SetZoom(Zoom / 1.25);
    [RelayCommand] private void ActualSize() => Viewport?.SetZoom(1);
    [RelayCommand] private void FitWidth() => Viewport?.SetFit(FitMode.Width);
    [RelayCommand] private void FitPage() => Viewport?.SetFit(FitMode.Page);
    [RelayCommand] private void SetZoomPercent(string percent) => Viewport?.SetZoom(double.Parse(percent) / 100);
    [RelayCommand] private void NextPage() => Viewport?.GoToPage(Math.Min(CurrentPage + 1, PageCount - 1));
    [RelayCommand] private void PreviousPage() => Viewport?.GoToPage(Math.Max(CurrentPage - 1, 0));
    [RelayCommand] private void FirstPage() => Viewport?.GoToPage(0);
    [RelayCommand] private void LastPage() => Viewport?.GoToPage(PageCount - 1);
    [RelayCommand] private void ToggleSidebar() => IsSidebarOpen = !IsSidebarOpen;
    [RelayCommand] private void DismissWarning() => WarningText = null;

    [RelayCommand]
    private void CommitPageInput()
    {
        if (int.TryParse(PageInput.Trim(), out var n) && n >= 1 && n <= PageCount) Viewport?.GoToPage(n - 1);
        else PageInput = (CurrentPage + 1).ToString();
    }

    public void GoToPage(int index) => Viewport?.GoToPage(index);

    [RelayCommand]
    private void ToggleTheme()
    {
        var app = Application.Current!;
        app.RequestedThemeVariant = app.ActualThemeVariant == ThemeVariant.Dark ? ThemeVariant.Light : ThemeVariant.Dark;
    }

    // ================================================================== Suche
    [RelayCommand]
    private void Find()
    {
        if (!HasDocument) return;
        IsSidebarOpen = true;
        SidebarTab = 2;
        FocusSearchRequested?.Invoke();
    }

    [RelayCommand]
    private void RunSearch()
    {
        var q = SearchText.Trim();
        if (q.Length > 0 && q == _lastQuery && _hitOrder.Count > 0) { NextHit(); return; }
        StartSearch(q);
    }

    private void StartSearch(string query)
    {
        ResetSearch();
        if (query.Length == 0 || Session.Document is not { } doc) return;
        _lastQuery = query;
        Viewport?.SetHits(_hits);
        Session.Search.Start(doc, query, Session.Pages.Count);
    }

    private void ResetSearch()
    {
        Session.Search.Cancel();
        _hits.Clear();
        _hitOrder.Clear();
        _hitPos = -1;
        _lastQuery = "";
        SearchResults.Clear();
        SearchStatus = "";
        Viewport?.SetHits(_hits);
    }

    private void OnPageHits(int page, IReadOnlyList<PdfRect> rects)
    {
        _hits[page] = rects;
        for (int i = 0; i < rects.Count; i++) _hitOrder.Add((page, i));
        SearchResults.Add(new SearchResultItem(page, rects.Count));
        Viewport?.SetHits(_hits);
        if (_hitPos < 0) { _hitPos = 0; ShowCurrentHit(); }
    }

    [RelayCommand]
    private void NextHit()
    {
        if (_hitOrder.Count == 0)
        {
            if (!Session.Search.IsRunning && SearchText.Trim().Length > 0) StartSearch(SearchText.Trim());
            return;
        }
        _hitPos = (_hitPos + 1) % _hitOrder.Count;
        ShowCurrentHit();
    }

    [RelayCommand]
    private void PreviousHit()
    {
        if (_hitOrder.Count == 0) return;
        _hitPos = (_hitPos - 1 + _hitOrder.Count) % _hitOrder.Count;
        ShowCurrentHit();
    }

    public void ShowResult(SearchResultItem item)
    {
        _hitPos = _hitOrder.FindIndex(h => h.Page == item.Page);
        if (_hitPos >= 0) ShowCurrentHit();
    }

    private void ShowCurrentHit()
    {
        var (page, index) = _hitOrder[_hitPos];
        Viewport?.ShowHit(page, index);
        if (!Session.Search.IsRunning) SearchStatus = HitStatus();
    }

    private string HitStatus() => _hitOrder.Count == 0 ? "" : $"Treffer {Math.Max(_hitPos, 0) + 1} von {_hitOrder.Count}";

    // ================================================================== Sitzungsereignisse
    private void OnOpened()
    {
        ResetSearch();
        WarningText = null;
        BuildThumbnails();
        Outline.Clear();
        foreach (var item in Session.Outline) Outline.Add(ToNode(item));
        HasOutline = Outline.Count > 0;
        SidebarTab = HasOutline ? 1 : 0;
        PageCount = Session.Pages.Count;
        CurrentPage = 0;
        PageInput = "1";
        Viewport?.ResetDocument();
        Viewport?.SetFit(FitMode.Width);
        StatusText = $"{Session.DisplayName} geöffnet";
    }

    private static OutlineNode ToNode(OutlineItem item)
    {
        var node = new OutlineNode(item.Title, item.PageIndex);
        foreach (var child in item.Children) node.Children.Add(ToNode(child));
        return node;
    }

    private void OnClosed()
    {
        ResetSearch();
        Thumbnails.Clear();
        Outline.Clear();
        HasOutline = false;
        PageCount = 0;
        Viewport?.ResetDocument();
        StatusText = "Bereit";
    }

    private void OnPagesChanged()
    {
        ResetSearch();
        BuildThumbnails();
        PageCount = Session.Pages.Count;
        var keep = _keepPageAfterEdit;
        _keepPageAfterEdit = null;
        Viewport?.UpdatePages(keep);
    }

    private void BuildThumbnails()
    {
        Thumbnails.Clear();
        foreach (var p in Session.Pages)
        {
            double s = Math.Min(ThumbBox.Width / p.Width, ThumbBox.Height / p.Height);
            Thumbnails.Add(new ThumbnailItem(p.Index, Math.Round(p.Width * s), Math.Round(p.Height * s)));
        }
    }

    private double ThumbScale(int page)
    {
        var p = Session.Pages[page];
        return Math.Min(ThumbBox.Width / p.Width, ThumbBox.Height / p.Height) * (Viewport?.RenderScaling ?? 1);
    }

    /// <summary>Von der Miniaturliste aufgerufen, sobald ein Element sichtbar wird.</summary>
    public void RequestThumbnail(ThumbnailItem item)
    {
        if (item.Image is null && item.Index < Session.Pages.Count)
            item.Image = Session.Render.Request(item.Index, ThumbScale(item.Index), RenderChannel.Thumbnail);
    }

    private void OnRendered(RenderChannel channel, int page, int revision)
    {
        if (channel != RenderChannel.Thumbnail || revision != Session.Revision || page >= Thumbnails.Count) return;
        Thumbnails[page].Image = Session.Render.GetCached(page, ThumbScale(page));
    }

    private void RefreshState()
    {
        var s = Session;
        HasDocument = s.HasDocument;
        FileName = s.DisplayName;
        IsDirty = s.IsDirty;
        IsEncrypted = s.IsEncrypted;
        CanEdit = s.CanEdit;
        CanUndo = s.CanEdit && s.History.CanUndo;
        CanRedo = s.CanEdit && s.History.CanRedo;
        UndoTip = CanUndo ? $"Rückgängig: {s.History.UndoLabel} (Strg+Z)" : "Rückgängig (Strg+Z)";
        RedoTip = CanRedo ? $"Wiederholen: {s.History.RedoLabel} (Strg+Y)" : "Wiederholen (Strg+Y)";
        WindowTitle = s.HasDocument ? $"{s.DisplayName}{(s.IsDirty ? " •" : "")} – {AppName}" : AppName;
    }
}
