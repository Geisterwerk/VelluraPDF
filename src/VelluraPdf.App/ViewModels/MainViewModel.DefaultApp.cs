using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;

namespace VelluraPdf.App.ViewModels;

/// <summary>VelluraPDF als Standard-PDF-Programm festlegen (nur Windows).</summary>
public sealed partial class MainViewModel
{
    private IDefaultAppService? _defaultApp;

    /// <summary>Wird von der App gesetzt (nur unter Windows) und von allen Tabs geteilt.</summary>
    public IDefaultAppService? DefaultApp
    {
        get => _defaultApp;
        set
        {
            _defaultApp = value;
            OnPropertyChanged(nameof(CanSetDefaultApp));
            RefreshDefaultApp();
        }
    }

    public bool CanSetDefaultApp => _defaultApp is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowDefaultAppOffer))]
    private bool _isDefaultPdfApp;

    /// <summary>Angebot „Als Standard festlegen“ zeigen (Windows, noch nicht Standard).</summary>
    public bool ShowDefaultAppOffer => CanSetDefaultApp && !IsDefaultPdfApp;

    /// <summary>Stand neu lesen – z. B. wenn das Fenster nach den Windows-Einstellungen wieder aktiv wird.</summary>
    public void RefreshDefaultApp()
    {
        try { IsDefaultPdfApp = _defaultApp?.IsDefault() ?? false; }
        catch (Exception) { IsDefaultPdfApp = false; }
        OnPropertyChanged(nameof(ShowDefaultAppOffer));
    }

    [RelayCommand]
    private async Task MakeDefaultPdfApp()
    {
        if (_defaultApp is null || Dialogs is null) return;
        bool ok = await Dialogs.ConfirmAsync("Standard-PDF-Programm",
            "VelluraPDF wird für dein Benutzerkonto als Programm für PDF-Dateien eingetragen:\n" +
            $"{_defaultApp.ExePath}\n\n" +
            "Danach öffnen sich die Windows-Einstellungen „Standard-Apps“. Windows lässt die Wahl nur dort zu: " +
            "bei „.pdf“ VelluraPDF auswählen bzw. „Als Standard festlegen“ klicken.",
            "Weiter");
        if (!ok) return;
        try
        {
            _defaultApp.Register();
            _defaultApp.OpenSettings();
            StatusText = "Windows-Einstellungen geöffnet – dort bei „.pdf“ VelluraPDF auswählen";
        }
        catch (Exception e)
        {
            await Dialogs.ShowErrorAsync("Standard-PDF-Programm", $"VelluraPDF konnte nicht eingetragen werden:\n{e.Message}");
        }
        RefreshDefaultApp();
    }
}
