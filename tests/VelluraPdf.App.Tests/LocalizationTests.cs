using System.Collections;
using System.Globalization;
using System.Resources;
using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.LogicalTree;
using Avalonia.Media.Imaging;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Deutsch/Englisch: Vollständigkeit der Übersetzungen, Sprachwahl und englische Oberfläche.</summary>
public sealed partial class LocalizationTests
{
    public static TheoryData<string> Resources => new()
    {
        "VelluraPdf.App.Strings",
        "VelluraPdf.Core.Strings",
        "VelluraPdf.Engine.Strings",
    };

    private static ResourceManager Manager(string baseName) => baseName switch
    {
        "VelluraPdf.App.Strings" => new ResourceManager(baseName, typeof(App).Assembly),
        "VelluraPdf.Core.Strings" => new ResourceManager(baseName, typeof(DocumentSession<>).Assembly),
        _ => new ResourceManager(baseName, typeof(PdfiumEngine).Assembly),
    };

    private static Dictionary<string, string> Read(ResourceManager rm, CultureInfo culture) =>
        rm.GetResourceSet(culture, createIfNotExists: true, tryParents: false)!
            .Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex Placeholder();

    private static string[] Placeholders(string s) => [.. Placeholder().Matches(s).Select(m => m.Groups[1].Value).Distinct().Order()];

    [Theory]
    [MemberData(nameof(Resources))]
    public void Every_german_text_has_an_english_translation_with_the_same_placeholders(string baseName)
    {
        var rm = Manager(baseName);
        var de = Read(rm, CultureInfo.InvariantCulture);
        var en = Read(rm, CultureInfo.GetCultureInfo("en"));
        Assert.NotEmpty(de);
        Assert.Empty(de.Keys.Except(en.Keys));
        Assert.Empty(en.Keys.Except(de.Keys));
        foreach (var (key, text) in de)
        {
            Assert.False(string.IsNullOrWhiteSpace(en[key]), $"{key}: englischer Text fehlt");
            Assert.True(Placeholders(text).SequenceEqual(Placeholders(en[key])), $"{key}: Platzhalter weichen ab");
        }
    }

    [Theory]
    [InlineData(UiLanguage.German, "en-US", "de-DE")]
    [InlineData(UiLanguage.English, "de-DE", "en-US")]
    [InlineData(UiLanguage.System, "de-AT", "de-DE")]
    [InlineData(UiLanguage.System, "en-GB", "en-US")]
    [InlineData(UiLanguage.System, "fr-FR", "en-US")]
    public void Language_choice_resolves_to_german_or_english(UiLanguage choice, string system, string expected) =>
        Assert.Equal(expected, Language.Resolve(choice, CultureInfo.GetCultureInfo(system)).Name);

    [Fact]
    public void Language_is_stored_and_unknown_values_fall_back_to_system()
    {
        using var tmp = new TempDir();
        var path = tmp.File("settings.json");
        new SettingsStore(path).Update(s => s with { Language = UiLanguage.English });
        Assert.Equal(UiLanguage.English, new SettingsStore(path).Current.Language);

        File.WriteAllText(path, """{ "Language": 42 }""");
        Assert.Equal(UiLanguage.System, new SettingsStore(path).Current.Language);
    }

    /// <summary>Dieselbe Oberfläche mit englischer Sprache gebaut zeigt englische Texte (Ressourcen werden gefunden).</summary>
    [AvaloniaFact]
    public void Settings_dialog_is_english_when_the_ui_language_is_english()
    {
        using var session = new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap);
        var vm = new MainViewModel(session);
        // Statische Listen (Farben, Stempel) einmal deutsch anlegen – die übrigen Tests erwarten sie so
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MainViewModel).TypeHandle);
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = Language.English;             // nur dieser Thread, ohne await dazwischen
        try
        {
            var dialog = new SettingsDialog(new SettingsViewModel(vm));
            Assert.Equal("Settings", dialog.Window.Title);
            Assert.Equal("Close", dialog.Window.Named<Button>("CloseButton")!.Content);
        }
        finally
        {
            CultureInfo.CurrentUICulture = before;
        }
        Assert.Equal("Einstellungen", new SettingsDialog(new SettingsViewModel(vm)).Window.Title);
    }

    /// <summary>Das Hauptfenster auf Englisch: kein sichtbarer Text, Tooltip oder Menüpunkt mit Umlaut übrig.</summary>
    [AvaloniaFact]
    public void Main_window_has_no_german_text_left_in_english()
    {
        using var session = new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap);
        // Statische Listen (Farben, Stempel) einmal deutsch anlegen – die übrigen Tests erwarten sie so
        System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MainViewModel).TypeHandle);
        var before = CultureInfo.CurrentUICulture;
        CultureInfo.CurrentUICulture = Language.English;             // nur dieser Thread, ohne await dazwischen
        var vm = new MainViewModel(session);
        var window = new Views.MainWindow { DataContext = vm, Width = 1280, Height = 860 };
        try
        {
            window.Show();
            var texts = new List<string>();
            void Collect(object? o)
            {
                switch (o)
                {
                    case string s: texts.Add(s); break;
                    case TextBlock t: texts.Add(t.Text ?? ""); break;
                }
            }
            foreach (var c in window.GetLogicalDescendants().OfType<Control>())
            {
                Collect(c);
                Collect(ToolTip.GetTip(c));
                if (c is MenuItem m) Collect(m.Header);
                if (c is ContentControl cc) Collect(cc.Content);
                if (c is TextBox box) Collect(box.PlaceholderText);
            }
            Assert.NotEmpty(texts);
            Assert.Empty(texts.Where(t => t.IndexOfAny(['ä', 'ö', 'ü', 'Ä', 'Ö', 'Ü', 'ß']) >= 0));
        }
        finally
        {
            window.Close();
            CultureInfo.CurrentUICulture = before;
        }
    }

    /// <summary>Der Öffnen-Dialog bietet Bilder an, wenn der Titel das Kennwort enthält – auch auf Englisch.</summary>
    [Fact]
    public void Open_dialog_titles_mark_image_dialogs_in_both_languages()
    {
        foreach (var culture in new[] { Language.German, Language.English })
        {
            bool Marked(string key) => Strings.ResourceManager.GetString(key, culture)!
                .Contains(Strings.ResourceManager.GetString("Dialog_ImageTitleMarker", culture)!, StringComparison.OrdinalIgnoreCase);
            Assert.True(Marked("Doc_OpenTitle"), culture.Name);
            Assert.True(Marked("Doc_InsertTitle"), culture.Name);
            Assert.False(Marked("Doc_CompareTitle"), culture.Name);
        }
    }

    [AvaloniaFact]
    public void Choosing_another_language_shows_the_restart_hint()
    {
        var old = MainViewModel.Settings;
        MainViewModel.Settings = new SettingsStore();
        var startup = SettingsViewModel.StartupCulture;
        SettingsViewModel.StartupCulture = Language.German;          // Tests laufen deutsch
        using var session = new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap);
        try
        {
            var settings = new SettingsViewModel(new MainViewModel(session));
            Assert.False(settings.LanguageNeedsRestart);
            settings.Language = UiLanguage.English;
            Assert.True(settings.LanguageNeedsRestart);
            Assert.Equal(UiLanguage.English, MainViewModel.Settings.Current.Language);
            settings.Language = UiLanguage.German;
            Assert.False(settings.LanguageNeedsRestart);
        }
        finally
        {
            MainViewModel.Settings = old;
            SettingsViewModel.StartupCulture = startup;
        }
    }
}
