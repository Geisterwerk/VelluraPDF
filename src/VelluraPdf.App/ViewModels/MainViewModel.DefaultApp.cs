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
        bool ok = await Dialogs.ConfirmAsync(Strings.DefaultApp_Title,
            string.Format(Strings.DefaultApp_ConfirmText, _defaultApp.ExePath),
            Strings.Doc_Continue);
        if (!ok) return;
        try
        {
            _defaultApp.Register();
            _defaultApp.OpenSettings();
            StatusText = Strings.DefaultApp_SettingsOpened;
        }
        catch (Exception e)
        {
            await Dialogs.ShowErrorAsync(Strings.DefaultApp_Title, string.Format(Strings.DefaultApp_RegisterFailed, e.Message));
        }
        RefreshDefaultApp();
    }
}
