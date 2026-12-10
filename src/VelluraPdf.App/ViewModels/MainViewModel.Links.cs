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
