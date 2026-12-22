using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

public enum SignatureActionKind { Trust, Distrust, SaveVersion }

/// <summary>Was im Dialog „Digitale Signaturen“ gewählt wurde; ausgeführt wird es vom ViewModel.</summary>
public sealed record SignatureAction(SignatureActionKind Kind, SignatureResult Signature);

/// <summary>Dialog „Digitale Signaturen“: je Signatur zwei getrennte Antworten – unverändert? und wer? –, darunter die Angaben.</summary>
public sealed class SignaturesDialog
{
    private SignatureAction? _result;

    public Window Window { get; }

    public SignaturesDialog(SignatureReport report)
    {
        Window = DialogService.CreateDialogWindow(Strings.Sig_Title, 600);
        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = Strings.Sig_Title, FontSize = 17, FontWeight = FontWeight.SemiBold });

        var list = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 12, 0) };
        for (int i = 0; i < report.Signatures.Count; i++) list.Children.Add(Card(report, report.Signatures[i], i));
        body.Children.Add(new ScrollViewer { Content = list, MaxHeight = 520, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled });
        body.Children.Add(new TextBlock { Text = Strings.Sig_Footer, FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, LineHeight = 17 });

        var close = Button("CloseButton", Strings.Common_Close);
        close.MinWidth = 96;
        close.Padding = new Thickness(16, 7);
        close.HorizontalAlignment = HorizontalAlignment.Right;
        close.Classes.Add("accent");
        close.IsDefault = close.IsCancel = true;
        close.Click += (_, _) => Window.Close();
        body.Children.Add(close);

        Window.Content = body;
        Window.KeyDown += (_, e) => { if (e.Key == Key.Escape) Window.Close(); };
        Window.Opened += (_, _) => close.Focus();
    }

    public async Task<SignatureAction?> ShowAsync(Window owner)
    {
        await Window.ShowDialog(owner);
        return _result;
    }

    private Border Card(SignatureReport report, SignatureResult s, int index)
    {
        var stack = new StackPanel { Spacing = 6 };
        stack.Children.Add(new TextBlock
        {
            Name = $"SignatureName{index}", FontSize = 14.5, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap,
            Text = s.IsTimestamp ? Strings.Sig_Timestamp : s.Signer.Length > 0 ? s.Signer : string.Format(Strings.Sig_Number, index + 1),
        });
        stack.Children.Add(Line($"SignatureIntegrity{index}", IntegrityText(s), s.Integrity == SignatureIntegrity.Broken ? "error" : s.Integrity == SignatureIntegrity.Intact ? "success" : null));
        // Wem das Zertifikat gehört, ist nur von Belang, wenn die Signatur selbst stimmt.
        if (s.Integrity is SignatureIntegrity.Intact or SignatureIntegrity.Extended)
            stack.Children.Add(Line($"SignatureTrust{index}", TrustText(s), s.IsTrusted ? "success" : null));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("150,*"), RowSpacing = 4, Margin = new Thickness(0, 6, 0, 0) };
        if (s.IsTimestamp) Row(grid, Strings.Sig_StampedBy, s.Signer);
        Row(grid, Strings.Sig_Issuer, s.Issuer);
        if (!s.IsTimestamp && s.ClaimedTime is { } claimed) Row(grid, Strings.Sig_ClaimedTime, MainViewModel.FormatDate(claimed));
        if (s.StampedTime is { } stamped)
            Row(grid, Strings.Sig_StampedTime, MainViewModel.FormatDate(stamped) + (s.IsTimestamp || s.StampedBy.Length == 0 ? "" : $" ({s.StampedBy})"));
        Row(grid, Strings.Sig_Reason, s.Reason);
        if (s.ValidFrom is { } from && s.ValidTo is { } to) Row(grid, Strings.Sig_Validity, $"{from.LocalDateTime:d} – {to.LocalDateTime:d}");
        if (s.Fingerprint.Length > 0) Row(grid, Strings.Sig_Fingerprint, MainViewModel.GroupFingerprint(s.Fingerprint));
        if (grid.Children.Count > 0) stack.Children.Add(grid);

        var buttons = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        void Add(string name, string text, SignatureActionKind kind)
        {
            var b = Button(name + index, text);
            b.Margin = new Thickness(0, 0, 8, 0);
            b.Click += (_, _) => { _result = new SignatureAction(kind, s); Window.Close(); };
            buttons.Children.Add(b);
        }
        if (report.SignedVersion(s) is not null) Add("SaveVersionButton", Strings.Sig_SaveVersionButton, SignatureActionKind.SaveVersion);
        if (s.Trust == SignerTrust.User) Add("DistrustButton", Strings.Sig_Distrust, SignatureActionKind.Distrust);
        // Vertrauen nur anbieten, wenn die Signatur stimmt und das Zertifikat noch gilt.
        else if (s is { Trust: SignerTrust.Unknown, Fingerprint.Length: > 0, Integrity: SignatureIntegrity.Intact or SignatureIntegrity.Extended })
            Add("TrustButton", Strings.Sig_Trust, SignatureActionKind.Trust);
        if (buttons.Children.Count > 0) stack.Children.Add(buttons);

        var card = new Border { CornerRadius = new CornerRadius(10), Padding = new Thickness(16, 14), Child = stack };
        card.Bind(Border.BackgroundProperty, card.GetResourceObservable("HoverBrush"));
        return card;
    }

    private static string IntegrityText(SignatureResult s) => s.Integrity switch
    {
        SignatureIntegrity.Intact => Strings.Sig_Intact,
        SignatureIntegrity.Extended => Strings.Sig_Extended,
        SignatureIntegrity.Broken => Strings.Sig_Broken,
        _ => Strings.Sig_Unverifiable + " " + s.Problem switch
        {
            SignatureProblem.UnsupportedFormat => Strings.Sig_ProblemFormat,
            SignatureProblem.WeakAlgorithm => Strings.Sig_ProblemWeak,
            SignatureProblem.UnsupportedKey => Strings.Sig_ProblemKey,
            SignatureProblem.FileTooLarge => Strings.Sig_ProblemSize,
            _ => Strings.Sig_ProblemStructure,
        },
    };

    private static string TrustText(SignatureResult s) => s.Trust switch
    {
        SignerTrust.System => Strings.Sig_TrustSystem,
        SignerTrust.User => Strings.Sig_TrustUser,
        SignerTrust.Expired => Strings.Sig_TrustExpired,
        _ => Strings.Sig_TrustUnknown,
    };

    private static TextBlock Line(string name, string text, string? style)
    {
        var t = new TextBlock { Name = name, Text = text, FontSize = 13.5, TextWrapping = TextWrapping.Wrap, LineHeight = 19 };
        if (style is not null) t.Classes.Add(style);
        return t;
    }

    private static void Row(Grid grid, string label, string value)
    {
        if (value.Length == 0) return;
        int row = grid.RowDefinitions.Count;
        grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = new TextBlock { Text = label, FontSize = 12.5, Opacity = 0.75 };
        var v = new SelectableTextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 1);
        grid.Children.Add(l);
        grid.Children.Add(v);
    }

    private static Button Button(string name, string text) =>
        new() { Name = name, Content = text, FontSize = 13, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(8), HorizontalContentAlignment = HorizontalAlignment.Center };
}
