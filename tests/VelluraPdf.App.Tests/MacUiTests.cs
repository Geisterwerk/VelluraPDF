using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Mac-Belegung (⌘ statt Strg) und Titelleiste mit Fensterknöpfen links – hier auf jedem System geprüft.</summary>
public sealed class MacUiTests
{
    /// <summary>Führt den Test ohne await mit Mac-Belegung aus, damit andere Tests sie nicht sehen.</summary>
    private static void OnMac(Action test, bool mac = true)
    {
        bool before = Shortcuts.IsMac;
        Shortcuts.IsMac = mac;
        try { test(); }
        finally { Shortcuts.IsMac = before; }
    }

    private static void WithWindow(Action<MainWindow> test)
    {
        using var session = new DocumentSession<Bitmap>(new PdfiumEngine(), App.ToBitmap);
        var window = new MainWindow { DataContext = new MainViewModel(session), Width = 1280, Height = 860 };
        try
        {
            window.Show();
            Dispatcher.UIThread.RunJobs();
            test(window);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("Öffnen (Strg+O)", "Öffnen (⌘O)")]
    [InlineData("Speichern unter … (Strg+Umschalt+S)", "Speichern unter … (⇧⌘S)")]
    [InlineData("Vergrößern (Strg++)", "Vergrößern (⌘+)")]
    [InlineData("Nächste Seite (Strg+Bild↓)", "Nächste Seite (⌘⇟)")]
    [InlineData("Previous page (Ctrl+PgUp)", "Previous page (⌘⇞)")]
    [InlineData("Save as… (Ctrl+Shift+S)", "Save as… (⇧⌘S)")]
    [InlineData("Umschalt+F3", "Umschalt+F3")]
    public void Texts_show_the_command_key(string text, string expected) => Assert.Equal(expected, Shortcuts.MacText(text));

    [Fact]
    public void No_text_mentions_ctrl_on_the_mac()
    {
        var manager = new Shortcuts.MacResourceManager("VelluraPdf.App.Strings", typeof(Strings).Assembly);
        foreach (var culture in new[] { Language.German, Language.English })
            foreach (System.Collections.DictionaryEntry e in Strings.ResourceManager.GetResourceSet(culture, true, true)!)
                Assert.DoesNotMatch("Strg|Ctrl", manager.GetString((string)e.Key, culture));
    }

    [AvaloniaFact]
    public void Mac_uses_command_and_keeps_the_left_side_free() => OnMac(() => WithWindow(window =>
    {
        Assert.Contains(window.KeyBindings, b => b.Gesture == new KeyGesture(Key.O, KeyModifiers.Meta));
        Assert.DoesNotContain(window.KeyBindings, b => b.Gesture.KeyModifiers.HasFlag(KeyModifiers.Control));

        var bar = window.FindControl<Grid>("TitleBar")!;
        Assert.True(bar.Margin.Left >= 62);                          // rechter Rand des grünen Knopfs
        Assert.Equal(0, bar.ColumnDefinitions[4].ActualWidth);
        window.WindowState = WindowState.FullScreen;                 // Knöpfe ausgeblendet
        Assert.Equal(0, bar.Margin.Left);
        window.WindowState = WindowState.Normal;
        Assert.True(bar.Margin.Left >= 62);

        int tabs = window.Tabs.Items.Count;
        window.KeyPress(Key.T, RawInputModifiers.Control, PhysicalKey.None, null);
        Assert.Equal(tabs, window.Tabs.Items.Count);
        window.KeyPress(Key.T, RawInputModifiers.Meta, PhysicalKey.None, null);
        Assert.Equal(tabs + 1, window.Tabs.Items.Count);
        var current = window.Tabs.Current;
        window.KeyPress(Key.Tab, RawInputModifiers.Control, PhysicalKey.None, null); // ⌘Tab gehört dem System
        Assert.NotEqual(current, window.Tabs.Current);

        var dir = Environment.GetEnvironmentVariable("VELLURA_SNAPSHOT_DIR");
        if (!string.IsNullOrEmpty(dir))
            window.CaptureRenderedFrame()?.Save(Path.Combine(dir, "mac.png"), new PngBitmapEncoderOptions());
    }));

    [AvaloniaFact]
    public void Other_systems_keep_ctrl_and_the_space_on_the_right() => OnMac(mac: false, test: () => WithWindow(window =>
    {
        Assert.Contains(window.KeyBindings, b => b.Gesture == new KeyGesture(Key.O, KeyModifiers.Control));
        var bar = window.FindControl<Grid>("TitleBar")!;
        Assert.Equal(0, bar.Margin.Left);
        Assert.Equal(146, bar.ColumnDefinitions[4].ActualWidth);
    }));

    /// <summary>Der Austausch der Texte greift auf ein erzeugtes privates Feld zu – hier fiele auf, wenn es anders hieße.</summary>
    [AvaloniaFact]
    public void Mac_texts_can_be_switched_on() => OnMac(() =>
    {
        var field = typeof(Strings).GetField("resourceMan", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var before = field.GetValue(null);
        try
        {
            Shortcuts.UseMacTexts();
            Assert.Equal("Öffnen (⌘O)", Strings.Main_OpenTip);
        }
        finally { field.SetValue(null, before); }
    });
}
