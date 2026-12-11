using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.Engine;

namespace VelluraPdf.App.Services;

/// <summary>
/// Dialog „Mit Passwort schützen“: Passwort zum Öffnen und/oder Einschränkungen (Drucken, Kopieren, Ändern) mit
/// Berechtigungspasswort; bei einem geschützten Dokument zusätzlich „Schutz entfernen“.
/// </summary>
public sealed class ProtectDialog
{
    /// <summary>Wie PdfEncryptor: längere Passwörter (UTF-8) liest nicht jedes Programm gleich.</summary>
    private const int MaxPasswordBytes = 127;

    private readonly Window _window;
    private readonly CheckBox _useOpen, _useRestrict, _print, _copy, _modify;
    private readonly TextBox _open, _openRepeat, _owner, _ownerRepeat;
    private readonly StackPanel _openPanel, _restrictPanel;
    private readonly TextBlock _problem;
    private readonly Button _ok;
    private ProtectRequest? _result;

    public ProtectDialog(ProtectDialogOptions options)
    {
        _window = DialogService.CreateDialogWindow(Strings.Protect_Title, 520);

        _useOpen = new CheckBox { Name = "ProtectUseOpen", Content = Strings.Protect_UseOpen, IsChecked = true, FontWeight = FontWeight.SemiBold };
        _open = PasswordBox("ProtectOpen", Strings.Protect_Password);
        _openRepeat = PasswordBox("ProtectOpenRepeat", Strings.Protect_Repeat);
        _openPanel = Indented(Strings.Protect_OpenHint, _open, _openRepeat);

        _useRestrict = new CheckBox { Name = "ProtectUseRestrict", Content = Strings.Protect_UseRestrict, FontWeight = FontWeight.SemiBold };
        var allowed = options.Permissions;
        bool restricted = options.IsEncrypted && allowed != PdfPermissions.All;
        _useRestrict.IsChecked = restricted;
        _print = new CheckBox { Name = "ProtectAllowPrint", Content = Strings.Protect_AllowPrint, IsChecked = !restricted || allowed.HasFlag(PdfPermissions.Print) };
        _copy = new CheckBox { Name = "ProtectAllowCopy", Content = Strings.Protect_AllowCopy, IsChecked = !restricted || allowed.HasFlag(PdfPermissions.Copy) };
        _modify = new CheckBox { Name = "ProtectAllowModify", Content = Strings.Protect_AllowModify, IsChecked = !restricted || allowed.HasFlag(PdfPermissions.Modify) };
        _owner = PasswordBox("ProtectOwner", Strings.Protect_OwnerPassword);
        _ownerRepeat = PasswordBox("ProtectOwnerRepeat", Strings.Protect_Repeat);
        _restrictPanel = Indented(Strings.Protect_RestrictHint, _print, _copy, _modify, _owner, _ownerRepeat);

        _problem = new TextBlock
        {
            Name = "ProtectProblem", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D13438")),
        };

        _ok = new Button
        {
            Name = "ProtectButton", Content = Strings.Protect_Button, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { if (BuildProtection() is { } p) { _result = new ProtectRequest(p); _window.Close(); } };
        var remove = new Button
        {
            Name = "RemoveProtectionButton", Content = Strings.Protect_Remove, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsVisible = options.IsEncrypted,
        };
        remove.Click += (_, _) => { _result = new ProtectRequest(null); _window.Close(); };
        var cancel = new Button
        {
            Content = Strings.Common_Cancel, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsCancel = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        cancel.Click += (_, _) => _window.Close();

        var buttons = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        DockPanel.SetDock(remove, Dock.Left);
        buttons.Children.Add(remove);
        buttons.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { _ok, cancel } });

        _window.Content = new StackPanel
        {
            Margin = new Thickness(24, 22, 24, 20), Spacing = 12,
            Children =
            {
                new TextBlock { Text = Strings.Protect_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock
                {
                    Text = string.Format(options.IsEncrypted ? Strings.Protect_IntroChange : Strings.Protect_Intro, options.FileName),
                    FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap,
                },
                _useOpen, _openPanel,
                _useRestrict, _restrictPanel,
                _problem,
                buttons,
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        foreach (var c in new[] { _useOpen, _useRestrict, _print, _copy, _modify }) c.IsCheckedChanged += (_, _) => Update();
        foreach (var t in new[] { _open, _openRepeat, _owner, _ownerRepeat }) t.TextChanged += (_, _) => Update();
        _window.Opened += (_, _) => _open.Focus();
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public async Task<ProtectRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    /// <summary>Der eingestellte Schutz; null, solange etwas fehlt oder nicht passt (Grund in <see cref="Problem"/>).</summary>
    public PdfProtection? BuildProtection() => Check() is null
        ? new PdfProtection(
            _useOpen.IsChecked == true ? _open.Text : null,
            _useRestrict.IsChecked == true ? _owner.Text : null,
            _useRestrict.IsChecked != true ? PdfPermissions.All
                : (_print.IsChecked == true ? PdfPermissions.Print : 0)
                | (_copy.IsChecked == true ? PdfPermissions.Copy : 0)
                | (_modify.IsChecked == true ? PdfPermissions.Modify : 0))
        : null;

    /// <summary>Warum noch nicht geschützt werden kann (leer = alles in Ordnung, aber noch nichts eingegeben).</summary>
    public string Problem => _problem.Text ?? "";

    private void Update()
    {
        _openPanel.IsVisible = _useOpen.IsChecked == true;
        _restrictPanel.IsVisible = _useRestrict.IsChecked == true;
        var problem = Check();
        _ok.IsEnabled = problem is null;
        _problem.Text = problem ?? "";
        _problem.IsVisible = !string.IsNullOrEmpty(problem);
    }

    /// <summary>null = in Ordnung; "" = noch unvollständig (ohne Meldung); sonst die Meldung.</summary>
    private string? Check()
    {
        bool useOpen = _useOpen.IsChecked == true, useRestrict = _useRestrict.IsChecked == true;
        if (!useOpen && !useRestrict) return "";
        if (useOpen)
        {
            var pw = _open.Text ?? "";
            if (pw.Length == 0) return "";
            if (Encoding.UTF8.GetByteCount(pw) > MaxPasswordBytes) return Strings.Protect_TooLong;
            if (string.IsNullOrEmpty(_openRepeat.Text)) return "";
            if (_openRepeat.Text != pw) return Strings.Protect_Mismatch;
        }
        if (useRestrict)
        {
            var pw = _owner.Text ?? "";
            if (pw.Length == 0) return "";
            if (Encoding.UTF8.GetByteCount(pw) > MaxPasswordBytes) return Strings.Protect_TooLong;
            if (string.IsNullOrEmpty(_ownerRepeat.Text)) return "";
            if (_ownerRepeat.Text != pw) return Strings.Protect_Mismatch;
            // Gleiches Passwort: Wer öffnen darf, hätte sonst auch alle Rechte.
            if (useOpen && pw == _open.Text) return Strings.Protect_SamePassword;
        }
        return null;
    }

    internal static TextBox PasswordBox(string name, string placeholder) => new()
    {
        Name = name, PasswordChar = '•', PlaceholderText = placeholder, RevealPassword = false, Classes = { "revealPasswordButton" },
    };

    private static StackPanel Indented(string hint, params Control[] children)
    {
        var panel = new StackPanel { Spacing = 8, Margin = new Thickness(28, -4, 0, 4) };
        panel.Children.Add(new TextBlock { Text = hint, FontSize = 12.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap });
        foreach (var c in children) panel.Children.Add(c);
        return panel;
    }
}
