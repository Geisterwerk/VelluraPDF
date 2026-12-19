using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Core;

namespace VelluraPdf.App.Services;

/// <summary>Dialog „Einstellungen“: Änderungen gelten sofort, „Schließen“ beendet ihn.</summary>
public sealed class SettingsDialog
{
    private readonly SettingsViewModel _vm;
    private readonly List<Action> _refresh = [];

    public Window Window { get; }

    public SettingsDialog(SettingsViewModel vm)
    {
        _vm = vm;
        Window = DialogService.CreateDialogWindow(Strings.Settings_Title, 520);

        var body = new StackPanel { Margin = new Thickness(24, 22, 24, 20), Spacing = 10 };
        body.Children.Add(new TextBlock { Text = Strings.Settings_Title, FontSize = 17, FontWeight = FontWeight.SemiBold });

        // ---------------------------------------------------------------- Darstellung
        body.Children.Add(Section(Strings.Settings_SectionAppearance));
        body.Children.Add(Row(Strings.Settings_Theme, Segments("Theme",
            [("System", Strings.Settings_LikeSystem, ThemeChoice.System), ("Light", Strings.Settings_ThemeLight, ThemeChoice.Light), ("Dark", Strings.Settings_ThemeDark, ThemeChoice.Dark)],
            () => _vm.Theme, v => _vm.Theme = v)));
        body.Children.Add(Row(Strings.Settings_OpenZoom, Segments("Zoom",
            [("Width", Strings.Settings_ZoomPageWidth, OpenZoom.PageWidth), ("Page", Strings.Settings_ZoomWholePage, OpenZoom.WholePage), ("Actual", Strings.Settings_ZoomActual, OpenZoom.ActualSize)],
            () => _vm.OpenZoom, v => _vm.OpenZoom = v)));
        body.Children.Add(Row(Strings.Settings_OpenSidebar, Segments("Sidebar",
            [("Contents", Strings.Settings_SidebarContents, OpenSidebar.Contents), ("Pages", Strings.Settings_SidebarPages, OpenSidebar.Pages)],
            () => _vm.OpenSidebar, v => _vm.OpenSidebar = v)));
        body.Children.Add(Subtle(Strings.Settings_OpenSidebarHint));
        // Sprachnamen stehen immer in der eigenen Sprache
        body.Children.Add(Row(Strings.Settings_Language, Segments("Language",
            [("System", Strings.Settings_LikeSystem, UiLanguage.System), ("German", "Deutsch", UiLanguage.German), ("English", "English", UiLanguage.English)],
            () => _vm.Language, v => _vm.Language = v)));
        var restartHint = Subtle(Strings.Settings_LanguageRestartHint);
        restartHint.Name = "LanguageRestartHint";
        _refresh.Add(() => restartHint.IsVisible = _vm.LanguageNeedsRestart);
        body.Children.Add(restartHint);

        // ---------------------------------------------------------------- Start
        if (vm.CanRestoreSession || vm.CanSetDefaultApp) body.Children.Add(Section(Strings.Settings_SectionStartup));
        if (vm.CanRestoreSession)
            body.Children.Add(Check("RestoreSessionBox", Strings.Settings_RestoreSession,
                () => _vm.RestoreSessionOnStart, v => _vm.RestoreSessionOnStart = v));
        if (vm.CanSetDefaultApp)
        {
            if (vm.IsDefaultPdfApp)
                body.Children.Add(new TextBlock { Text = Strings.Settings_IsDefaultApp, FontSize = 13.5 });
            else
            {
                var makeDefault = DataButton("MakeDefaultButton", Strings.Settings_MakeDefault);
                makeDefault.Click += (_, _) => _vm.MakeDefaultCommand.Execute(null);
                body.Children.Add(DataRow(() => Strings.Settings_NotDefaultApp, makeDefault, () => { }));
            }
        }

        // ---------------------------------------------------------------- Anmerkungen
        body.Children.Add(Section(Strings.Settings_SectionAnnotations));
        body.Children.Add(Check("StampDateBox", Strings.Settings_StampWithDate,
            () => _vm.StampWithDate, v => _vm.StampWithDate = v));

        // ---------------------------------------------------------------- Updates
        if (vm.CanCheckForUpdates)
        {
            body.Children.Add(Section(Strings.Settings_SectionUpdates));
            body.Children.Add(Check("UpdateCheckBox", Strings.Settings_CheckForUpdates,
                () => _vm.CheckForUpdates, v => _vm.CheckForUpdates = v));
            var checkNow = DataButton("CheckUpdateButton", Strings.Settings_CheckNow);
            checkNow.Click += async (_, _) =>
            {
                checkNow.IsEnabled = false;
                Refresh();
                await _vm.CheckNowCommand.ExecuteAsync(null);
                checkNow.IsEnabled = true;
                Refresh();
            };
            body.Children.Add(DataRow(() => _vm.UpdateStatus, checkNow, () => { }));
        }

        // ---------------------------------------------------------------- Daten
        body.Children.Add(Section(Strings.Settings_SectionData));
        body.Children.Add(Subtle(Strings.Settings_DataLocalOnly));
        var clearRecent = DataButton("ClearRecentButton", Strings.Settings_ClearRecent);
        clearRecent.Click += (_, _) => { _vm.ClearRecentCommand.Execute(null); Refresh(); };
        body.Children.Add(DataRow(() => _vm.RecentCount switch
        {
            0 => Strings.Settings_RecentNone,
            1 => Strings.Settings_RecentOne,
            var n => string.Format(Strings.Settings_RecentMany, n),
        }, clearRecent, () => clearRecent.IsEnabled = _vm.RecentCount > 0));
        var deleteSignatures = DataButton("DeleteSignaturesButton", Strings.Common_Delete);
        deleteSignatures.Click += (_, _) => { _vm.DeleteSignaturesCommand.Execute(null); Refresh(); };
        body.Children.Add(DataRow(() => _vm.SignatureCount switch
        {
            0 => Strings.Settings_SignaturesNone,
            1 => Strings.Settings_SignaturesOne,
            var n => string.Format(Strings.Settings_SignaturesMany, n),
        }, deleteSignatures, () =>
        {
            deleteSignatures.IsEnabled = _vm.SignatureCount > 0;
            deleteSignatures.Content = _vm.DeleteSignaturesArmed ? Strings.Settings_ReallyDelete : Strings.Common_Delete;
        }));

        var close = new Button
        {
            Name = "CloseButton", Content = Strings.Common_Close, MinWidth = 96, Padding = new Thickness(16, 7), CornerRadius = new CornerRadius(8),
            HorizontalContentAlignment = HorizontalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right,
            IsDefault = true, IsCancel = true, Margin = new Thickness(0, 12, 0, 0),
        };
        close.Classes.Add("accent");
        close.Click += (_, _) => Window.Close();
        body.Children.Add(close);

        Window.Content = body;
        Window.KeyDown += (_, e) => { if (e.Key == Key.Escape) Window.Close(); };
        vm.CloseRequested += Window.Close;
        Window.Closed += (_, _) => vm.CloseRequested -= Window.Close;
        Window.Opened += (_, _) => close.Focus();
        Refresh();
    }

