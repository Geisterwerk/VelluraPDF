using System.Security.Cryptography.X509Certificates;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Leiste und Dialog für digitale (zertifikatsbasierte) Signaturen.</summary>
public sealed class DigitalSignatureUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly FakeDialogs _dialogs = new();
    private readonly TabsViewModel _tabs;
    private readonly MainWindow _window;
    private readonly X509Certificate2 _cert = TestSigner.Certificate("Erika Beispiel");
    private readonly byte[] _signed;

    public DigitalSignatureUiTests()
    {
        MainViewModel.Trusted = new TrustedSigners();
        _signed = TestSigner.Sign(File.ReadAllBytes(TestPdf.Create(_tmp.File("plain.pdf"), pages: 2)), _cert);
        _tabs = new TabsViewModel(() => new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _tabs.Add(new MainViewModel(new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap)) { Dialogs = _dialogs });
        _window = new MainWindow { Width = 1280, Height = 860 };
        _window.Tabs = _tabs;
        _window.Show();
    }

    public void Dispose()
    {
        foreach (var t in _tabs.Items) t.Session.History.Clear();
        _window.Close();
        _tabs.DisposeAll();
        _cert.Dispose();
        _tmp.Dispose();
        MainViewModel.Trusted = new TrustedSigners();
        Application.Current!.RequestedThemeVariant = ThemeVariant.Default;
    }

    private static void Pump(int ms = 50)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void WaitUntil(Func<bool> condition)
    {
        var end = DateTime.UtcNow.AddSeconds(20);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
        Pump();
    }

    private static void Run(Task task)
    {
        WaitUntil(() => task.IsCompleted);
        task.GetAwaiter().GetResult();
    }

    private MainViewModel Open(byte[] pdf, string name)
    {
        File.WriteAllBytes(_tmp.File(name), pdf);
        Run(_tabs.OpenAsync([_tmp.File(name)]));
        return _tabs.Current!;
    }

    private Border Bar => _window.FindControl<Border>("SignatureBar")!;

    private static void Snapshot(Window window, string name)
    {
        if (Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR") is not { Length: > 0 } dir) return;
        Pump(400);
        window.CaptureRenderedFrame()?.Save(Path.Combine(dir, name), new PngBitmapEncoderOptions());
    }

    [AvaloniaFact]
    public void Bar_turns_green_only_after_the_certificate_is_trusted()
    {
        var plain = Open(File.ReadAllBytes(_tmp.File("plain.pdf")), "ohne.pdf");
        Pump(200);
        Assert.False(plain.HasSignatures);
        Assert.False(Bar.IsVisible);

        var vm = Open(_signed, "vertrag.pdf");
        WaitUntil(() => vm.HasSignatures);
        Assert.True(Bar.IsVisible);
        Assert.Equal(SignatureLevel.Neutral, vm.SignatureStatus);
        Assert.Contains("Erika Beispiel", vm.SignatureText);
        Assert.Contains("nicht bekannt", vm.SignatureText);
        Snapshot(_window, "60-signatur-unbekannt.png");

        // Vertrauen: erst nach Rückfrage mit Fingerabdruck
        _dialogs.ConfirmResult = false;
        _dialogs.SignatureActions.Enqueue(r => new SignatureAction(SignatureActionKind.Trust, r.Signatures[0]));
        Run(vm.ShowSignaturesCommand.ExecuteAsync(null));
        Assert.Contains(MainViewModel.GroupFingerprint(vm.SignatureCheckResult!.Signatures[0].Fingerprint), Assert.Single(_dialogs.Confirms));
        Assert.Equal(SignatureLevel.Neutral, vm.SignatureStatus);
        _dialogs.ConfirmResult = true;
        _dialogs.SignatureActions.Enqueue(r => new SignatureAction(SignatureActionKind.Trust, r.Signatures[0]));
        Run(vm.ShowSignaturesCommand.ExecuteAsync(null));
        Assert.Equal(SignatureLevel.Good, vm.SignatureStatus);
        Assert.True(Bar.Classes.Contains("good"));
        Snapshot(_window, "61-signatur-bekannt.png");
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        Snapshot(_window, "62-signatur-dunkel.png");

        // Mit eigenen Änderungen passt „unverändert“ nicht mehr zur Ansicht
        Run(vm.Session.Execute(new RotatePagesCommand([0], 90)));
        Assert.Equal(SignatureLevel.Neutral, vm.SignatureStatus);
        Assert.Contains("gehören nicht zum signierten Stand", vm.SignatureText);
        Run(vm.Session.Undo());
        Assert.Equal(SignatureLevel.Good, vm.SignatureStatus);

        _dialogs.SignatureActions.Enqueue(r => new SignatureAction(SignatureActionKind.Distrust, r.Signatures[0]));
        Run(vm.ShowSignaturesCommand.ExecuteAsync(null));
        Assert.Equal(SignatureLevel.Neutral, vm.SignatureStatus);

        vm.CloseSignatureBarCommand.Execute(null);
        Pump();
        Assert.False(Bar.IsVisible);
        Assert.True(vm.HasSignatures); // Menü „Digitale Signaturen …“ bleibt verfügbar
        _tabs.Current = plain;
        Pump();
        Assert.False(Bar.IsVisible);
    }

    [AvaloniaFact]
    public void Broken_signature_is_red_and_rewriting_the_file_removes_the_bar()
    {
        var changed = (byte[])_signed.Clone();
        changed[changed.AsSpan().IndexOf("%PDF-1."u8) + 7] ^= 1; // Versionsziffer im Kopf: weiterhin lesbar
        var vm = Open(changed, "falsch.pdf");
        WaitUntil(() => vm.HasSignatures);
        Assert.Equal(SignatureLevel.Bad, vm.SignatureStatus);
        Assert.True(Bar.Classes.Contains("bad"));
        Snapshot(_window, "63-signatur-ungueltig.png");

        Run(vm.Session.Execute(new RotatePagesCommand([0], 90)));
        Run(vm.SaveCommand.ExecuteAsync(null));
        Assert.Single(_dialogs.Confirms);
        Assert.False(vm.HasSignatures);
        Assert.False(Bar.IsVisible);
    }

    [AvaloniaFact]
    public void Signed_version_opens_in_a_new_tab_without_the_later_additions()
    {
        var vm = Open(TestSigner.Append(_signed), "ergaenzt.pdf");
        WaitUntil(() => vm.HasSignatures);
        Assert.Contains("danach", vm.SignatureText);
        Assert.Equal(90, vm.Session.Pages[0].Rotation);

        _dialogs.SavePaths.Enqueue(_tmp.File("ergaenzt.pdf")); // die offene Datei selbst wird nie ersetzt
        _dialogs.SignatureActions.Enqueue(r => new SignatureAction(SignatureActionKind.SaveVersion, r.Signatures[0]));
        Run(vm.ShowSignaturesCommand.ExecuteAsync(null));
        Assert.Single(_dialogs.Errors);

        _dialogs.SavePaths.Enqueue(_tmp.File("stand.pdf"));
        _dialogs.SignatureActions.Enqueue(r => new SignatureAction(SignatureActionKind.SaveVersion, r.Signatures[0]));
        Run(vm.ShowSignaturesCommand.ExecuteAsync(null));
        Assert.Equal(_signed, File.ReadAllBytes(_tmp.File("stand.pdf")));
        var version = _tabs.Current!;
        Assert.NotSame(vm, version);
        WaitUntil(() => version.HasSignatures);
        Assert.Equal(0, version.Session.Pages[0].Rotation);
        Assert.Equal(SignatureIntegrity.Intact, version.SignatureCheckResult!.Signatures[0].Integrity);
    }

    [AvaloniaFact]
    public void Dialog_offers_trust_only_for_sound_signatures()
    {
        SignatureResult Result(SignatureIntegrity i, SignerTrust t, SignatureProblem p = SignatureProblem.None) => new(i, t, p)
        {
            Signer = "Erika Beispiel", Issuer = "Beispiel CA", Reason = "Freigabe", Fingerprint = new string('A', 64), SignedLength = 1,
            ClaimedTime = new DateTimeOffset(2026, 11, 4, 12, 0, 0, TimeSpan.Zero), ValidFrom = DateTimeOffset.Now.AddYears(-1), ValidTo = DateTimeOffset.Now.AddYears(1),
        };
        string[] Buttons(SignatureResult r)
        {
            var dialog = new SignaturesDialog(new SignatureReport([r], [1, 2]));
            dialog.Window.Show();
            Pump(100);
            var names = dialog.Window.GetVisualDescendants().OfType<Button>().Select(b => b.Name).OfType<string>().Where(n => n.EndsWith('0')).ToArray();
            if (r.Integrity == SignatureIntegrity.Extended) Snapshot(dialog.Window, "64-signatur-details.png");
            dialog.Window.Close();
            return names;
        }
        Assert.Equal(["TrustButton0"], Buttons(Result(SignatureIntegrity.Intact, SignerTrust.Unknown)));
        Assert.Equal(["SaveVersionButton0", "TrustButton0"], Buttons(Result(SignatureIntegrity.Extended, SignerTrust.Unknown)));
        Assert.Equal(["DistrustButton0"], Buttons(Result(SignatureIntegrity.Intact, SignerTrust.User)));
        Assert.Empty(Buttons(Result(SignatureIntegrity.Broken, SignerTrust.Unknown)));
        Assert.Empty(Buttons(Result(SignatureIntegrity.Unverifiable, SignerTrust.Unknown, SignatureProblem.WeakAlgorithm)));
        Assert.Empty(Buttons(Result(SignatureIntegrity.Intact, SignerTrust.Expired)));
        Assert.Empty(Buttons(Result(SignatureIntegrity.Intact, SignerTrust.System)));
    }
}
