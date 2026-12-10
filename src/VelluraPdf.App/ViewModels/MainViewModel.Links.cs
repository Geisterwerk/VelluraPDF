using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Klickbare Links: Zwischenspeicher der Link-Bereiche je Seite (für Mauszeiger und Trefferprüfung) und das Folgen
/// eines Links – Sprung im Dokument oder Adresse im Standardprogramm (nur http, https und mailto).
/// </summary>
public sealed partial class MainViewModel
{
    private readonly Dictionary<int, IReadOnlyList<PdfLink>> _linkCache = [];
    private readonly HashSet<int> _linkLoading = [];
    private int _linkRevision = -1;

    /// <summary>Links der Seite aus dem Zwischenspeicher; lädt im Hintergrund nach.</summary>
    public IReadOnlyList<PdfLink> LinksOf(int page)
    {
        if (_linkRevision != Session.Revision)
        {
            _linkCache.Clear();
            _linkLoading.Clear();
            _linkRevision = Session.Revision;
        }
        if (_linkCache.TryGetValue(page, out var list)) return list;
        if (HasDocument && _linkLoading.Add(page)) _ = LoadLinksAsync(page);
        return [];
    }

    private async Task LoadLinksAsync(int page)
    {
        var result = await Session.GetLinksAsync(page);
        if (result is null || _linkRevision != Session.Revision) return;
        _linkCache[page] = result;
        if (ShowLinkFrames) LinksLoaded?.Invoke();
    }

    /// <summary>Link an der Stelle (Anzeige-Koordinaten), sonst null. Nur aus dem Zwischenspeicher.</summary>
    public PdfLink? LinkAt(int page, PdfPoint p)
    {
        var links = LinksOf(page);
        for (int i = links.Count - 1; i >= 0; i--)
        {
            var b = links[i].Bounds;
            if (p.X >= b.X0 && p.X <= b.X1 && p.Y >= b.Y0 && p.Y <= b.Y1) return links[i];
        }
        return null;
    }

    /// <summary>Text für den Tooltip über einem Link.</summary>
    public static string LinkTip(PdfLink link) =>
        link.Uri ?? string.Format(Strings.Link_GoToPage, link.PageIndex + 1);

    /// <summary>Link folgen: im Dokument springen bzw. die Adresse im Browser oder Mailprogramm öffnen.</summary>
    public void OpenLink(PdfLink link)
    {
        if (link.Uri is { } uri)
        {
            if (IsSafeUri(uri)) Updates.OpenUrl(uri);
            else StatusText = string.Format(Strings.Link_Blocked, uri.Length > 80 ? uri[..80] + "…" : uri);
            return;
        }
        if (link.PageIndex < 0 || link.PageIndex >= PageCount) return;
        JumpTo(link.PageIndex, link.Top);
    }

    /// <summary>Links einer Seite wurden nachgeladen (die Rahmen im Link-Werkzeug neu zeichnen).</summary>
    public event Action? LinksLoaded;

    /// <summary>Im Link-Werkzeug: alle Links als Rahmen zeigen.</summary>
    public bool ShowLinkFrames => HasDocument && Tool == AnnotationTool.Link;

    /// <summary>Aufgezogenen Bereich zum Link machen: Ziel im Dialog wählen (öffentlich für Tests).</summary>
    public async Task CreateLinkAsync(int page, PdfRect bounds)
    {
        if (!CanEdit || Dialogs is null) return;
        var request = await Dialogs.ShowLinkDialogAsync(new LinkDialogOptions(PageCount, page, IsEncrypted, null));
        if (request is null || request.Remove || !HasDocument) return;
        await Session.Execute(new AddLinkCommand(page, ToLink(bounds, request)));
        StatusText = Strings.Link_Added;
    }

    /// <summary>Vorhandenen Link ändern oder entfernen (Klick im Link-Werkzeug).</summary>
    public async Task EditLinkAsync(int page, PdfLink link)
    {
        if (!CanEdit || Dialogs is null || link.Id is null) return;
        var request = await Dialogs.ShowLinkDialogAsync(new LinkDialogOptions(PageCount, page, IsEncrypted, link));
        if (request is null || !HasDocument) return;
        if (request.Remove)
        {
            await Session.Execute(new RemoveLinkCommand(page, link));
            StatusText = Strings.Link_Removed;
            return;
        }
        var after = ToLink(link.Bounds, request);
        if (after.Uri == link.Uri && after.PageIndex == link.PageIndex && (link.Uri is not null || link.Top is null)) return; // unverändert
        await Session.Execute(new ReplaceLinkCommand(page, link, after));
        StatusText = Strings.Link_Changed;
    }

    private static PdfLink ToLink(PdfRect bounds, LinkRequest r) =>
        r.Uri is { } uri ? new PdfLink(bounds, Uri: uri) { Id = Annotation.NewId() }
            : new PdfLink(bounds, r.PageIndex) { Id = Annotation.NewId() };

    /// <summary>
    /// Eingabe als Adresse deuten: „www.…“ → https://, „name@domain“ → mailto:; null, wenn es keine sichere Adresse ist.
    /// </summary>
    public static string? NormalizeUri(string text)
    {
        var t = text.Trim();
        if (t.Length == 0 || t.Any(char.IsWhiteSpace)) return null;
        if (!t.Contains("://", StringComparison.Ordinal) && !t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
            t = t.Contains('@') && !t.Contains('/') ? "mailto:" + t : "https://" + t;
        return IsSafeUri(t) && (!t.StartsWith("http", StringComparison.OrdinalIgnoreCase) || new Uri(t).Host.Contains('.') || new Uri(t).IsLoopback) ? t : null;
    }

    /// <summary>
    /// Nur Web- und Mail-Adressen werden geöffnet. Andere Schemata (file:, javascript:, Netzwerkfreigaben,
    /// registrierte Protokolle anderer Programme) könnten aus einem PDF heraus Dateien öffnen oder Programme starten.
    /// </summary>
    public static bool IsSafeUri(string uri) =>
        Uri.TryCreate(uri, UriKind.Absolute, out var u)
        && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps
            ? !string.IsNullOrEmpty(u.Host)
            : u.Scheme == Uri.UriSchemeMailto);
}