    private void Refresh()
    {
        foreach (var r in _refresh) r();
    }

    private static TextBlock Section(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 13, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 8, 0, 0) };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("AccentBrush"));
        return t;
    }

    private static TextBlock Subtle(string text)
    {
        var t = new TextBlock { Text = text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
        t.Bind(TextBlock.ForegroundProperty, t.GetResourceObservable("SubtleTextBrush"));
        return t;
    }

    private static Control Row(string label, Control content)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("170,*") };
        var l = new TextBlock { Text = label, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(content, 1);
        grid.Children.Add(l);
        grid.Children.Add(content);
        return grid;
    }

    /// <summary>Gruppe von Knöpfen, von denen genau einer aktiv ist.</summary>
    private Control Segments<T>(string prefix, (string Name, string Text, T Value)[] options, Func<T> get, Action<T> set)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
        foreach (var (name, text, value) in options)
        {
            var b = new Button { Name = prefix + name, Content = text, FontSize = 13 };
            b.Classes.Add("seg");
            b.Click += (_, _) => { set(value); Refresh(); };
            _refresh.Add(() => b.Classes.Set("active", EqualityComparer<T>.Default.Equals(get(), value)));
            panel.Children.Add(b);
        }
        return panel;
    }

    private CheckBox Check(string name, string text, Func<bool> get, Action<bool> set)
    {
        var box = new CheckBox { Name = name, Content = text, FontSize = 13.5 };
        box.IsCheckedChanged += (_, _) => { if (box.IsChecked is bool v && v != get()) set(v); };
        _refresh.Add(() => box.IsChecked = get());
        return box;
    }

    private static Button DataButton(string name, string text)
    {
        var b = new Button { Name = name, Content = text, Padding = new Thickness(12, 4), CornerRadius = new CornerRadius(6), MinWidth = 90, HorizontalContentAlignment = HorizontalAlignment.Center };
        return b;
    }

    private Control DataRow(Func<string> text, Button button, Action refreshButton)
    {
        var label = new TextBlock { FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center };
        _refresh.Add(() => { label.Text = text(); refreshButton(); });
        var row = new DockPanel();
        DockPanel.SetDock(button, Dock.Right);
        row.Children.Add(button);
        row.Children.Add(label);
        return row;
    }
}
