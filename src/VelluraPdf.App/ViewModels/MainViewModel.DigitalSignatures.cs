using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VelluraPdf.App.Services;
using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.App.ViewModels;

/// <summary>Farbe der Signaturleiste.</summary>
public enum SignatureLevel { Neutral, Good, Bad }

/// <summary>
/// Digitale Signaturen: beim Öffnen prüfen und das Ergebnis in einer Leiste zeigen. „Unverändert“ und „Aussteller
/// bekannt“ sind zwei getrennte Aussagen; grün wird die Leiste nur, wenn beides für alle Signaturen stimmt.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>Zertifikate, denen der Nutzer vertraut (gilt für alle Tabs).</summary>
    public static TrustedSigners Trusted { get; set; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSignatures), nameof(SignatureText), nameof(SignatureStatus), nameof(IsSignatureGood), nameof(IsSignatureBad), nameof(IsSignatureNeutral), nameof(ShowSignatureBar))]
    private SignatureReport? _signatureCheckResult;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSignatureBar))]
    private bool _signatureBarClosed;

    private int _signatureGeneration;

    public bool HasSignatures => SignatureCheckResult is not null;
    public bool ShowSignatureBar => HasSignatures && !SignatureBarClosed;
    public bool IsSignatureGood => SignatureStatus == SignatureLevel.Good;
    public bool IsSignatureBad => SignatureStatus == SignatureLevel.Bad;
    public bool IsSignatureNeutral => SignatureStatus == SignatureLevel.Neutral;

    public SignatureLevel SignatureStatus => SignatureCheckResult?.Signatures is not { Count: > 0 } all ? SignatureLevel.Neutral
        : all.Any(s => s.Integrity == SignatureIntegrity.Broken) ? SignatureLevel.Bad
        : !IsDirty && all.All(s => s.Integrity == SignatureIntegrity.Intact && s.IsTrusted) ? SignatureLevel.Good : SignatureLevel.Neutral;

    public string SignatureText
    {
        get
        {
            if (SignatureCheckResult?.Signatures is not { Count: > 0 } all) return "";
            var text = all.Count > 1
                ? string.Format(all.Any(s => s.Integrity == SignatureIntegrity.Broken) ? Strings.Sig_BarManyBroken : Strings.Sig_BarMany, all.Count)
                : BarText(all[0]);
            return IsDirty ? text + " " + Strings.Sig_BarDirty : text;
        }
    }

    private static string BarText(SignatureResult s) => s.Integrity switch
    {
        SignatureIntegrity.Broken => Strings.Sig_BarBroken,
        SignatureIntegrity.Unverifiable => Strings.Sig_BarUnverifiable,
        SignatureIntegrity.Extended => Strings.Sig_BarExtended,
        _ when s.IsTimestamp => Strings.Sig_BarTimestamp,
        _ => string.Format(s.Trust switch
        {
            SignerTrust.System or SignerTrust.User => Strings.Sig_BarTrusted,
            SignerTrust.Expired => Strings.Sig_BarExpired,
            _ => Strings.Sig_BarUnknown,
        }, s.Signer.Length > 0 ? s.Signer : "–"),
    };

    private async Task CheckSignaturesAsync()
    {
        int gen = ++_signatureGeneration;
        SignatureReport? report = null;
        try { report = await Session.CheckSignaturesAsync(Trusted.Fingerprints); }
        catch (Exception e) when (e is PdfException or ObjectDisposedException or IOException) { }
        if (gen == _signatureGeneration) SignatureCheckResult = report;
    }

    private void ClearSignatures()
    {
        _signatureGeneration++;
        SignatureCheckResult = null;
        SignatureBarClosed = false;
    }

    /// <summary>Nach jeder Zustandsänderung: Leiste entfernen, wenn die Datei ohne Signatur neu geschrieben wurde.</summary>
    private void RefreshSignatureState()
    {
        if (SignatureCheckResult is null) return;
        if (!Session.IsSigned) { ClearSignatures(); return; }
        OnPropertyChanged(nameof(SignatureText));
        OnPropertyChanged(nameof(SignatureStatus));
        OnPropertyChanged(nameof(IsSignatureGood));
        OnPropertyChanged(nameof(IsSignatureNeutral));
    }

    [RelayCommand] private void CloseSignatureBar() => SignatureBarClosed = true;

    [RelayCommand]
    private async Task ShowSignatures()
    {
        while (Dialogs is not null && SignatureCheckResult is { } report)
        {
            if (await Dialogs.ShowSignaturesAsync(report) is not { } action || SignatureCheckResult != report) return;
            var s = action.Signature;
            switch (action.Kind)
            {
                case SignatureActionKind.Trust:
                    if (await Dialogs.ConfirmAsync(Strings.Sig_TrustTitle, string.Format(Strings.Sig_TrustText, s.Signer, GroupFingerprint(s.Fingerprint)), Strings.Sig_TrustButton))
                        Trusted.Add(s.Fingerprint, s.Signer);
                    break;
                case SignatureActionKind.Distrust:
                    Trusted.Remove(s.Fingerprint);
                    break;
                default:
                    await SaveSignedVersionAsync(report, s);
                    return;
            }
            foreach (var tab in Host?.Items.Where(t => t != this && t.HasSignatures).ToList() ?? []) _ = tab.CheckSignaturesAsync();
            await CheckSignaturesAsync();
        }
    }

    /// <summary>Den unterschriebenen Stand (ohne spätere Ergänzungen) als eigene Datei speichern und öffnen.</summary>
    private async Task SaveSignedVersionAsync(SignatureReport report, SignatureResult s)
    {
        if (Dialogs is null || report.SignedVersion(s) is not { } data) return;
        var name = string.Format(Strings.Sig_VersionFileName, Path.GetFileNameWithoutExtension(Session.DisplayName)) + ".pdf";
        if (await Dialogs.PickSaveFileAsync(name, Strings.Sig_SaveVersion) is not { } path) return;
        // Die eigene oder eine in einem anderen Tab offene Datei darf hier nicht ersetzt werden.
        if (Host?.FindOpen(Path.GetFullPath(path)) is not null || (Session.FilePath is { } own && string.Equals(Path.GetFullPath(own), Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase)))
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_InvalidTarget, string.Format(Strings.Doc_OpenInOtherTab, Path.GetFileName(path)));
            return;
        }
        try
        {
            var temp = path + ".vellura-tmp";
            await File.WriteAllBytesAsync(temp, data);
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            await Dialogs.ShowErrorAsync(Strings.Doc_SaveFailed, e.Message);
            return;
        }
        if (Host is not null) await Host.OpenEachAsync([path]);
    }

    public static string GroupFingerprint(string hex) => string.Join(" ", hex.Chunk(4).Select(c => new string(c)));
}
