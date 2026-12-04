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
    public const string NewTabTitle = "Neuer Tab";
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
    [ObservableProperty] private string _undoTip = "Rückgängig (Strg+Z)";
    [ObservableProperty] private string _redoTip = "Wiederholen (Strg+Y)";
    [ObservableProperty] private int _pageCount;
    [ObservableProperty] private int _currentPage; // 0-basiert, von der Ansicht gemeldet
    [ObservableProperty] private string _pageInput = "";
    [ObservableProperty] private double _zoom = 1;
    [ObservableProperty] private FitMode _fitMode = FitMode.Width;
    /// <summary>Einzelseiten oder Buchansicht (zwei Seiten nebeneinander).</summary>
    [ObservableProperty] private PageLayout _pageLayout = PageLayout.Single;
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _statusText = "Bereit";
    [ObservableProperty] private string? _warningText;
    [ObservableProperty] private bool _isSidebarOpen = true;
    [ObservableProperty] private int _sidebarTab;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private string _searchStatus = "";
    /// <summary>Ergebnis der Suche in den anderen Tabs (leer, wenn nur im eigenen Dokument gesucht wird).</summary>
    [ObservableProperty] private string _otherTabsStatus = "";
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
        search.Finished += OnSearchFinished;
        search.Failed += msg => SearchStatus = $"Suche fehlgeschlagen: {msg}";
    }

    partial void OnZoomChanged(double value) => OnPropertyChanged(nameof(ZoomText));
    partial void OnFitModeChanged(FitMode value) => OnPropertyChanged(nameof(ZoomText));
    partial void OnCurrentPageChanged(int value) => PageInput = (value + 1).ToString();

    // ================================================================== Datei
    public const string MergedName = "Zusammengeführt.pdf";

    [RelayCommand]
    private async Task Open()
    {
        if (Dialogs is null) return;
        var files = await Dialogs.PickOpenFilesAsync("PDF oder Bilder öffnen – mehrere Dateien werden zusammengeführt", allowMultiple: true);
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
                ? $"Neues Dokument aus {Path.GetFileName(files[0])} – zum Behalten „Speichern unter“ wählen"
                : $"{total} Dateien zusammengeführt ({PageCount} Seiten) – zum Behalten „Speichern unter“ wählen";
            return;
        }
        if (files.Count == 1) { await OpenFileAsync(files[0]); return; }
        if (!await OpenFileAsync(files[0])) return;
        int inserted = await InsertFilesAsync(files.Skip(1), Session.Pages.Count, quiet: true);
        if (inserted == 0) return; // nur die erste Datei ist offen – normal weiterarbeiten
        Session.MarkUntitled(MergedName);
        Viewport?.GoToPage(0);
        StatusText = $"{inserted + 1} Dateien zusammengeführt ({PageCount} Seiten) – zum Behalten „Speichern unter“ wählen";
    }

    /// <summary>Wandelt Bilddateien (außer JPEG) in Pixel um; in Tests austauschbar.</summary>
    public static Func<string, VelluraPdf.Engine.RasterImage> DecodeImage { get; set; } = ImageLoader.Load;

    private async Task<bool> OpenImagesAsync(IReadOnlyList<string> images, string name)
    {
        if (!await ConfirmDiscardAsync()) return false;
        RememberPosition();
        var result = await Session.OpenImagesAsync(images, DecodeImage, name);
        if (result.Outcome == OpenOutcome.Failed && Dialogs is not null)
            await Dialogs.ShowErrorAsync("Bild kann nicht geöffnet werden", result.Error ?? "Unbekannter Fehler.");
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
            await Dialogs.ShowErrorAsync("PDF kann nicht geöffnet werden", result.Error ?? "Unbekannter Fehler.");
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
        var files = await Dialogs.PickOpenFilesAsync($"PDF zum Vergleich mit „{Session.DisplayName}“ wählen", allowMultiple: false);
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
            await Dialogs.ShowErrorAsync("Vergleich nicht möglich", result.Error ?? "Unbekannter Fehler.");
            return;
        }
        if (comparison is null) return;
        using (comparison)
        {
            StatusText = $"Vergleich mit {comparison.RightName}: {comparison.Result.Summary}";
            await Dialogs.ShowComparisonAsync(comparison);
        }
    }

    // ================================================================== Zusammenführen
    [RelayCommand] private Task AppendPdf() => PickAndInsertAsync(PageCount);
    [RelayCommand] private Task InsertPdfAtStart() => PickAndInsertAsync(0);
    [RelayCommand] private Task InsertPdfAfterCurrent() => PickAndInsertAsync(TargetPages() is { Count: > 0 } p ? p[^1] + 1 : PageCount);

    private async Task PickAndInsertAsync(int at)
    {
        if (!CanEdit || Dialogs is null) return;
        var files = await Dialogs.PickOpenFilesAsync("PDF oder Bilder einfügen – je Bild eine neue Seite", allowMultiple: true);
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
                    errors.Add(images.Count > 0 && images.Count > 1 ? result.Error ?? "" : $"„{Path.GetFileName(batch[0])}“: {result.Error}");
            }
        }
        if (errors.Count > 0 && Dialogs is not null)
            await Dialogs.ShowErrorAsync("Nicht alle Dateien konnten eingefügt werden", string.Join("\n\n", errors));
        if (count > 0 && !quiet)
        {
            int added = PageCount - pagesBefore;
            StatusText = $"{added} {(added == 1 ? "Seite" : "Seiten")} aus {count} {(count == 1 ? "Datei" : "Dateien")} eingefügt – Strg+Z macht das rückgängig";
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
                extractPath = await Dialogs.PickSaveFileAsync($"{request.BaseName}_Auszug.pdf", "Seiten extrahieren");
                if (extractPath is null) return false;
            }
            parts = SplitPlanner.Plan(request.Mode, PageCount, request.Ranges, request.EveryN, request.Folder, request.BaseName, extractPath);
        }
        catch (FormatException e)
        {
            await Dialogs.ShowErrorAsync("Ungültige Seitenangabe", e.Message);
            return false;
        }

        if (Session.FilePath is { } open && parts.Any(p => string.Equals(Path.GetFullPath(p.Path), open, StringComparison.OrdinalIgnoreCase)))
        {
            await Dialogs.ShowErrorAsync("Ziel nicht möglich", "Die geöffnete Datei kann nicht überschrieben werden. Bitte einen anderen Namen wählen.");
            return false;
        }
        // Beim Extrahieren hat der Speichern-Dialog bereits nach dem Überschreiben gefragt.
        if (request.Mode != SplitMode.Extract)
        {
            var existing = parts.Where(p => File.Exists(p.Path)).Select(p => Path.GetFileName(p.Path)).ToList();
            if (existing.Count > 0)
            {
                var list = string.Join("\n", existing.Take(5)) + (existing.Count > 5 ? $"\n… und {existing.Count - 5} weitere" : "");
                if (!await Dialogs.ConfirmAsync("Dateien ersetzen?", $"Folgende Dateien gibt es bereits:\n{list}", "Ersetzen")) return false;
            }
        }

        var error = await Session.ExportAsync(parts);
        if (error is not null)
        {
            await Dialogs.ShowErrorAsync("Export fehlgeschlagen", error);
            return false;
        }
        StatusText = parts.Count == 1
            ? $"Gespeichert: {parts[0].Path}"
            : $"{parts.Count} Dateien gespeichert in {Path.GetDirectoryName(parts[0].Path)}";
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
            await Dialogs.ShowErrorAsync("Texterkennung nicht möglich", "Dieses Dokument kann nicht bearbeitet werden (z. B. verschlüsselt).");
            return;
        }
        if (_recognizer?.Factory != TextRecognizerFactory)
            _recognizer = TextRecognizerFactory() is { } created ? (TextRecognizerFactory, created) : null;
        if (_recognizer?.Ocr is not { } ocr)
        {
            await Dialogs.ShowErrorAsync("Texterkennung nicht verfügbar",
                "Windows hat für die Sprachen deines Benutzerkontos keine Texterkennung installiert.\n\n"
                + "Unter Einstellungen → Zeit und Sprache → Sprache & Region bei der Sprache „Sprachoptionen“ öffnen und "
                + "„Optische Zeichenerkennung“ hinzufügen, danach VelluraPDF neu starten.");
            return;
        }
        await FormKillFocusAsync();
        var pages = Enumerable.Range(0, PageCount).ToList();
        var which = PageCount == 1 ? "Die Seite wird" : $"Alle {PageCount} Seiten werden";
        var duration = PageCount >= 20 ? $" Das dauert etwa {Math.Max(1, PageCount / 60)} Minute(n) und lässt sich unten in der Statusleiste abbrechen." : "";
        if (!await Dialogs.ConfirmAsync("Text erkennen (OCR)",
                $"{which} gelesen (Sprache: {ocr.LanguageName}). Text, der noch nicht durchsuchbar ist – aus Scans, Bildern oder "
                + "in Pfade umgewandelter Schrift –, wird unsichtbar über die Seiten gelegt: Danach lassen sie sich durchsuchen, "
                + "und Text kann markiert und kopiert werden. Vorhandener Text wird nicht verdoppelt, das Aussehen ändert sich nicht."
                + duration + "\n\nDie Erkennung kann Fehler enthalten; Strg+Z macht sie rückgängig.",
                "Text erkennen"))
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
            StatusText = "Texterkennung abgebrochen – nichts geändert";
            return 0;
        }
        catch (Exception e)
        {
            if (Dialogs is not null) await Dialogs.ShowErrorAsync("Texterkennung fehlgeschlagen", e.Message);
            return 0;
        }
        finally
        {
            IsRecognizing = false;
            _recognizeCancel = null;
        }
        if (result.Words == 0)
        {
            StatusText = "Texterkennung: kein neuer Text";
            if (Dialogs is not null)
                await Dialogs.ShowErrorAsync("Kein neuer Text erkannt",
                    "Auf den Seiten wurde kein Text gefunden, der nicht schon durchsuchbar ist.");
            return 0;
        }
        StatusText = $"Texterkennung: {result.Words:N0} {(result.Words == 1 ? "Wort" : "Wörter")} auf {result.Pages} "
                     + $"{(result.Pages == 1 ? "Seite" : "Seiten")} ergänzt – Strg+Z macht das rückgängig";
        return result.Words;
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
            await Dialogs.ShowErrorAsync("Komprimieren nicht möglich", "Verschlüsselte PDFs lassen sich nicht komprimieren.");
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
            await Dialogs.ShowErrorAsync("Komprimieren fehlgeschlagen", e.Message);
            return false;
        }

        // Vergleich mit der Datei auf der Platte (falls vorhanden und unverändert), sonst mit dem ungepackten Stand
        long before = Session.FilePath is { } fp && File.Exists(fp) && !Session.IsDirty ? new FileInfo(fp).Length : result.UncompressedSize;
        long after = result.Data.Length;
        if (after >= before * 0.98)
        {
            await Dialogs.ShowErrorAsync("Keine Verkleinerung möglich",
                $"„{Session.DisplayName}“ ist bereits gut komprimiert ({FormatSize(before)}). Mit dieser Einstellung wird die Datei nicht kleiner.");
            StatusText = "Komprimieren: keine Verkleinerung möglich";
            return false;
        }
        int percent = (int)Math.Round(100.0 * (before - after) / before);
        var details = result.ImagesReduced switch { 0 => "", 1 => "\n1 Bild wurde verkleinert bzw. neu kodiert.", var n => $"\n{n} Bilder wurden verkleinert bzw. neu kodiert." };
        if (!await Dialogs.ConfirmAsync("PDF komprimieren",
                $"{FormatSize(before)} → {FormatSize(after)} (−{percent} %){details}\n\nDie komprimierte Fassung wird als neue Datei gespeichert.",
                "Speichern unter …"))
            return false;

        var baseName = Path.GetFileNameWithoutExtension(Session.DisplayName);
        var path = await Dialogs.PickSaveFileAsync($"{baseName}-komprimiert.pdf", "Komprimierte Fassung speichern");
        if (path is null) return false;
        path = Path.GetFullPath(path);
        if (Session.FilePath is { } open && string.Equals(Path.GetFullPath(open), path, StringComparison.OrdinalIgnoreCase))
        {
            await Dialogs.ShowErrorAsync("Ziel nicht möglich", "Die geöffnete Datei kann nicht überschrieben werden. Bitte einen anderen Namen wählen.");
            return false;
        }
        if (Host?.FindOpen(path) is not null)
        {
            await Dialogs.ShowErrorAsync("Ziel nicht möglich", $"„{Path.GetFileName(path)}“ ist in einem anderen Tab geöffnet. Bitte einen anderen Namen wählen.");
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
            await Dialogs.ShowErrorAsync("Speichern fehlgeschlagen", $"„{Path.GetFileName(path)}“ konnte nicht gespeichert werden:\n{e.Message}");
            return false;
        }
        StatusText = $"Komprimiert gespeichert: {path} ({FormatSize(before)} → {FormatSize(after)})";
        if (Host is { } host) await host.OpenAsync([path]);
        return true;
    }

    /// <summary>Dateigröße lesbar: „812 KB“, „12,4 MB“.</summary>
    public static string FormatSize(long bytes)
    {
        var de = System.Globalization.CultureInfo.GetCultureInfo("de-DE");
        return bytes switch
        {
            < 1024 => $"{bytes} Bytes",
            < 1024 * 1024 => string.Format(de, "{0:0} KB", Math.Max(1, bytes / 1024.0)),
            _ => string.Format(de, "{0:0.0} MB", bytes / (1024.0 * 1024)),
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
            StatusText = outcome == Services.Printing.PrintOutcome.Printed ? "Druckauftrag gesendet" : "Drucken abgebrochen";
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Neben PrintException auch unerwartete Fehler des Druckdialogs oder Treibers
            if (e is not Services.Printing.PrintException) Services.ErrorReporter.Log(e, "Drucken");
            StatusText = "Drucken fehlgeschlagen";
            if (Dialogs is not null) await Dialogs.ShowErrorAsync("Drucken fehlgeschlagen", e.Message);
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
        var error = await Session.SaveAsync(path);
        FormRepainted?.Invoke();
        if (error is null)
        {
            if (path is not null && Session.FilePath is { } saved) OnFileSavedAs(saved);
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
            PageLayout.TwoPage => "Buchansicht: zwei Seiten nebeneinander",
            PageLayout.TwoPageCover => "Buchansicht: Titelseite einzeln, danach Doppelseiten",
            _ => "Einzelseiten",
        };
    }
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
            OtherTabsStatus = "Andere Tabs werden durchsucht …";
            _ = SearchOtherTabsAsync(query, _searchGen);
        }
        Session.Search.Start(doc, query, Session.Pages.Count);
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
        SearchStatus = total == 0 ? $"Keine Treffer für „{_lastQuery}“" : HitStatus();
    }

    /// <summary>Durchsucht die Dokumente der anderen Tabs nacheinander und hängt ihre Treffer gruppiert an.</summary>
    private async Task SearchOtherTabsAsync(string query, int gen)
    {
        if (_host is null) return;
        int docs = 0, hits = 0;
        foreach (var tab in _host.Items.Where(t => t != this && t.HasDocument).ToList())
        {
            IReadOnlyList<(int Page, IReadOnlyList<PdfRect> Rects)> found;
            try { found = await tab.Session.SearchAllAsync(query); }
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
        OtherTabsStatus = docs == 0 ? "In den anderen Tabs keine Treffer"
            : $"Außerdem {hits} Treffer in {docs} {(docs == 1 ? "weiteren Tab" : "weiteren Tabs")}";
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

    /// <summary>Gibt es weitere Tabs, die man mitdurchsuchen kann?</summary>
    public bool CanSearchAllTabs => _host is { } h && h.Items.Count > 1;

    /// <summary>Vom Tab-Modell aufgerufen, wenn Tabs dazukommen oder wegfallen.</summary>
    public void NotifyTabsChanged()
    {
        OnPropertyChanged(nameof(CanSearchAllTabs));
        OnPropertyChanged(nameof(SearchAllTabs));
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

    private string HitStatus() => _hitOrder.Count == 0 ? "" : $"Treffer {Math.Max(_hitPos, 0) + 1} von {_hitOrder.Count}";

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
        SidebarTab = HasOutline ? 1 : 0;
        PageCount = Session.Pages.Count;
        CurrentPage = 0;
        PageInput = "1";
        Viewport?.ResetDocument();
        switch (Settings.Current.OpenZoom)
        {
            case OpenZoom.WholePage: Viewport?.SetFit(FitMode.Page); break;
            case OpenZoom.ActualSize: Viewport?.SetZoom(1); break;
            default: Viewport?.SetFit(FitMode.Width); break;
        }
        StatusText = $"{Session.DisplayName} geöffnet";
    }

    private void OnClosed()
    {
        ResetSearch();
        ClearRedactions();
        Tool = AnnotationTool.Select;
        ResetAnnotations();
        Thumbnails.Clear();
        SelectedOutline = null;
        Outline.Clear();
        HasOutline = false;
        PageCount = 0;
        Viewport?.ResetDocument();
        StatusText = "Bereit";
    }

    private void OnPagesChanged()
    {
        ResetSearch();
        if (!Session.LayoutUnchanged) ClearRedactions(); // Seiten verschoben/gelöscht/gedreht: Vormerkungen passen nicht mehr
        ResetAnnotationCacheKeepSelection();
        if (Session.LayoutUnchanged && Thumbnails.Count == Session.Pages.Count)
        {
            // Nur Inhalt geändert: Miniaturen behalten ihr Bild, bis das neue gerendert ist (kein Flackern).
            foreach (var item in Thumbnails)
                if (item.Image is not null)
                {
                    item.Stale = true;
                    RequestThumbnail(item);
                }
        }
        else BuildThumbnails();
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
        CanUndo = s.CanEdit && s.History.CanUndo;
        CanRedo = s.CanEdit && s.History.CanRedo;
        UndoTip = CanUndo ? $"Rückgängig: {s.History.UndoLabel} (Strg+Z)" : "Rückgängig (Strg+Z)";
        RedoTip = CanRedo ? $"Wiederholen: {s.History.RedoLabel} (Strg+Y)" : "Wiederholen (Strg+Y)";
        TabTitle = s.HasDocument ? s.DisplayName : NewTabTitle;
        TabTip = s.FilePath ?? TabTitle;
        WindowTitle = s.HasDocument ? $"{s.DisplayName}{(s.IsDirty ? " •" : "")} – {AppName}" : AppName;
    }
}
