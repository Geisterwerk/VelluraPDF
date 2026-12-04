using System.Net.Http.Headers;
using System.Text.Json;

namespace VelluraPdf.Core;

/// <summary>Neuere Version auf GitHub: Versionsnummer und Seite des Releases.</summary>
public sealed record UpdateInfo(Version Version, string Url)
{
    public string VersionText => UpdateCheck.Format(Version);
}

/// <summary>
/// Fragt GitHub nach dem neuesten Release von VelluraPDF. Es wird nichts heruntergeladen oder installiert und keine
/// Kennung mitgeschickt – nur die öffentliche Release-Seite abgefragt.
/// </summary>
public static class UpdateCheck
{
    public const string Repository = "Geisterwerk/VelluraPDF";
    public const string ReleasesPage = $"https://github.com/{Repository}/releases";
    public const string LatestApi = $"https://api.github.com/repos/{Repository}/releases/latest";

    /// <summary>Version dieser App (aus der Assembly, z. B. 0.7.0).</summary>
    public static Version Current { get; } = Normalize(typeof(UpdateCheck).Assembly.GetName().Version ?? new Version(0, 0));

    /// <summary>„0.7.0“ (Build-Teil nur, wenn vorhanden).</summary>
    public static string Format(Version v) => v.Build > 0 ? $"{v.Major}.{v.Minor}.{v.Build}" : $"{v.Major}.{v.Minor}.0";

    private static Version Normalize(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));

    /// <summary>
    /// Antwort von <see cref="LatestApi"/> auswerten: das Release, wenn es neuer als <paramref name="current"/> ist,
    /// sonst null. Entwürfe und Vorabversionen zählen nicht. Verlinkt wird nur auf die Release-Seiten des Projekts.
    /// </summary>
    public static UpdateInfo? Parse(string json, Version current)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
            if (!root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String) return null;
            if (ParseVersion(tag.GetString()!) is not { } version || version <= Normalize(current)) return null;
            var url = root.TryGetProperty("html_url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString()! : "";
            if (!IsReleasePage(url)) url = ReleasesPage + "/latest";
            return new UpdateInfo(version, url);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Nur eine Release-Seite des Projekts („…/releases/tag/&lt;Name&gt;“): https, github.com, ohne Benutzer, Port,
    /// Abfrage, Anker oder Pfadtricks wie „..“ bzw. kodierte Zeichen – die normalisierte Adresse muss exakt der
    /// angegebenen entsprechen.
    /// </summary>
    public static bool IsReleasePage(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (uri.Scheme != Uri.UriSchemeHttps || uri.Host != "github.com" || !uri.IsDefaultPort || uri.UserInfo.Length > 0
            || uri.Query.Length > 0 || uri.Fragment.Length > 0 || uri.AbsoluteUri != url) return false;
        var prefix = ReleasesPage + "/tag/";
        if (!url.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var tag = url[prefix.Length..];
        return tag.Length > 0 && tag.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');
    }

    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>„v1.2.3“, „1.2“ → Version; Zusätze wie „-beta“ gelten als ungültig.</summary>
    public static Version? ParseVersion(string tag)
    {
        var t = tag.Trim().TrimStart('v', 'V');
        if (!Version.TryParse(t, out var v) || t.Count(c => c == '.') > 2) return null;
        return Normalize(v);
    }

    /// <summary>Neueste Version abfragen; null, wenn keine neuere da ist. Wirft bei Netzwerk- oder Serverfehlern.</summary>
    public static async Task<UpdateInfo?> FetchAsync(HttpClient http, Version current, CancellationToken cancel = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, LatestApi);
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("VelluraPDF", Format(current)));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var response = await http.SendAsync(request, cancel);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // noch kein Release
        response.EnsureSuccessStatusCode();
        return Parse(await response.Content.ReadAsStringAsync(cancel), current);
    }
}
