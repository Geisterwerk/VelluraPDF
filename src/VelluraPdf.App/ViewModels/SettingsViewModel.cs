using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.Core;

namespace VelluraPdf.App.ViewModels;

/// <summary>
/// Inhalt des Dialogs „Einstellungen“. Jede Änderung gilt sofort und wird gespeichert – es gibt nur „Schließen“.
/// Die Werte liegen dort, wo sie auch bisher lagen (settings.json, Sitzung, zuletzt geöffnet, Unterschriften).
/// </summary>
public sealed partial class SettingsViewModel(MainViewModel owner) : ObservableObject
{
    public ThemeChoice Theme
    {
        get => MainViewModel.Settings.Current.Theme;
        set
        {
            if (Theme == value) return;
            MainViewModel.Settings.Update(s => s with { Theme = value });
            MainViewModel.ApplyTheme(value);
            OnPropertyChanged();
        }
    }

    public OpenZoom OpenZoom
    {
        get => MainViewModel.Settings.Current.OpenZoom;
        set
        {
            if (OpenZoom == value) return;
            MainViewModel.Settings.Update(s => s with { OpenZoom = value });
            OnPropertyChanged();
        }
    }

    /// <summary>Nur in der App (mit Sitzungsablage) vorhanden.</summary>
    public bool CanRestoreSession => owner.CanRestoreSession;

    public bool RestoreSessionOnStart
    {
        get => owner.RestoreSessionOnStart;
        set
        {
            owner.RestoreSessionOnStart = value;
            OnPropertyChanged();
        }
    }

    public bool StampWithDate
    {
        get => owner.StampWithDate;
        set
        {
            owner.StampWithDate = value;
            OnPropertyChanged();
        }
    }

    /// <summary>Beim Start bei GitHub nach neuen Versionen fragen.</summary>
    public bool CheckForUpdates
    {
        get => MainViewModel.Settings.Current.CheckForUpdates;
        set
        {
            if (CheckForUpdates == value) return;
            MainViewModel.Settings.Update(s => s with { CheckForUpdates = value });
            OnPropertyChanged();
        }
    }

    public bool CanCheckForUpdates => MainViewModel.Updates.CanCheck;

    /// <summary>Ergebnis von „Jetzt suchen“ (leer, solange nicht gesucht wurde).</summary>
    [ObservableProperty] private string _updateStatus = $"Installiert: VelluraPDF {UpdateCheck.Format(UpdateCheck.Current)}";

    [RelayCommand]
    private async Task CheckNow()
    {
        UpdateStatus = "Suche …";
        UpdateStatus = await MainViewModel.Updates.CheckNowAsync();
    }

    /// <summary>Standard-PDF-Programm (nur Windows).</summary>
    public bool CanSetDefaultApp => owner.CanSetDefaultApp;
    public bool IsDefaultPdfApp => owner.IsDefaultPdfApp;

    /// <summary>„Als Standard festlegen“ wurde gewählt: der Dialog schließt, danach führt der Tab das Festlegen aus.</summary>
    public bool MakeDefaultRequested { get; private set; }

    /// <summary>Der Dialog soll sich schließen (vom Dialog beobachtet).</summary>
    public event Action? CloseRequested;

    [RelayCommand]
    private void MakeDefault()
    {
        MakeDefaultRequested = true;
        CloseRequested?.Invoke();
    }

    public int RecentCount => owner.Recent?.Items.Count ?? 0;

    [RelayCommand]
    private void ClearRecent()
    {
        owner.ClearRecentCommand.Execute(null);
        OnPropertyChanged(nameof(RecentCount));
    }

    public int SignatureCount => owner.Signatures?.Items.Count ?? 0;

    /// <summary>Erster Klick auf „Löschen“ fragt nach („Wirklich löschen?“), der zweite löscht.</summary>
    [ObservableProperty] private bool _deleteSignaturesArmed;

    [RelayCommand]
    private void DeleteSignatures()
    {
        if (!DeleteSignaturesArmed)
        {
            DeleteSignaturesArmed = true;
            return;
        }
        DeleteSignaturesArmed = false;
        owner.DeleteAllSignatures();
        OnPropertyChanged(nameof(SignatureCount));
    }
}
