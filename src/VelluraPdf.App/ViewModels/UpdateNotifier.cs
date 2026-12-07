using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Hinweis auf eine neuere Version (für alle Tabs gemeinsam, unten in der Statusleiste). Die Abfrage ist
/// austauschbar, damit Tests ohne Netz laufen; ohne Abfrage (Standard) wird nie gesucht.
/// </summary>
public sealed partial class UpdateNotifier : ObservableObject
{
    private static readonly Lazy<HttpClient> Http = new(() => new HttpClient { Timeout = TimeSpan.FromSeconds(10) });

    /// <summary>Abfrage bei GitHub (echte App).</summary>
    public static Func<CancellationToken, Task<UpdateInfo?>> GitHub { get; } =
        cancel => UpdateCheck.FetchAsync(Http.Value, UpdateCheck.Current, cancel);

    /// <summary>Abfrage; die App setzt <see cref="GitHub"/>, Tests eine eigene oder keine.</summary>
    public Func<CancellationToken, Task<UpdateInfo?>>? Fetch { get; set; }

    /// <summary>Kann überhaupt gesucht werden (in Tests ohne Abfrage nicht)?</summary>
    public bool CanCheck => Fetch is not null;

    /// <summary>Gefundene neuere Version, solange der Hinweis nicht weggeklickt wurde.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HintText), nameof(HasHint))]
    private UpdateInfo? _available;

    public bool HasHint => Available is not null;
    public string HintText => Available is { } a ? string.Format(Strings.Update_Available, a.VersionText) : "";

    /// <summary>Öffnet eine Webseite im Browser (Tests: eigene Aktion).</summary>
    public Action<string> OpenUrl { get; set; } = url =>
    {
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
    };

    /// <summary>Beim Start: still suchen, wenn eingeschaltet; Fehler (kein Netz) werden nicht gemeldet.</summary>
    public async Task CheckOnStartAsync()
    {
        if (!CanCheck || !MainViewModel.Settings.Current.CheckForUpdates) return;
        try
        {
            Show(await Fetch!(CancellationToken.None), manual: false);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { }
    }

    /// <summary>„Jetzt suchen“ in den Einstellungen; liefert den Text für den Dialog.</summary>
    public async Task<string> CheckNowAsync()
    {
        if (!CanCheck) return Strings.Update_CheckUnavailable;
        try
        {
            var info = await Fetch!(CancellationToken.None);
            Show(info, manual: true);
            return info is null
                ? string.Format(Strings.Update_UpToDate, UpdateCheck.Format(UpdateCheck.Current))
                : string.Format(Strings.Update_AvailableInstalled, info.VersionText, UpdateCheck.Format(UpdateCheck.Current));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException)
        {
            return Strings.Update_Unreachable;
        }
    }

    private void Show(UpdateInfo? info, bool manual)
    {
        // Weggeklickte Version nur bei „Jetzt suchen“ erneut zeigen
        if (info is not null && !manual && MainViewModel.Settings.Current.SkippedUpdate == info.VersionText) info = null;
        Available = info;
    }

    /// <summary>Release-Seite öffnen (dort liegen Installer und Änderungen).</summary>
    [RelayCommand]
    private void OpenRelease()
    {
        if (Available is { } a) OpenUrl(a.Url);
    }

    /// <summary>Hinweis schließen; für diese Version kommt er nicht wieder.</summary>
    [RelayCommand]
    private void Dismiss()
    {
        if (Available is { } a) MainViewModel.Settings.Update(s => s with { SkippedUpdate = a.VersionText });
        Available = null;
    }
}
