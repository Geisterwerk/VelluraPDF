namespace VelluraPdf.App.Services;

public enum SaveChoice { Save, Discard, Cancel }

/// <summary>Abstraktion für Dialoge, damit das ViewModel ohne Fenster testbar bleibt.</summary>
public interface IDialogService
{
    Task<string?> PickOpenFileAsync();
    Task<string?> PickSaveFileAsync(string suggestedName);
    Task ShowErrorAsync(string title, string message);
    Task<SaveChoice> AskSaveChangesAsync(string fileName);
    Task<string?> AskPasswordAsync(string fileName, bool wasWrong);
}

/// <summary>Anzeigeflächen-Steuerung, implementiert von der DocumentView.</summary>
public interface IViewport
{
    void ResetDocument();
    void UpdatePages(int? keepPage);
    void GoToPage(int index);
    void SetZoom(double zoom);
    void SetFit(VelluraPdf.App.ViewModels.FitMode fit);
    void SetHits(IReadOnlyDictionary<int, IReadOnlyList<VelluraPdf.Engine.PdfRect>> hits);
    void ShowHit(int page, int index);
    double RenderScaling { get; }
}
