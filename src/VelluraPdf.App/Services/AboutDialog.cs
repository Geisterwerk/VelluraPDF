using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using VelluraPdf.App.ViewModels;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Über VelluraPDF“ (Menü ⋮): Version, Laufzeit, Copyright, Projektseite und Lizenzhinweise.</summary>
public sealed class AboutDialog
{
    public Window Window { get; }

    public AboutDialog(AboutViewModel vm)
    {
        Window = DialogService.CreateDialogWindow(Strings.AboutDialog_Title, 460);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 10 };

        // ---------------------------------------------------------------- Kopf: Logo, Name, Version
        using var logoStream = AssetLoader.Open(new Uri("avares://VelluraPDF/Assets/vellura.png"));
        var logo = new Image { Source = new Bitmap(logoStream), Width = 64, Height = 64, VerticalAlignment = VerticalAlignment.Top };
        var title = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        title.Children.Add(new TextBlock { Text = "VelluraPDF", FontSize = 20, FontWeight = FontWeight.SemiBold });
        title.Children.Add(new SelectableTextBlock { Name = "VersionText", Text = vm.VersionText, FontSize = 14 });
        title.Children.Add(Subtle("PlatformText", vm.Platform));
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 4) };
        logo.Margin = new Thickness(0, 0, 16, 0);
        DockPanel.SetDock(logo, Dock.Left);
        head.Children.Add(logo);
        head.Children.Add(title);
        body.Children.Add(head);

        if (vm.UpdateText is { } update)
        {
            var hint = new TextBlock { Name = "AboutUpdateText", Text = update, FontSize = 13.5, FontWeight = FontWeight.SemiBold };
            hint.Bind(TextBlock.ForegroundProperty, hint.GetResourceObservable("AccentBrush"));
            body.Children.Add(hint);
        }

        body.Children.Add(Text(Strings.AboutDialog_Tagline));
        body.Children.Add(Text(string.Format(Strings.AboutDialog_License, vm.Copyright)));
        body.Children.Add(Subtle("LicenseText", Strings.AboutDialog_ThirdParty));

        // ---------------------------------------------------------------- Knöpfe
        var project = SmallButton("ProjectButton", Strings.AboutDialog_ProjectPage);
        project.Click += (_, _) => vm.OpenProjectPageCommand.Execute(null);
        ToolTip.SetTip(project, AboutViewModel.ProjectPage);
        var licenses = SmallButton("LicensesButton", Strings.AboutDialog_Licenses);
        licenses.Click += (_, _) => vm.OpenLicensesCommand.Execute(null);
        ToolTip.SetTip(licenses, Strings.AboutDialog_LicensesTip);
        var copy = SmallButton("CopyButton", Strings.AboutDialog_Copy);
        ToolTip.SetTip(copy, Strings.AboutDialog_CopyTip);
        copy.Click += async (_, _) =>
        {
            await vm.CopyDetailsCommand.ExecuteAsync(null);
            copy.Content = Strings.AboutDialog_Copied;
        };

        var close = new Button
        {
            Name = "CloseButton", Content = Strings.Common_Close, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, IsCancel = true,
        };
        close.Classes.Add("accent");
        close.Click += (_, _) => Window.Close();

        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        left.Children.Add(project);
        left.Children.Add(licenses);
        left.Children.Add(copy);
        var buttons = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
        DockPanel.SetDock(close, Dock.Right);
        buttons.Children.Add(close);
        buttons.Children.Add(left);
        body.Children.Add(buttons);

        Window.Content = body;
        Window.KeyDown += (_, e) => { if (e.Key == Key.Escape) Window.Close(); };
        Window.Opened += (_, _) => close.Focus();
    }

    private static TextBlock Text(string text) =>
        new() { Text = text, FontSize = 13.5, LineHeight = 20, TextWrapping = TextWrapping.Wrap };

    private static TextBlock Subtle(string name, string text)
    {
        var t = new TextBlock { Name = name, Text = text, FontSize = 12.5, LineHeight = 18, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("SubtleTextBrush"));
        return t;
    }

    private static Button SmallButton(string name, string text) =>
        new() { Name = name, Content = text, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(6), FontSize = 13 };
}
