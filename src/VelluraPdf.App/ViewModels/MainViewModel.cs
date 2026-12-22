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
    public static string NewTabTitle => Strings.Doc_NewTab;
    private static readonly Size ThumbBox = new(120, 160);

    public DocumentSession<Bitmap> Session { get; }
    public IDialogService? Dialogs { get; set; }
    public Services.Printing.IPrintService? Printing { get; set; }
    public IViewport? Viewport { get; set; }
    /// <summary>Von der Ansicht gesetzt: aktuell markierte Miniaturen.</summary>
    public Func<IReadOnlyList<int>>? SelectedPages { get; set; }
    /// <summary>Tableiste des Fensters; ohne (z. B. in Tests) ersetzt Öffnen das aktuelle Dokument.</summary>
    public TabsViewModel? Host
    {
        get => _host;
        set
        {
            _host = value;
            OnPropertyChanged(nameof(CanRestoreSession));
            OnPropertyChanged(nameof(RestoreSessionOnStart));
            NotifyTabsChanged();
        }
    }
    private TabsViewModel? _host;

    /// <summary>Gibt es eine Sitzungsablage (in der App ja, in Tests meist nicht)?</summary>
    public bool CanRestoreSession => _host?.SessionStore is not null;

    /// <summary>Beim Start die zuletzt offenen Tabs wieder öffnen (Schalter im Menü ⋮).</summary>
    public bool RestoreSessionOnStart
    {
        get => _host?.SessionStore?.Enabled ?? false;
        set
        {
            if (_host?.SessionStore is not { } store || store.Enabled == value) return;
            store.Enabled = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Einstellungen der App (gilt für alle Tabs); die App setzt beim Start die gespeicherte Ablage.</summary>
    public static SettingsStore Settings { get; set; } = new();

    /// <summary>Hinweis auf eine neuere Version (gilt für alle Tabs; die App setzt die Abfrage bei GitHub).</summary>
    public static UpdateNotifier Updates { get; } = new();
    /// <summary>Für die Bindung in der Statusleiste.</summary>
    public UpdateNotifier UpdateState => Updates;

    public ObservableCollection<ThumbnailItem> Thumbnails { get; } = [];
    public ObservableCollection<OutlineNode> Outline { get; } = [];
    public ObservableCollection<SearchResultItem> SearchResults { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowRedactionBar))]
    [NotifyPropertyChangedFor(nameof(ShowSidebar))]
    private bool _hasDocument;
    [ObservableProperty] private string _windowTitle = AppName;
    [ObservableProperty] private string _fileName = "";
    [ObservableProperty] private string _tabTitle = NewTabTitle;
    [ObservableProperty] private string _tabTip = NewTabTitle;
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _isEncrypted;
    [ObservableProperty] private bool _canEdit;
    [ObservableProperty] private bool _canUndo;
    [ObservableProperty] private bool _canRedo;
    [ObservableProperty] private string _undoTip = Strings.Doc_UndoTip;
    [ObservableProperty] private string _redoTip = Strings.Doc_RedoTip;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageCountStatus))]
    private int _pageCount;
    [ObservableProperty] private int _currentPage; // 0-basiert, von der Ansicht gemeldet
    [ObservableProperty] private string _pageInput = "";
    [ObservableProperty] private double _zoom = 1;
    [ObservableProperty] private FitMode _fitMode = FitMode.Width;
    /// <summary>Einzelseiten oder Buchansicht (zwei Seiten nebeneinander).</summary>
    [ObservableProperty] private PageLayout _pageLayout = PageLayout.Single;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = Strings.Doc_Ready;
    [ObservableProperty] private string? _warningText;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSidebar))]
    private bool _isSidebarOpen = true;

    /// <summary>Seitenleiste sichtbar: eingeschaltet und ein Dokument offen – auf dem Startbildschirm wäre sie leer.</summary>
    public bool ShowSidebar => IsSidebarOpen && HasDocument;
    [ObservableProperty] private int _sidebarTab;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _searchStatus = "";
    /// <summary>Ergebnis der Suche in den anderen Tabs (leer, wenn nur im eigenen Dokument gesucht wird).</summary>
    [ObservableProperty] private string _otherTabsStatus = "";
    [ObservableProperty] private bool _hasOutline;

    public string ZoomText => FitMode switch
    {
        FitMode.Width => Strings.Doc_ZoomWidth,
        FitMode.Page => Strings.Doc_ZoomPage,
        _ => string.Format(Strings.Doc_ZoomPercent, Zoom * 100),
    };

    public event Action? FocusSearchRequested;

    // Suchzustand
    private readonly Dictionary<int, IReadOnlyList<PdfRect>> _hits = [];
    private readonly List<(int Page, int Index)> _hitOrder = [];
    private int _hitPos = -1;
    private string _lastQuery = "";
    private int _searchGen;          // jede neue Suche macht laufende Suchen in anderen Tabs ungültig
    private bool _grouped;           // Trefferliste nach Tabs gruppiert
    private int _insertAt;           // dort kommen Treffer des eigenen Dokuments hin (vor die der anderen Tabs)
    private SearchResultItem? _ownHeader;
    private int? _jumpPage;          // nach dem Wechsel aus einem anderen Tab: zu dieser Seite springen

    public MainViewModel(DocumentSession<Bitmap> session)
    {
        Session = session;
        session.Opened += OnOpened;
        session.Closed += OnClosed;
        session.PagesChanged += OnPagesChanged;
        session.OutlineChanged += OnOutlineChanged;
        session.Edited += () => { _ = LoadAttachmentsAsync(); _ = LoadPageLabelsAsync(); _ = LoadLayersAsync(); };
        session.ContentRefreshed += OnContentRefreshed;
        session.StateChanged += RefreshState;
        session.BusyChanged += (busy, msg) =>
        {
            IsBusy = busy;
            if (busy) StatusText = msg;
            else if (StatusText.EndsWith('…')) StatusText = Strings.Doc_Ready;
        };
        session.EditFailed += msg => _ = Dialogs?.ShowErrorAsync(Strings.Doc_EditFailed, msg);
        session.Render.Rendered += OnRendered;
        session.Render.RenderFailed += (page, msg) => StatusText = string.Format(Strings.Doc_RenderFailed, page + 1, msg);

        var search = session.Search;
        search.PageHits += OnPageHits;
        search.Progress += (done, total) => SearchStatus = string.Format(Strings.Doc_SearchProgress, done, total);
        search.Finished += OnSearchFinished;
        search.Failed += msg => SearchStatus = string.Format(Strings.Doc_SearchFailed, msg);
    }

    /// <summary>Seitenzahl für die Statusleiste („1 Seite“, „24 Seiten“).</summary>
    public string PageCountStatus => string.Format(PageCount == 1 ? Strings.Main_PageCountOne : Strings.Main_PageCountFormat, PageCount);

    partial void OnZoomChanged(double value) => OnPropertyChanged(nameof(ZoomText));
    partial void OnFitModeChanged(FitMode value) => OnPropertyChanged(nameof(ZoomText));
    partial void OnCurrentPageChanged(int value)
    {
        PageInput = LabelOf(value);
        OnPropertyChanged(nameof(PageCountText));
    }

    // ================================================================== Datei
    public static string MergedName => Strings.Doc_MergedName;

    [RelayCommand]
    private async Task Open()
    {
        if (Dialogs is null) return;
        var files = await Dialogs.PickOpenFilesAsync(Strings.Doc_OpenTitle, allowMultiple: true);
        if (Host is not null) await Host.OpenAsync(files);
        else await OpenFilesAsync(files);
    }

    /// <summary>Eine Datei öffnen oder mehrere zu einem neuen, unbenannten Dokument zusammenführen.</summary>
    public async Task OpenFilesAsync(IReadOnlyList<string> files)
    {
        if (files.Count == 0) return;
        if (ImagePages.IsImage(files[0]))
        {
            // Mit Bildern beginnen: daraus ein neues Dokument, weitere Dateien werden angehängt.
            var images = files.TakeWhile(ImagePages.IsImage).ToList();
            var name = files.Count == 1 ? Path.ChangeExtension(Path.GetFileName(files[0]), ".pdf") : MergedName;
            if (!await OpenImagesAsync(images, name)) return;
            int more = files.Count > images.Count ? await InsertFilesAsync(files.Skip(images.Count), Session.Pages.Count, quiet: true) : 0;
            Session.MarkUntitled(name); // das neue Dokument ist der Ausgangsstand (leert den Verlauf)
            Viewport?.GoToPage(0);
            int total = images.Count + more;
            StatusText = total == 1
                ? string.Format(Strings.Doc_NewFromImage, Path.GetFileName(files[0]))
                : string.Format(Strings.Doc_FilesMerged, total, PageCount);
            return;
        }
        if (files.Count == 1) { await OpenFileAsync(files[0]); return; }
        if (!await OpenFileAsync(files[0])) return;
        int inserted = await InsertFilesAsync(files.Skip(1), Session.Pages.Count, quiet: true);
        if (inserted == 0) return; // nur die erste Datei ist offen – normal weiterarbeiten
        Session.MarkUntitled(MergedName);
        Viewport?.GoToPage(0);
        StatusText = string.Format(Strings.Doc_FilesMerged, inserted + 1, PageCount);
    }

    /// <summary>Wandelt Bilddateien (außer JPEG) in Pixel um; in Tests austauschbar.</summary>
    public static Func<string, VelluraPdf.Engine.RasterImage> DecodeImage { get; set; } = ImageLoader.Load;

    private async Task<bool> OpenImagesAsync(IReadOnlyList<string> images, string name)
    {
        if (!await ConfirmDiscardAsync()) return false;
        RememberPosition();
        var result = await Session.OpenImagesAsync(images, DecodeImage, name);
        if (result.Outcome == OpenOutcome.Failed && Dialogs is not null)
            await Dialogs.ShowErrorAsync(Strings.Doc_ImageOpenFailed, result.Error ?? Strings.Doc_UnknownError);
        return result.Outcome == OpenOutcome.Opened;
    }

    /// <summary>true = Dokument geöffnet.</summary>
    public async Task<bool> OpenFileAsync(string path)
    {
        if (ImagePages.IsImage(path)) { await OpenFilesAsync([path]); return HasDocument && Session.IsUntitled; }
        if (!await ConfirmDiscardAsync()) return false;
        RememberPosition();
        var result = await WithPasswordAsync(path, pw => Session.OpenAsync(path, pw));
        if (result.Outcome == OpenOutcome.Failed && Dialogs is not null)
            await Dialogs.ShowErrorAsync(Strings.Doc_PdfOpenFailed, result.Error ?? Strings.Doc_UnknownError);
        if (result.Outcome == OpenOutcome.Opened) OnFileOpened(Session.FilePath ?? path);
        return result.Outcome == OpenOutcome.Opened;
    }

    /// <summary>Führt <paramref name="attempt"/> aus und fragt bei Bedarf so lange nach dem Passwort, bis es passt oder abgebrochen wird.</summary>
    private async Task<OpenResult> WithPasswordAsync(string path, Func<string?, Task<OpenResult>> attempt)
    {
        var result = await attempt(null);
        while (result.Outcome is OpenOutcome.PasswordRequired or OpenOutcome.WrongPassword)
        {
            var pw = Dialogs is null ? null : await Dialogs.AskPasswordAsync(Path.GetFileName(path), result.Outcome == OpenOutcome.WrongPassword);
            if (pw is null) return new OpenResult(OpenOutcome.PasswordRequired);
            result = await attempt(pw);
        }
        return result;
    }

    // ================================================================== Vergleichen
    [RelayCommand]
    private async Task Compare()
    {
        if (!HasDocument || Dialogs is null) return;
        var files = await Dialogs.PickOpenFilesAsync(string.Format(Strings.Doc_CompareTitle, Session.DisplayName), allowMultiple: false);
        if (files.Count > 0) await CompareWithAsync(files[0]);
    }

    /// <summary>Aktuelles Dokument mit einer Datei vergleichen und das Ergebnis zeigen.</summary>
    public async Task CompareWithAsync(string path)
    {
        if (!HasDocument || Dialogs is null) return;
        await FormKillFocusAsync();
        ComparisonSession? comparison = null;
        var result = await WithPasswordAsync(path, async pw =>
        {
            var (r, c) = await Session.CompareWithAsync(path, pw);
            comparison = c;
            return r;
        });
        if (result.Outcome == OpenOutcome.Failed)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_CompareFailed, result.Error ?? Strings.Doc_UnknownError);
            return;
        }
        if (comparison is null) return;
        using (comparison)
        {
            StatusText = string.Format(Strings.Doc_CompareStatus, comparison.RightName, comparison.Result.Summary);
            await Dialogs.ShowComparisonAsync(comparison);
        }
    }

    // ================================================================== Zusammenführen
    [RelayCommand] private Task AppendPdf() => PickAndInsertAsync(PageCount);
    [RelayCommand] private Task InsertPdfAtStart() => PickAndInsertAsync(0);
    [RelayCommand] private Task InsertPdfAfterCurrent() => PickAndInsertAsync(TargetPages() is { Count: > 0 } p ? p[^1] + 1 : PageCount);

    // ================================================================== Leere Seite
    [RelayCommand] private Task InsertBlankPageAfter() => InsertBlankPageAsync(after: true);
    [RelayCommand] private Task InsertBlankPageBefore() => InsertBlankPageAsync(after: false);

    /// <summary>Leere Seite neben der aktuellen bzw. den ausgewählten Seiten, im Format der Nachbarseite; danach dorthin springen.</summary>
    private async Task InsertBlankPageAsync(bool after)
    {
        if (!CanEdit || TargetPages() is not { Count: > 0 } pages) return;
        int reference = after ? pages[^1] : pages[0];
        int at = after ? reference + 1 : reference;
        var size = Session.Pages[reference];
        _keepPageAfterEdit = at;
        await Session.Execute(new AddBlankPageCommand(at, size.Width, size.Height));
        StatusText = string.Format(Strings.Doc_BlankPageInserted, at + 1);
    }

    private async Task PickAndInsertAsync(int at)
    {
        if (!CanEdit || Dialogs is null) return;
        var files = await Dialogs.PickOpenFilesAsync(Strings.Doc_InsertTitle, allowMultiple: true);
        await InsertFilesAsync(files, at);
    }

    /// <summary>Fügt die Dateien nacheinander ab Position <paramref name="at"/> ein. Liefert die Zahl erfolgreich eingefügter Dateien.</summary>
    public async Task<int> InsertFilesAsync(IEnumerable<string> files, int at, bool quiet = false)
    {
        int count = 0, pagesBefore = PageCount, first = at;
        var errors = new List<string>();
        var list = files.ToList();
        for (int i = 0; i < list.Count;)
        {
            if (!CanEdit) break;
            int before = Session.Pages.Count;
            _keepPageAfterEdit = first;
            // Aufeinanderfolgende Bilder werden zusammen eingefügt (ein Schritt im Verlauf).
            var images = list.Skip(i).TakeWhile(ImagePages.IsImage).ToList();
            var batch = images.Count > 0 ? images : [list[i]];
            var result = images.Count > 0
                ? await Session.InsertImagesAsync(images, at, DecodeImage)
                : await WithPasswordAsync(list[i], pw => Session.InsertFileAsync(list[i], pw, at));
            i += batch.Count;
            if (result.Outcome == OpenOutcome.Opened)
            {
                count += batch.Count;
                at += Session.Pages.Count - before;
            }
            else
            {
                _keepPageAfterEdit = null;
                if (result.Outcome == OpenOutcome.Failed)
                    errors.Add(images.Count > 0 && images.Count > 1 ? result.Error ?? "" : string.Format(Strings.Doc_FileError, Path.GetFileName(batch[0]), result.Error));
            }
        }
        if (errors.Count > 0 && Dialogs is not null)
            await Dialogs.ShowErrorAsync(Strings.Doc_InsertFailed, string.Join("\n\n", errors));
        if (count > 0 && !quiet)
        {
            int added = PageCount - pagesBefore;
            var format = added == 1
                ? count == 1 ? Strings.Doc_InsertedPageFromFile : Strings.Doc_InsertedPageFromFiles
                : count == 1 ? Strings.Doc_InsertedPagesFromFile : Strings.Doc_InsertedPagesFromFiles;
            StatusText = string.Format(format, added, count);
        }
        return count;
    }

    // ================================================================== Extrahieren / Teilen
    [RelayCommand]
    private async Task ExtractPages()
    {
        if (!HasDocument || Dialogs is null) return;
        var sel = SelectedPages?.Invoke() ?? [];
        var ranges = PageRanges.Format(sel.Count > 0 ? sel : [CurrentPage]);
        var baseName = Path.GetFileNameWithoutExtension(Session.DisplayName);
        var folder = Session.FilePath is { } fp ? Path.GetDirectoryName(fp)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var request = await Dialogs.ShowSplitDialogAsync(new SplitDialogOptions(PageCount, ranges, SplitMode.Extract, folder, baseName));
        if (request is null) return;
        await ExportAsync(request);
    }

    /// <summary>Plant und schreibt die Dateien zum Dialogergebnis (öffentlich für Tests).</summary>
    public async Task<bool> ExportAsync(SplitRequest request)
    {
        if (Dialogs is null || !HasDocument) return false;
        IReadOnlyList<SplitPart> parts;
        try
        {
            string? extractPath = null;
            if (request.Mode == SplitMode.Extract)
            {
                PageRanges.ParseFlat(request.Ranges, PageCount); // vor dem Dateidialog prüfen
                extractPath = await Dialogs.PickSaveFileAsync(string.Format(Strings.Doc_ExtractFileName, request.BaseName), Strings.Doc_ExtractPages);
                if (extractPath is null) return false;
            }
            parts = SplitPlanner.Plan(request.Mode, PageCount, request.Ranges, request.EveryN, request.Folder, request.BaseName, extractPath);
        }
        catch (FormatException e)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidPageRange, e.Message);
            return false;
        }

        if (Session.FilePath is { } open && parts.Any(p => string.Equals(Path.GetFullPath(p.Path), open, StringComparison.OrdinalIgnoreCase)))
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, Strings.Doc_CantOverwriteOpen);
            return false;
        }
        if (parts.FirstOrDefault(p => Host?.FindOpen(p.Path, except: this) is not null) is { } elsewhere)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, string.Format(Strings.Doc_OpenInOtherTab, Path.GetFileName(elsewhere.Path)));
            return false;
        }
        // Beim Extrahieren hat der Speichern-Dialog bereits nach dem Überschreiben gefragt.
        if (request.Mode != SplitMode.Extract)
        {
            var existing = parts.Where(p => File.Exists(p.Path)).Select(p => Path.GetFileName(p.Path)).ToList();
            if (existing.Count > 0)
            {
                var list = string.Join("\n", existing.Take(5)) + (existing.Count > 5 ? "\n" + string.Format(Strings.Doc_AndMore, existing.Count - 5) : "");
                if (!await Dialogs.ConfirmAsync(Strings.Doc_ReplaceFilesTitle, string.Format(Strings.Doc_ReplaceFilesText, list), Strings.Doc_Replace)) return false;
            }
        }

        var error = await Session.ExportAsync(parts);
        if (error is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_ExportFailed, error);
            return false;
        }
        StatusText = parts.Count == 1
            ? string.Format(Strings.Doc_Saved, parts[0].Path)
            : string.Format(Strings.Doc_FilesSavedIn, parts.Count, Path.GetDirectoryName(parts[0].Path));
        return true;
    }

    // ================================================================== Zuschneiden
    [RelayCommand]
    private async Task CropPages()
    {
        if (!CanEdit || Dialogs is null || TargetPages() is not { Count: > 0 } pages) return;
        int current = Math.Clamp(CurrentPage, 0, PageCount - 1);
        var size = Session.Pages[current];
        double scale = Math.Min(300 / size.Width, 380 / size.Height) * 2; // doppelte Auflösung für scharfe Vorschau
        var preview = await Session.RenderForExportAsync(current, scale);
        if (preview is null) return;
        bool anyCropped = (await Session.CroppedPagesAsync(Enumerable.Range(0, PageCount))).Count > 0;
        var request = await Dialogs.ShowCropDialogAsync(new CropDialogOptions(
            PageCount, PageRanges.Format(pages), current, size.Width, size.Height, preview, anyCropped));
        if (request is null) return;
        await CropPagesAsync(request);
    }

    /// <summary>Schneidet die Seiten zum Dialogergebnis zu bzw. hebt den Zuschnitt auf (öffentlich für Tests).</summary>
    public async Task<bool> CropPagesAsync(CropRequest request)
    {
        if (!CanEdit || Dialogs is null) return false;
        IReadOnlyList<int> pages;
        try { pages = PageRanges.ParseFlat(request.Ranges, PageCount); }
        catch (FormatException e)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidPageRange, e.Message);
            return false;
        }
        if (request.Margins is { } m)
        {
            if (m.IsEmpty) return false;
            // Vorab prüfen: Ein Fehler im Worker würde den ganzen Verlauf verwerfen.
            var tooSmall = pages.Where(p => !CropPlanner.Fits(m, Session.Pages[p].Width, Session.Pages[p].Height)).ToList();
            if (tooSmall.Count > 0)
            {
                await Dialogs.ShowErrorAsync(Strings.Crop_NotPossible, string.Format(Strings.Crop_PagesTooSmall, PageRanges.Format(tooSmall)));
                return false;
            }
        }
        else
        {
            pages = await Session.CroppedPagesAsync(pages);
            if (pages.Count == 0)
            {
                StatusText = Strings.Crop_NothingToUncrop;
                return false;
            }
        }
        await FormKillFocusAsync();
        await Session.Execute(new CropPagesCommand(pages, request.Margins));
        StatusText = request.Margins is null
            ? string.Format(pages.Count == 1 ? Strings.Crop_UncroppedOne : Strings.Crop_UncroppedMany, pages.Count)
            : string.Format(pages.Count == 1 ? Strings.Crop_CroppedOne : Strings.Crop_CroppedMany, pages.Count);
        return true;
    }

    // ================================================================== Wasserzeichen, Kopf- und Fußzeile
    // Einstellungen vom letzten Mal (für diese Sitzung)
    private static WatermarkSettings? _lastWatermark;
    private static HeaderFooterSettings? _lastHeader;

    [RelayCommand] private Task AddWatermark() => ShowStampDialogAsync(header: false);
    [RelayCommand] private Task AddHeaderFooter() => ShowStampDialogAsync(header: true);

    private async Task ShowStampDialogAsync(bool header)
    {
        if (!CanEdit || Dialogs is null) return;
        var dialogs = Dialogs;
        var sel = SelectedPages?.Invoke() ?? [];
        var ranges = PageRanges.Format(sel.Count > 1 ? sel : Enumerable.Range(0, PageCount));
        int current = Math.Clamp(CurrentPage, 0, PageCount - 1);
        var size = Session.Pages[current];
        var preview = await Session.RenderForExportAsync(current, Math.Min(280 / size.Width, 380 / size.Height) * 2);
        if (preview is null) return;
        var options = new StampDialogOptions(PageCount, ranges, current, size.Width, size.Height, preview, Session.DisplayName);
        var request = header
            ? await dialogs.ShowHeaderFooterDialogAsync(options, _lastHeader)
            : await dialogs.ShowWatermarkDialogAsync(options, _lastWatermark);
        if (request is null) return;
        await AddStampsAsync(request);
    }

    /// <summary>Schreibt Wasserzeichen und/oder Kopf-/Fußzeile auf die gewählten Seiten (öffentlich für Tests).</summary>
    public async Task<bool> AddStampsAsync(StampRequest request)
    {
        if (!CanEdit || Dialogs is null) return false;
        IReadOnlyList<int> pages;
        try { pages = PageRanges.ParseFlat(request.Ranges, PageCount); }
        catch (FormatException e)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidPageRange, e.Message);
            return false;
        }
        var plan = StampPlanner.Plan(pages, Session.Pages, request.Watermark, request.Header, DateTime.Now, Session.DisplayName);
        if (plan.Count == 0) return false;
        // Vorab prüfen: Ein Fehler im Worker würde den ganzen Verlauf verwerfen.
        if (plan.Values.SelectMany(s => s).Select(s => StampPlanner.FirstUnsupported(s.Text)).FirstOrDefault(c => c is not null) is { } bad)
        {
            await Dialogs.ShowErrorAsync(Strings.Stamp_CantAdd, string.Format(Strings.Stamp_UnsupportedChar, bad));
            return false;
        }
        if (request.Watermark is not null) _lastWatermark = request.Watermark;
        if (request.Header is not null) _lastHeader = request.Header;
        await FormKillFocusAsync();
        var label = request.Header is null ? Strings.Stamp_LabelWatermark
            : request.Watermark is null ? Strings.Stamp_LabelHeader : Strings.Stamp_LabelBoth; // beides zugleich nur direkt über AddStampsAsync
        await Session.Execute(new AddTextStampsCommand(plan, label));
        StatusText = string.Format(plan.Count == 1 ? Strings.Stamp_AddedOne : Strings.Stamp_AddedMany, plan.Count);
        return true;
    }

    // ================================================================== Seiten als Bild oder Text exportieren
    [RelayCommand]
    private async Task ExportPagesAs()
    {
        if (!HasDocument || Dialogs is null) return;
        var sel = SelectedPages?.Invoke() ?? [];
        var ranges = PageRanges.Format(sel.Count > 1 ? sel : Enumerable.Range(0, PageCount));
        var baseName = Path.GetFileNameWithoutExtension(Session.DisplayName);
        var folder = Session.FilePath is { } fp ? Path.GetDirectoryName(fp)! : Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var first = Session.Pages[0];
        var request = await Dialogs.ShowExportDialogAsync(new ExportDialogOptions(PageCount, ranges, folder, baseName, first.Width, first.Height));
        if (request is null) return;
        await ExportPagesAsync(request);
    }

    /// <summary>JPEG-Qualität beim Export (1–100).</summary>
    public const int ExportJpegQuality = 90;

    /// <summary>Schreibt die Bilder bzw. die Textdatei zum Dialogergebnis (öffentlich für Tests).</summary>
    public async Task<bool> ExportPagesAsync(ExportRequest request)
    {
        if (Dialogs is null || !HasDocument) return false;
        IReadOnlyList<SplitPart> files;
        try
        {
            files = ExportPlanner.Plan(request.Format, PageCount, request.Ranges, request.Folder, request.BaseName);
        }
        catch (FormatException e)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidPageRange, e.Message);
            return false;
        }
        var existing = request.Format == ExportFormat.Images
            ? ExportPlanner.ExistingImageFiles(request.Folder, request.BaseName).ToList()
            : files.Where(p => File.Exists(p.Path)).Select(p => Path.GetFileName(p.Path)!).ToList();
        if (existing.Count > 0)
        {
            var list = string.Join("\n", existing.Take(5)) + (existing.Count > 5 ? "\n" + string.Format(Strings.Doc_AndMore, existing.Count - 5) : "");
            if (!await Dialogs.ConfirmAsync(Strings.Doc_ReplaceFilesTitle, string.Format(Strings.Doc_ReplaceFilesText, list), Strings.Doc_Replace)) return false;
        }
        await FormKillFocusAsync(); // laufende Feldeingabe übernehmen
        if (request.Format == ExportFormat.Images) return await ExportImagesAsync(files[0].Pages, request);

        try
        {
            if (request.Format == ExportFormat.Text)
            {
                var texts = new List<(int Page, string Text)>();
                foreach (int page in files[0].Pages) texts.Add((page, (await Session.GetPageTextAsync(page)).Text));
                if (texts.All(t => string.IsNullOrWhiteSpace(t.Text)))
                {
                    await Dialogs.ShowErrorAsync(Strings.Export_NoTextTitle, Strings.Export_NoText);
                    return false;
                }
                await File.WriteAllTextAsync(files[0].Path, ExportPlanner.JoinText(texts), new System.Text.UTF8Encoding(false));
            }
            else
            {
                var codec = Services.SkiaImageCodec.Instance;
                for (int k = 0; k < files.Count; k++)
                {
                    int page = files[k].Pages[0];
                    StatusText = string.Format(Strings.Export_Progress, k + 1, files.Count);
                    var image = await Session.RenderForExportAsync(page, request.Dpi / 72.0);
                    if (image is null) return false; // Dokument inzwischen geschlossen
                    var bytes = await Task.Run(() => request.Format == ExportFormat.Png
                        ? codec.EncodePng(image)
                        : codec.EncodeJpeg(image, ExportJpegQuality, grayscale: false));
                    await File.WriteAllBytesAsync(files[k].Path, bytes);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PdfException)
        {
            StatusText = Strings.Doc_Ready;
            await Dialogs.ShowErrorAsync(Strings.Doc_ExportFailed, e.Message);
            return false;
        }
        StatusText = files.Count == 1
            ? string.Format(Strings.Doc_Saved, files[0].Path)
            : string.Format(Strings.Doc_FilesSavedIn, files.Count, Path.GetDirectoryName(files[0].Path));
        return true;
    }

    /// <summary>Eingebettete Bilder der Seiten speichern; dasselbe Bild auf mehreren Seiten nur einmal.</summary>
    private async Task<bool> ExportImagesAsync(IReadOnlyList<int> pages, ExportRequest request)
    {
        var codec = Services.SkiaImageCodec.Instance;
        var seen = new HashSet<string>();
        int written = 0;
        try
        {
            for (int k = 0; k < pages.Count; k++)
            {
                StatusText = string.Format(Strings.Export_ImagesProgress, k + 1, pages.Count);
                int index = 0;
                foreach (var image in await Session.GetEmbeddedImagesAsync(pages[k]))
                {
                    if (!seen.Add(image.Key)) continue;
                    index++;
                    var ext = image.Jpeg is not null ? "jpg" : "png";
                    var path = Path.Combine(request.Folder, ExportPlanner.ImageFileName(request.BaseName, PageCount, pages[k], index, ext));
                    var bytes = image.Jpeg ?? await Task.Run(() => codec.EncodePng(image.Pixels!));
                    await File.WriteAllBytesAsync(path, bytes);
                    written++;
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or PdfException)
        {
            StatusText = Strings.Doc_Ready;
            await Dialogs!.ShowErrorAsync(Strings.Doc_ExportFailed, e.Message);
            return false;
        }
        if (written == 0)
        {
            StatusText = Strings.Doc_Ready;
            await Dialogs!.ShowErrorAsync(Strings.Export_NoImagesTitle, Strings.Export_NoImages);
            return false;
        }
        StatusText = string.Format(written == 1 ? Strings.Export_ImagesSavedOne : Strings.Export_ImagesSavedMany, written, request.Folder);
        return true;
    }

    // ================================================================== Texterkennung (OCR)
    /// <summary>Liefert die Texterkennung (App unter Windows: Windows-OCR); null = Funktion nicht vorhanden.</summary>
    public static Func<ITextRecognizer?>? TextRecognizerFactory { get; set; }
    private static (Func<ITextRecognizer?> Factory, ITextRecognizer Ocr)? _recognizer;   // einmal ermittelt je Quelle

    public bool CanRecognizeText => TextRecognizerFactory is not null;

    [RelayCommand]
    private async Task RecognizeText()
    {
        if (!HasDocument || Dialogs is null || TextRecognizerFactory is null || IsRecognizing) return;
        if (!CanEdit)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_OcrNotPossible, Strings.Doc_NotEditable);
            return;
        }
        if (CurrentRecognizer() is not { } ocr)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_OcrUnavailable, Strings.Doc_OcrUnavailableText);
            return;
        }
        await FormKillFocusAsync();
        var pages = Enumerable.Range(0, PageCount).ToList();
        var intro = string.Format(PageCount == 1 ? Strings.Doc_OcrConfirmOne : Strings.Doc_OcrConfirmMany, ocr.LanguageName, PageCount);
        var duration = PageCount >= 20 ? " " + string.Format(Strings.Doc_OcrDuration, Math.Max(1, PageCount / 60)) : "";
        if (!await Dialogs.ConfirmAsync(Strings.Doc_OcrConfirmTitle,
                intro + duration + "\n\n" + Strings.Doc_OcrMayContainErrors,
                Strings.Doc_OcrConfirmButton))
            return;
        await RecognizeTextAsync(pages, ocr);
    }

    /// <summary>Läuft gerade eine Texterkennung (Knopf „Abbrechen“ in der Statusleiste)?</summary>
    [ObservableProperty] private bool _isRecognizing;
    private CancellationTokenSource? _recognizeCancel;

    [RelayCommand]
    private void CancelRecognition() => _recognizeCancel?.Cancel();

    /// <summary>Text auf den Seiten erkennen (öffentlich für Tests).</summary>
    public async Task<int> RecognizeTextAsync(IReadOnlyList<int> pages, ITextRecognizer ocr)
    {
        using var cancel = new CancellationTokenSource();
        _recognizeCancel = cancel;
        IsRecognizing = true;
        (int Words, int Pages) result;
        try
        {
            result = await Session.RecognizeTextAsync(pages, ocr, cancel: cancel.Token);
        }
        catch (OperationCanceledException)
        {
            StatusText = Strings.Doc_OcrCanceled;
            return 0;
        }
        catch (Exception e)
        {
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Doc_OcrFailed, e.Message);
            return 0;
        }
        finally
        {
            IsRecognizing = false;
            _recognizeCancel = null;
        }
        if (result.Words == 0)
        {
            StatusText = Strings.Doc_OcrNoNewTextStatus;
            if (Dialogs is not null)
                await Dialogs.ShowErrorAsync(Strings.Doc_OcrNoNewTextTitle, Strings.Doc_OcrNoNewTextText);
            return 0;
        }
        var done = result.Words == 1
            ? result.Pages == 1 ? Strings.Doc_OcrDoneWordPage : Strings.Doc_OcrDoneWordPages
            : result.Pages == 1 ? Strings.Doc_OcrDoneWordsPage : Strings.Doc_OcrDoneWordsPages;
        StatusText = string.Format(done, result.Words, result.Pages);
        return result.Words;
    }

    // ================================================================== Seiten pro Blatt
    private static NUpSettings? _lastNUp; // Einstellungen vom letzten Mal (für diese Sitzung)

    [RelayCommand]
    private async Task CreateNUp()
    {
        if (!HasDocument || Dialogs is null) return;
        var dialogs = Dialogs;
        if (IsEncrypted)
        {
            await dialogs.ShowErrorAsync(Strings.NUp_Title, Strings.NUp_Encrypted);
            return;
        }
        var sizes = Session.Pages.Select(p => (p.Width, p.Height)).ToList();
        var request = await dialogs.ShowNUpDialogAsync(new NUpDialogOptions(PageCount, PageCount == 1 ? "1" : $"1-{PageCount}", sizes, _lastNUp));
        if (request is null || !HasDocument) return;
        _lastNUp = request.Settings;
        await CreateNUpAsync(request);
    }

    // ================================================================== Versteckte Daten
    [RelayCommand]
    private async Task Sanitize()
    {
        if (!HasDocument || Dialogs is null) return;
        if (Session.IsSaving) { StatusText = DocumentSession<Bitmap>.SavingInProgress; return; }
        if (IsEncrypted)
        {
            await Dialogs.ShowErrorAsync(Strings.Sanitize_Title, Strings.Sanitize_Encrypted);
            return;
        }
        await FormKillFocusAsync();
        HiddenDataReport? report;
        try { report = await Session.InspectHiddenDataAsync(); }
        catch (PdfException e)
        {
            await Dialogs.ShowErrorAsync(Strings.Sanitize_Title, e.Message);
            return;
        }
        if (report is null || !HasDocument) return;
        var remove = await Dialogs.ShowSanitizeDialogAsync(report);
        if (remove is not { } kinds || !HasDocument) return;
        var name = System.IO.Path.GetFileNameWithoutExtension(Session.DisplayName);
        var path = await Dialogs.PickSaveFileAsync(string.Format(Strings.Sanitize_FileName, name) + ".pdf", Strings.Sanitize_SaveTitle);
        if (path is null || !HasDocument) return;
        await SanitizeAsync(path, kinds);
    }

    /// <summary>Gewählte versteckte Daten entfernen und als <paramref name="path"/> speichern; danach wird diese Datei bearbeitet (öffentlich für Tests).</summary>
    public async Task<bool> SanitizeAsync(string path, HiddenData remove)
    {
        if (!HasDocument || Dialogs is null) return false;
        await FormKillFocusAsync();
        if (!await MayWriteAsync(path)) return false;
        var error = await Session.SaveSanitizedAsync(path, remove);
        FormRepainted?.Invoke();
        if (error is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Sanitize_Title, error);
            return false;
        }
        if (Session.FilePath is { } saved) OnFileSavedAs(saved);
        ResetAnnotations();
        _ = LoadAttachmentsAsync();
        _ = LoadLayersAsync();
        _ = LoadPageLabelsAsync();
        StatusText = string.Format(Strings.Sanitize_Done, System.IO.Path.GetFileName(path));
        return true;
    }

    // ================================================================== Passwortschutz
    [RelayCommand]
    private async Task Protect()
    {
        if (!HasDocument || Dialogs is null) return;
        var dialogs = Dialogs;
        if (Session.IsSaving) { StatusText = DocumentSession<Bitmap>.SavingInProgress; return; }
        var (fullAccess, permissions) = await Session.GetProtectionAsync();
        // Einschränkungen des Erstellers nur mit seinem Berechtigungspasswort ändern
        for (bool wrong = false; !fullAccess; wrong = true)
        {
            if (await dialogs.AskOwnerPasswordAsync(Session.DisplayName, wrong) is not { } owner || !HasDocument) return;
            fullAccess = await Session.UnlockAsync(owner);
        }
        var request = await dialogs.ShowProtectDialogAsync(new ProtectDialogOptions(Session.DisplayName, IsEncrypted, permissions));
        if (request is null || !HasDocument) return;
        await ProtectAsync(request.Protection);
    }

    /// <summary>
    /// Schutz festlegen (<paramref name="protection"/> null = entfernen) und dabei speichern – in die geöffnete Datei,
    /// bei einem neuen Dokument an einen gewählten Ort (öffentlich für Tests).
    /// </summary>
    public async Task<bool> ProtectAsync(PdfProtection? protection)
    {
        if (!HasDocument || Dialogs is null) return false;
        bool untitled = Session.FilePath is null;
        var path = Session.FilePath ?? await Dialogs.PickSaveFileAsync(Session.DisplayName);
        if (path is null || !HasDocument) return false;
        await FormKillFocusAsync();
        if (!await MayWriteAsync(path)) return false;
        var error = await Session.SaveProtectedAsync(path, protection);
        FormRepainted?.Invoke();
        if (error is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Protect_Failed, error);
            return false;
        }
        if (untitled && Session.FilePath is { } saved) OnFileSavedAs(saved);
        StatusText = protection is null ? Strings.Protect_Removed
            : string.IsNullOrEmpty(protection.OpenPassword) ? Strings.Protect_DoneRestricted : Strings.Protect_Done;
        return true;
    }

    /// <summary>Neues PDF mit mehreren Seiten pro Blatt (oder als Broschüre) speichern und öffnen (öffentlich für Tests).</summary>
    public async Task<bool> CreateNUpAsync(NUpRequest request)
    {
        if (!HasDocument || Dialogs is null) return false;
        int[] pages;
        try { pages = PageRanges.ParseFlat(request.Ranges, PageCount); }
        catch (FormatException e)
        {
            await Dialogs.ShowErrorAsync(Strings.NUp_Title, e.Message);
            return false;
        }
        if (pages.Length == 0) return false;

        var s = request.Settings;
        var baseName = Path.GetFileNameWithoutExtension(Session.DisplayName);
        var suggested = s.Booklet ? string.Format(Strings.NUp_BookletFileName, baseName) : string.Format(Strings.NUp_FileName, baseName, s.PerSheet);
        var path = await Dialogs.PickSaveFileAsync(suggested, Strings.NUp_Title);
        if (path is null) return false;
        path = Path.GetFullPath(path);
        if (Session.FilePath is { } open && string.Equals(Path.GetFullPath(open), path, StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, Strings.Doc_CantOverwriteOpen);
            return false;
        }
        if (Host?.FindOpen(path) is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, string.Format(Strings.Doc_OpenInOtherTab, Path.GetFileName(path)));
            return false;
        }

        StatusText = Strings.NUp_Progress;
        await FormKillFocusAsync();
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".vellura-{Guid.NewGuid():N}.pdf.tmp");
        int sheets;
        try
        {
            using var copy = await Session.CreatePrintCopyAsync();
            var plan = await Task.Run(() =>
            {
                var sizes = Enumerable.Range(0, copy.PageCount).Select(copy.PageSize).ToList();
                var p = SheetPlanner.Plan(sizes, pages, s);
                copy.SaveSheets(temp, p);
                return p;
            });
            sheets = plan.Sheets.Count;
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e)
        {
            try { File.Delete(temp); } catch { /* bestmöglich: keine versteckte Temp-Datei zurücklassen */ }
            StatusText = "";
            await Dialogs.ShowErrorAsync(Strings.Doc_SaveFailed, string.Format(Strings.Doc_SaveFailedFile, Path.GetFileName(path), e.Message));
            return false;
        }
        StatusText = string.Format(s.Booklet ? Strings.NUp_SavedBooklet : sheets == 1 ? Strings.NUp_SavedOne : Strings.NUp_SavedMany,
                                   Path.GetFileName(path), s.Booklet ? sheets / 2 : sheets);
        if (Host is { } host) await host.OpenAsync([path]);
        return true;
    }

    // ================================================================== Komprimieren
    /// <summary>Bild-Codec für das Komprimieren (Tests können einen eigenen setzen).</summary>
    public static IImageCodec ImageCodec { get; set; } = SkiaImageCodec.Instance;

    [RelayCommand]
    private async Task Compress()
    {
        if (!HasDocument || Dialogs is null) return;
        if (IsEncrypted)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_CompressNotPossible, Strings.Doc_CompressEncrypted);
            return;
        }
        var preset = await Dialogs.AskCompressionAsync(Session.DisplayName);
        if (preset is null) return;
        await CompressAsync(preset.Options);
    }

    /// <summary>Komprimierte Kopie erzeugen, Größen zeigen, unter neuem Namen speichern und öffnen (öffentlich für Tests).</summary>
    public async Task<bool> CompressAsync(CompressionOptions options)
    {
        if (!HasDocument || Dialogs is null) return false;
        await FormKillFocusAsync();
        CompressionResult result;
        try
        {
            result = await Session.CompressAsync(options, ImageCodec);
        }
        catch (Exception e)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_CompressFailed, e.Message);
            return false;
        }

        // Vergleich mit der Datei auf der Platte (falls vorhanden und unverändert), sonst mit dem ungepackten Stand
        long before = Session.FilePath is { } fp && File.Exists(fp) && !Session.IsDirty ? new FileInfo(fp).Length : result.UncompressedSize;
        long after = result.Data.Length;
        if (after >= before * 0.98)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_NoReductionTitle,
                string.Format(Strings.Doc_NoReductionText, Session.DisplayName, FormatSize(before)));
            StatusText = Strings.Doc_NoReductionStatus;
            return false;
        }
        int percent = (int)Math.Round(100.0 * (before - after) / before);
        var details = result.ImagesReduced switch { 0 => "", 1 => "\n" + Strings.Doc_ImagesReducedOne, var n => "\n" + string.Format(Strings.Doc_ImagesReducedMany, n) };
        if (!await Dialogs.ConfirmAsync(Strings.Doc_CompressTitle,
                string.Format(Strings.Doc_CompressConfirm, FormatSize(before), FormatSize(after), percent, details),
                Strings.Doc_SaveAsButton))
            return false;

        var baseName = Path.GetFileNameWithoutExtension(Session.DisplayName);
        var path = await Dialogs.PickSaveFileAsync(string.Format(Strings.Doc_CompressedFileName, baseName), Strings.Doc_SaveCompressedTitle);
        if (path is null) return false;
        path = Path.GetFullPath(path);
        if (Session.FilePath is { } open && string.Equals(Path.GetFullPath(open), path, StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, Strings.Doc_CantOverwriteOpen);
            return false;
        }
        if (Host?.FindOpen(path) is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, string.Format(Strings.Doc_OpenInOtherTab, Path.GetFileName(path)));
            return false;
        }
        var temp = Path.Combine(Path.GetDirectoryName(path)!, $".vellura-{Guid.NewGuid():N}.pdf.tmp");
        try
        {
            await File.WriteAllBytesAsync(temp, result.Data);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e)
        {
            try { File.Delete(temp); } catch { /* bestmöglich: keine versteckte Temp-Datei zurücklassen */ }
            await Dialogs.ShowErrorAsync(Strings.Doc_SaveFailed, string.Format(Strings.Doc_SaveFailedFile, Path.GetFileName(path), e.Message));
            return false;
        }
        StatusText = string.Format(Strings.Doc_CompressedSaved, path, FormatSize(before), FormatSize(after));
        if (Host is { } host) await host.OpenAsync([path]);
        return true;
    }

    /// <summary>Dateigröße lesbar: „812 KB“, „12,4 MB“.</summary>
    public static string FormatSize(long bytes)
    {
        var culture = System.Globalization.CultureInfo.CurrentUICulture;
        return bytes switch
        {
            < 1024 => string.Format(culture, Strings.Doc_SizeBytes, bytes),
            < 1024 * 1024 => string.Format(culture, "{0:0} KB", Math.Max(1, bytes / 1024.0)),
            _ => string.Format(culture, "{0:0.0} MB", bytes / (1024.0 * 1024)),
        };
    }

    /// <summary>
    /// true = fortfahren (gespeichert oder verworfen), false = abgebrochen. Mit <paramref name="keepHistory"/> bleibt
    /// der Verlauf bei „Nicht speichern“ erhalten – für das Schließen des Fensters, bei dem ein späteres „Abbrechen“
    /// in einem anderen Tab das Verwerfen wieder aufheben muss.
    /// </summary>
    public async Task<bool> ConfirmDiscardAsync(bool keepHistory = false)
    {
        if (!Session.IsDirty || Dialogs is null) return true;
        switch (await Dialogs.AskSaveChangesAsync(Session.DisplayName))
        {
            case SaveChoice.Save:
                return await SaveToAsync(null);
            case SaveChoice.Discard:
                if (!keepHistory) Session.History.Clear();
                return true;
            default:
                return false;
        }
    }

    [RelayCommand]
    private async Task Save() => await SaveToAsync(null);

    [RelayCommand]
    private async Task Print()
    {
        if (!HasDocument || Printing is null || Session.IsSaving || _printing) return;
        _printing = true;
        var request = new PrintRequest(Session.DisplayName, Session.Pages.Count, CurrentPage, Session.CreatePrintCopyAsync,
            new Progress<string>(s => StatusText = s));
        try
        {
            var outcome = await Printing.PrintAsync(request);
            StatusText = outcome == Services.Printing.PrintOutcome.Printed ? Strings.Doc_PrintSent : Strings.Doc_PrintCanceled;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Neben PrintException auch unerwartete Fehler des Druckdialogs oder Treibers
            if (e is not Services.Printing.PrintException) Services.ErrorReporter.Log(e, "Drucken");
            StatusText = Strings.Doc_PrintFailed;
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Doc_PrintFailed, e.Message);
        }
        finally
        {
            _printing = false;
            FormRepainted?.Invoke(); // die Druckfassung übernimmt eine laufende Feldeingabe
        }
    }

    private bool _printing;

    [RelayCommand]
    private async Task SaveAs()
    {
        if (!HasDocument || Dialogs is null) return;
        if (await Dialogs.PickSaveFileAsync(Session.DisplayName) is { } path) await SaveToAsync(path);
    }

    /// <summary>
    /// Vor dem Speichern des Dokuments nach <paramref name="path"/> (null = eigene Datei): Ist das Ziel in einem anderen Tab
    /// offen, geht es nicht. Bei der eigenen Datei nachfragen, wenn ein anderes Programm sie inzwischen geändert hat oder
    /// eine digitale Signatur verloren ginge. false = nicht speichern.
    /// </summary>
    private async Task<bool> MayWriteAsync(string? path)
    {
        if (Dialogs is null || (path ?? Session.FilePath) is not { } target) return true;
        target = Path.GetFullPath(target);
        var name = Path.GetFileName(target);
        if (Host?.FindOpen(target, except: this) is not null)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, string.Format(Strings.Doc_OpenInOtherTab, name));
            return false;
        }
        if (Session.FilePath is not { } own || !string.Equals(Path.GetFullPath(own), target, StringComparison.OrdinalIgnoreCase)) return true;
        if (await Session.IsChangedOnDiskAsync()
            && !await Dialogs.ConfirmAsync(Strings.Doc_ChangedOnDiskTitle, string.Format(Strings.Doc_ChangedOnDiskText, name), Strings.Doc_Overwrite)) return false;
        return !Session.IsSigned
            || await Dialogs.ConfirmAsync(Strings.Doc_SignedTitle, string.Format(Strings.Doc_SignedText, name), Strings.Doc_SaveAnyway);
    }

    private async Task<bool> SaveToAsync(string? path)
    {
        if (!HasDocument) return false;
        if (Session.IsSaving)
        {
            // z. B. Strg+S während eines laufenden Speicherns: kein Fehlerdialog, nur ein Hinweis
            StatusText = DocumentSession<Bitmap>.SavingInProgress;
            return false;
        }
        if (path is null && Session.IsUntitled)
        {
            // Neues Dokument: erst einen Speicherort wählen.
            if (Dialogs is null || await Dialogs.PickSaveFileAsync(Session.DisplayName) is not { } chosen) return false;
            path = chosen;
        }
        if (!await MayWriteAsync(path) || !HasDocument) return false;
        var error = await Session.SaveAsync(path);
        FormRepainted?.Invoke();
        if (error is null)
        {
            if (path is not null && Session.FilePath is { } saved) OnFileSavedAs(saved);
            StatusText = string.Format(Strings.Doc_Saved, Session.FilePath);
            return true;
        }
        if (Dialogs is not null)
            await Dialogs.ShowErrorAsync(Strings.Doc_SaveFailed,
                error + "\n\n" + Strings.Doc_SaveFailedHint);
        return false;
    }

    [RelayCommand]
    private async Task CloseDocument()
    {
        if (!HasDocument || !await ConfirmDiscardAsync()) return;
        RememberPosition();
        Session.Close();
    }

    // ================================================================== Bearbeiten
    // Hat ein Formularfeld den Fokus, gelten Rückgängig/Wiederholen der laufenden Eingabe.
    [RelayCommand] private Task Undo() => FormFocused ? FormCommandAsync(FormEditCommand.Undo) : Session.Undo();
    [RelayCommand] private Task Redo() => FormFocused ? FormCommandAsync(FormEditCommand.Redo) : Session.Redo();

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
            if (Dialogs is not null) await Dialogs.ShowErrorAsync(Strings.Doc_DeleteNotPossible, Strings.Doc_KeepOnePage);
            return;
        }
        await Session.Execute(new DeletePagesCommand(pages));
        StatusText = pages.Count == 1 ? Strings.Doc_PageDeleted : string.Format(Strings.Doc_PagesDeleted, pages.Count);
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
    [RelayCommand] private void NextPage() => Viewport?.GoToPage(Spreads.Step(CurrentPage, 1, PageCount, PageLayout));
    [RelayCommand] private void PreviousPage() => Viewport?.GoToPage(Spreads.Step(CurrentPage, -1, PageCount, PageLayout));
    [RelayCommand] private void SetPageLayout(PageLayout layout) => PageLayout = layout;

    /// <summary>Präsentation im Vollbild ab der aktuellen Seite; danach steht die Ansicht auf der zuletzt gezeigten Seite.</summary>
    [RelayCommand]
    private async Task Present()
    {
        if (!HasDocument || Dialogs is null) return;
        await FormKillFocusAsync();
        int last = await Dialogs.PresentAsync(Session, CurrentPage);
        if (HasDocument) Viewport?.GoToPage(Math.Clamp(last, 0, PageCount - 1));
    }
    partial void OnPageLayoutChanged(PageLayout value)
    {
        Viewport?.SetLayout(value);
        StatusText = value switch
        {
            PageLayout.TwoPage => Strings.Doc_LayoutTwoPage,
            PageLayout.TwoPageCover => Strings.Doc_LayoutTwoPageCover,
            _ => Strings.Doc_LayoutSingle,
        };
    }
    [RelayCommand] private void FirstPage() => JumpTo(0);
    [RelayCommand] private void LastPage() => JumpTo(PageCount - 1);
    [RelayCommand] private void ToggleSidebar()
    {
        if (HasDocument) IsSidebarOpen = !IsSidebarOpen;
    }
    [RelayCommand] private void DismissWarning() => WarningText = null;

    [RelayCommand]
    private void CommitPageInput()
    {
        if (PageLabels.Find(_pageLabels, PageCount, PageInput) is { } page) JumpTo(page);
        else PageInput = LabelOf(CurrentPage);
    }

    public void GoToPage(int index) => Viewport?.GoToPage(index);

    /// <summary>Knopf Hell/Dunkel: umschalten und als feste Wahl merken.</summary>
    [RelayCommand]
    private void ToggleTheme()
    {
        var theme = Application.Current?.ActualThemeVariant == ThemeVariant.Dark ? ThemeChoice.Light : ThemeChoice.Dark;
        Settings.Update(s => s with { Theme = theme });
        ApplyTheme(theme);
    }

    public static void ApplyTheme(ThemeChoice theme)
    {
        if (Application.Current is not { } app) return;
        app.RequestedThemeVariant = theme switch
        {
            ThemeChoice.Light => ThemeVariant.Light,
            ThemeChoice.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    /// <summary>Einstellungen-Dialog (Menü ⋮, Strg+,).</summary>
    [RelayCommand]
    private async Task OpenSettings()
    {
        if (Dialogs is null) return;
        var settings = new SettingsViewModel(this);
        await Dialogs.ShowSettingsAsync(settings);
        if (settings.MakeDefaultRequested) await MakeDefaultPdfApp();
    }

    /// <summary>Dialog „Über VelluraPDF“ (Menü ⋮).</summary>
    [RelayCommand]
    private async Task ShowAbout()
    {
        if (Dialogs is null) return;
        await Dialogs.ShowAboutAsync(new AboutViewModel(Dialogs));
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

    private void StartSearch(string query, int? jumpToPage = null)
    {
        ResetSearch();
        if (query.Length == 0 || Session.Document is not { } doc) return;
        _lastQuery = query;
        _jumpPage = jumpToPage;
        Viewport?.SetHits(_hits);
        if (SearchAllTabs && CanSearchAllTabs)
        {
            _grouped = true;
            _ownHeader = SearchResultItem.Header(TabTitle, null);
            SearchResults.Add(_ownHeader);
            _insertAt = 1;
            OtherTabsStatus = Strings.Doc_SearchingOtherTabs;
            _ = SearchOtherTabsAsync(query, _searchGen);
        }
        Session.Search.Start(doc, query, Session.Pages.Count, SearchOptions);
    }

    private void ResetSearch()
    {
        Session.Search.Cancel();
        _searchGen++;
        _hits.Clear();
        _hitOrder.Clear();
        _hitPos = -1;
        _lastQuery = "";
        _grouped = false;
        _ownHeader = null;
        _insertAt = 0;
        _jumpPage = null;
        SearchResults.Clear();
        SearchStatus = "";
        OtherTabsStatus = "";
        Viewport?.SetHits(_hits);
    }

    private void OnPageHits(int page, IReadOnlyList<PdfRect> rects)
    {
        _hits[page] = rects;
        for (int i = 0; i < rects.Count; i++) _hitOrder.Add((page, i));
        var item = new SearchResultItem(page, rects.Count, null, _grouped);
        if (_grouped) SearchResults.Insert(_insertAt++, item);
        else SearchResults.Add(item);
        if (_ownHeader is not null) _ownHeader.Count += rects.Count;
        Viewport?.SetHits(_hits);
        if (_jumpPage == page)
        {
            _jumpPage = null;
            _hitPos = _hitOrder.FindIndex(h => h.Page == page);
            ShowCurrentHit();
        }
        else if (_hitPos < 0 && _jumpPage is null) { _hitPos = 0; ShowCurrentHit(); }
    }

    private void OnSearchFinished(int total)
    {
        if (_jumpPage is not null && _hitOrder.Count > 0) { _jumpPage = null; _hitPos = 0; ShowCurrentHit(); } // Seite hat keine Treffer mehr
        _jumpPage = null;
        SearchStatus = total == 0 ? string.Format(Strings.Doc_NoHits, _lastQuery) : HitStatus();
    }

    /// <summary>Durchsucht die Dokumente der anderen Tabs nacheinander und hängt ihre Treffer gruppiert an.</summary>
    private async Task SearchOtherTabsAsync(string query, int gen)
    {
        if (_host is null) return;
        int docs = 0, hits = 0;
        foreach (var tab in _host.Items.Where(t => t != this && t.HasDocument).ToList())
        {
            IReadOnlyList<(int Page, IReadOnlyList<PdfRect> Rects)> found;
            try { found = await tab.Session.SearchAllAsync(query, SearchOptions); }
            catch (Exception) { continue; } // Tab inzwischen geschlossen o. Ä.
            if (gen != _searchGen) return;
            if (found.Count == 0) continue;
            int n = found.Sum(f => f.Rects.Count);
            docs++;
            hits += n;
            SearchResults.Add(SearchResultItem.Header(tab.TabTitle, tab, n));
            foreach (var (page, rects) in found) SearchResults.Add(new SearchResultItem(page, rects.Count, tab, grouped: true));
        }
        if (gen != _searchGen) return;
        OtherTabsStatus = docs == 0 ? Strings.Doc_OtherTabsNoHits
            : string.Format(docs > 1 ? Strings.Doc_OtherTabsHitsTabs : hits == 1 ? Strings.Doc_OtherTabsHitTab : Strings.Doc_OtherTabsHitsTab, hits, docs);
    }

    /// <summary>Suche über alle offenen Tabs (Schalter im Suchbereich, gilt für alle Tabs).</summary>
    public bool SearchAllTabs
    {
        get => _host?.SearchAllTabs ?? false;
        set
        {
            if (_host is null || _host.SearchAllTabs == value) return;
            _host.SearchAllTabs = value;
            OnPropertyChanged();
            if (_lastQuery.Length > 0) StartSearch(_lastQuery); // laufende Suche mit neuer Einstellung wiederholen
        }
    }

    private SearchOptions _ownSearchOptions; // ohne Fenster (Tests): eigene Einstellung

    /// <summary>Aktuelle Suchoptionen – die des Fensters, damit alle Tabs gleich suchen.</summary>
    public SearchOptions SearchOptions => _host?.SearchOptions ?? _ownSearchOptions;

    /// <summary>Groß-/Kleinschreibung beachten.</summary>
    public bool SearchMatchCase
    {
        get => SearchOptions.HasFlag(SearchOptions.MatchCase);
        set => SetSearchOption(SearchOptions.MatchCase, value);
    }

    /// <summary>Nur ganze Wörter finden.</summary>
    public bool SearchWholeWord
    {
        get => SearchOptions.HasFlag(SearchOptions.WholeWord);
        set => SetSearchOption(SearchOptions.WholeWord, value);
    }

    private void SetSearchOption(SearchOptions option, bool on)
    {
        var options = on ? SearchOptions | option : SearchOptions & ~option;
        if (options == SearchOptions) return;
        if (_host is not null) _host.SearchOptions = options;
        else _ownSearchOptions = options;
        OnPropertyChanged(nameof(SearchMatchCase));
        OnPropertyChanged(nameof(SearchWholeWord));
        if (_lastQuery.Length > 0) StartSearch(_lastQuery); // laufende Suche mit neuer Einstellung wiederholen
    }

    /// <summary>Gibt es weitere Tabs, die man mitdurchsuchen kann?</summary>
    public bool CanSearchAllTabs => _host is { } h && h.Items.Count > 1;

    /// <summary>Vom Tab-Modell aufgerufen, wenn Tabs dazukommen oder wegfallen.</summary>
    public void NotifyTabsChanged()
    {
        OnPropertyChanged(nameof(CanSearchAllTabs));
        OnPropertyChanged(nameof(SearchAllTabs));
        OnPropertyChanged(nameof(SearchMatchCase));
        OnPropertyChanged(nameof(SearchWholeWord));
        OnPropertyChanged(nameof(CanMergeTabs));
    }

    /// <summary>Begriff in diesem Tab suchen (Seitenleiste „Suche“ zeigen), optional gleich zu einer Seite springen.</summary>
    public void SearchFor(string query, int? page)
    {
        IsSidebarOpen = true;
        SidebarTab = 2;
        SearchText = query;
        StartSearch(query.Trim(), page);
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
        if (item.Tab is { } other && other != this)
        {
            _host?.ShowSearchResult(other, _lastQuery, item.IsHeader ? null : item.Page);
            return;
        }
        if (item.IsHeader) { if (_hitOrder.Count > 0) { _hitPos = 0; ShowCurrentHit(); } return; }
        _hitPos = _hitOrder.FindIndex(h => h.Page == item.Page);
        if (_hitPos >= 0) ShowCurrentHit();
    }

    private void ShowCurrentHit()
    {
        var (page, index) = _hitOrder[_hitPos];
        Viewport?.ShowHit(page, index);
        if (!Session.Search.IsRunning) SearchStatus = HitStatus();
    }

    private string HitStatus() => _hitOrder.Count == 0 ? "" : string.Format(Strings.Doc_HitOf, Math.Max(_hitPos, 0) + 1, _hitOrder.Count);

    // ================================================================== Sitzungsereignisse
    private void OnOpened()
    {
        ResetSearch();
        ClearRedactions();
        Tool = AnnotationTool.Select;
        ResetAnnotations();
        WarningText = null;
        BuildThumbnails();
        RebuildOutline(keepState: false);
        SidebarTab = HasOutline && Settings.Current.OpenSidebar == OpenSidebar.Contents ? 1 : 0;
        ClearSignatures();
        _ = CheckSignaturesAsync();
        _ = LoadAttachmentsAsync();
        _ = LoadLayersAsync();
        _ = LoadPageLabelsAsync();
        PageCount = Session.Pages.Count;
        CurrentPage = 0;
        PageInput = LabelOf(0);
        ClearHistory();
        Viewport?.ResetDocument();
        switch (Settings.Current.OpenZoom)
        {
            case OpenZoom.WholePage: Viewport?.SetFit(FitMode.Page); break;
            case OpenZoom.ActualSize: Viewport?.SetZoom(1); break;
            default: Viewport?.SetFit(FitMode.Width); break;
        }
        StatusText = string.Format(Strings.Doc_Opened, Session.DisplayName);
    }

    private void OnClosed()
    {
        StopReading();
        ResetSearch();
        ClearRedactions();
        Tool = AnnotationTool.Select;
        ResetAnnotations();
        Thumbnails.Clear();
        ClearSignatures();
        ClearAttachments();
        ClearLayers();
        ClearPageLabels();
        SelectedOutline = null;
        Outline.Clear();
        HasOutline = false;
        PageCount = 0;
        ClearHistory();
        Viewport?.ResetDocument();
        StatusText = Strings.Doc_Ready;
    }

    private void OnPagesChanged()
    {
        ResetSearch();
        if (!Session.LayoutUnchanged)
        {
            ClearRedactions(); // Seiten verschoben/gelöscht/gedreht: Vormerkungen und gemerkte Stellen passen nicht mehr
            ClearHistory();
        }
        ResetAnnotationCacheKeepSelection();
        if (Session.LayoutUnchanged && Thumbnails.Count == Session.Pages.Count) RefreshThumbnailImages();
        else BuildThumbnails();
        PageCount = Session.Pages.Count;
        var keep = _keepPageAfterEdit;
        _keepPageAfterEdit = null;
        Viewport?.UpdatePages(keep);
    }

    /// <summary>Nur Inhalt geändert: Miniaturen behalten ihr Bild, bis das neue gerendert ist (kein Flackern).</summary>
    private void RefreshThumbnailImages()
    {
        foreach (var item in Thumbnails)
            if (item.Image is not null)
            {
                item.Stale = true;
                RequestThumbnail(item);
            }
    }

    /// <summary>Alle Seiten sehen anders aus (Ebenen umgeschaltet), Seiten und Verlauf bleiben.</summary>
    private void OnContentRefreshed()
    {
        ResetAnnotationCacheKeepSelection();
        RefreshThumbnailImages();
        FormRepainted?.Invoke();
        Viewport?.UpdatePages(null);
    }

    private void BuildThumbnails()
    {
        Thumbnails.Clear();
        foreach (var p in Session.Pages)
        {
            double s = Math.Min(ThumbBox.Width / p.Width, ThumbBox.Height / p.Height);
            Thumbnails.Add(new ThumbnailItem(p.Index, Math.Round(p.Width * s), Math.Round(p.Height * s)) { Label = LabelOf(p.Index) });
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
        if ((item.Image is not null && !item.Stale) || item.Index >= Session.Pages.Count) return;
        if (Session.Render.Request(item.Index, ThumbScale(item.Index), RenderChannel.Thumbnail) is { } image)
        {
            item.Image = image;
            item.Stale = false;
        }
    }

    private void OnRendered(RenderChannel channel, int page, int revision)
    {
        if (channel != RenderChannel.Thumbnail || revision != Session.Revision || page >= Thumbnails.Count) return;
        if (Session.Render.GetCached(page, ThumbScale(page)) is not { } image) return;
        Thumbnails[page].Image = image;
        Thumbnails[page].Stale = false;
    }

    private void RefreshState()
    {
        var s = Session;
        HasDocument = s.HasDocument;
        FileName = s.DisplayName;
        IsDirty = s.IsDirty;
        IsEncrypted = s.IsEncrypted;
        CanEdit = s.CanEdit;
        RefreshSignatureState();
        CanUndo = s.CanEdit && s.History.CanUndo;
        CanRedo = s.CanEdit && s.History.CanRedo;
        UndoTip = CanUndo ? string.Format(Strings.Doc_UndoTipLabel, s.History.UndoLabel) : Strings.Doc_UndoTip;
        RedoTip = CanRedo ? string.Format(Strings.Doc_RedoTipLabel, s.History.RedoLabel) : Strings.Doc_RedoTip;
        TabTitle = s.HasDocument ? s.DisplayName : NewTabTitle;
        TabTip = s.FilePath ?? TabTitle;
        WindowTitle = s.HasDocument ? $"{s.DisplayName}{(s.IsDirty ? " •" : "")} – {AppName}" : AppName;
    }
}
