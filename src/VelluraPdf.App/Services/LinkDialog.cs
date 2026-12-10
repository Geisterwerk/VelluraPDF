using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.App.ViewModels;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Link“: Ziel eines neuen oder vorhandenen Links – Web-/Mail-Adresse oder Seite im Dokument.</summary>
public sealed class LinkDialog
{
    private readonly LinkDialogOptions _options;
    private readonly Window _window;
    private readonly RadioButton _toWeb, _toPage;
    private readonly TextBox _uri, _page;
    private readonly TextBlock _problem;
    private readonly Button _ok;
    private LinkRequest? _result;

    public LinkDialog(LinkDialogOptions options)
    {
        _options = options;
        _window = DialogService.CreateDialogWindow(Strings.Link_Title, 460);
        var existing = options.Existing;
        bool pageAllowed = !options.IsEncrypted || existing is { Uri: null };

        _toWeb = new RadioButton { Name = "LinkToWeb", Content = Strings.Link_ToWeb, GroupName = "linkTarget", FontWeight = FontWeight.SemiBold };
        _uri = new TextBox { Name = "LinkUri", PlaceholderText = Strings.Link_WebPlaceholder, Text = existing?.Uri ?? "", Margin = new Thickness(28, 0, 0, 0) };
        _toPage = new RadioButton { Name = "LinkToPage", Content = Strings.Link_ToPage, GroupName = "linkTarget", FontWeight = FontWeight.SemiBold, IsEnabled = pageAllowed };
        int initialPage = existing is { Uri: null } e ? e.PageIndex : Math.Min(options.Page + 1, options.PageCount - 1);
        _page = new TextBox { Name = "LinkPage", Width = 80, Text = (initialPage + 1).ToString(CultureInfo.CurrentCulture), IsEnabled = pageAllowed };
        bool web = existing is { Uri: not null } || (existing is null && !pageAllowed);
        _toWeb.IsChecked = web;
        _toPage.IsChecked = !web;

        _problem = new TextBlock { Name = "LinkProblem", FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Color.Parse("#D13438")) };

        _ok = new Button
        {
            Name = "LinkOkButton", Content = existing is null ? Strings.Link_Create : Strings.Link_Apply, MinWidth = 110, Padding = new Thickness(16, 7),
            CornerRadius = new CornerRadius(8), IsDefault = true, HorizontalContentAlignment = HorizontalAlignment.Center,
        };
        _ok.Classes.Add("accent");
        _ok.Click += (_, _) => { if (BuildRequest() is { } r) { _result = r; _window.Close(); } };
        var remove = new Button
        {
            Name = "LinkRemoveButton", Content = Strings.Link_Remove, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            IsVisible = existing is not null,
        };
        remove.Click += (_, _) => { _result = new LinkRequest(null, Remove: true); _window.Close(); };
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
                new TextBlock { Text = Strings.Link_Title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = existing is null ? Strings.Link_IntroNew : Strings.Link_IntroEdit, FontSize = 13, Opacity = 0.8, TextWrapping = TextWrapping.Wrap },
                _toWeb, _uri,
                _toPage,
                new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(28, 0, 0, 0),
                    Children = { _page, new TextBlock { Text = string.Format(Strings.Link_PageOf, options.PageCount), VerticalAlignment = VerticalAlignment.Center, FontSize = 13 } },
                },
                new TextBlock { Text = Strings.Link_EncryptedHint, FontSize = 12.5, Opacity = 0.7, TextWrapping = TextWrapping.Wrap, IsVisible = !pageAllowed },
                _problem,
                buttons,
            },
        };
        _window.KeyDown += (_, e) => { if (e.Key == Key.Escape) _window.Close(); };
        _toWeb.IsCheckedChanged += (_, _) => Update();
        _uri.TextChanged += (_, _) => Update();
        _page.TextChanged += (_, _) => Update();
        _uri.GotFocus += (_, _) => _toWeb.IsChecked = true;
        _page.GotFocus += (_, _) => _toPage.IsChecked = true;
        _window.Opened += (_, _) => (web ? (Control)_uri : _page).Focus();
        Update();
    }

    /// <summary>Für Tests: das Fenster des Dialogs.</summary>
    public Window Window => _window;

    public string Problem => _problem.Text ?? "";

    public async Task<LinkRequest?> ShowAsync(Window owner)
    {
        await _window.ShowDialog(owner);
        return _result;
    }

    /// <summary>Das gewählte Ziel; null, solange die Eingabe nicht passt.</summary>
    public LinkRequest? BuildRequest()
    {
        if (_toWeb.IsChecked == true)
            return MainViewModel.NormalizeUri(_uri.Text ?? "") is { } uri ? new LinkRequest(uri) : null;
        return int.TryParse(_page.Text, NumberStyles.Integer, CultureInfo.CurrentCulture, out int n) && n >= 1 && n <= _options.PageCount
            ? new LinkRequest(null, n - 1) : null;
    }

    private void Update()
    {
        var request = BuildRequest();
        _ok.IsEnabled = request is not null;
        bool typed = _toWeb.IsChecked == true ? !string.IsNullOrWhiteSpace(_uri.Text) : !string.IsNullOrWhiteSpace(_page.Text);
        _problem.Text = request is not null || !typed ? ""
            : _toWeb.IsChecked == true ? Strings.Link_InvalidUri : string.Format(Strings.Link_InvalidPage, _options.PageCount);
        _problem.IsVisible = _problem.Text.Length > 0;
    }
}
