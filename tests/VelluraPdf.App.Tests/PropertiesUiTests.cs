using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VelluraPdf.App.Services;
using VelluraPdf.App.ViewModels;
using VelluraPdf.App.Views;
using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;
using VelluraPdf.Tests;

namespace VelluraPdf.App.Tests;

/// <summary>Dialog „Dokumenteigenschaften“: anzeigen, ändern, rückgängig, Metadaten entfernen (Headless).</summary>
public sealed class PropertiesUiTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<Bitmap> _session = new(new PdfiumEngine(), App.ToBitmap);
    private readonly MainViewModel _vm;
    private readonly MainWindow _window;
    private readonly FakeDialogs _dialogs = new();

    public PropertiesUiTests()
    {
        _vm = new MainViewModel(_session);
        _window = new MainWindow { DataContext = _vm, Width = 1280, Height = 860 };
        _window.Show();
        _vm.Dialogs = _dialogs;
    }

    public void Dispose()
    {
        _session.History.Clear();
        _window.Close();
        _session.Dispose();
        _tmp.Dispose();
    }

    private static void Pump(int ms = 100)
    {
        var end = DateTime.UtcNow.AddMilliseconds(ms);
        do
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(5);
        } while (DateTime.UtcNow < end);
    }

    private static void WaitUntil(Func<bool> condition, int timeoutMs = 10_000)
    {
        var end = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > end) throw new TimeoutException("Bedingung nicht erfüllt");
            Pump(10);
        }
    }

    private void Open(string path)
    {
        _ = _vm.OpenFileAsync(path);
        WaitUntil(() => _vm.HasDocument);
        Pump(100);
    }

    private DocumentInfo Info()
    {
        var task = _session.GetInfoAsync();
        WaitUntil(() => task.IsCompleted);
        return task.Result!.Value.Info;
    }

    [AvaloniaFact]
    public void Ctrl_D_shows_properties_and_changes_can_be_undone()
    {
        Open(TestPdf.Create(_tmp.File("bericht.pdf"), pages: 3));
        _dialogs.OnProperties = info => new PropertiesChoice(info with { Title = "Quartalsbericht", Author = "Team" });

        _window.KeyPress(Key.D, RawInputModifiers.Control, PhysicalKey.None, null);
        WaitUntil(() => _vm.IsDirty);

        var (shown, facts, canEdit) = Assert.Single(_dialogs.PropertiesShown);
        Assert.True(canEdit);
        Assert.Equal("", shown.Title);
        Assert.Equal("bericht.pdf", facts.FileName);
        Assert.Equal(3, facts.PageCount);
        Assert.Equal("1.4", facts.PdfVersion);
        Assert.StartsWith("A4", facts.PageSize);
        Assert.NotNull(facts.FileSize);
        Assert.False(facts.Encrypted);

        var info = Info();
        Assert.Equal("Quartalsbericht", info.Title);
        Assert.Equal("Team", info.Author);
        Assert.NotNull(info.Modified);

        _vm.UndoCommand.Execute(null);
        WaitUntil(() => Info().Title == "");
    }

    [AvaloniaFact]
    public void Unchanged_or_cancelled_dialog_changes_nothing()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1));
        _dialogs.OnProperties = info => new PropertiesChoice(info with { Title = "  " });
        _vm.ShowPropertiesCommand.Execute(null);
        Pump(200);
        _dialogs.OnProperties = _ => null;
        _vm.ShowPropertiesCommand.Execute(null);
        Pump(200);
        Assert.Equal(2, _dialogs.PropertiesShown.Count);
        Assert.False(_vm.IsDirty);
        Assert.False(_session.History.CanUndo);
    }

    [AvaloniaFact]
    public void Removing_metadata_asks_first()
    {
        Open(TestPdf.Create(_tmp.File("a.pdf"), pages: 1));
        _dialogs.OnProperties = info => new PropertiesChoice(info with { Title = "Titel" });
        _vm.ShowPropertiesCommand.Execute(null);
        WaitUntil(() => Info().Title == "Titel");

        _dialogs.OnProperties = _ => new PropertiesChoice(null, RemoveAll: true);
        _dialogs.ConfirmResult = false;
        _vm.ShowPropertiesCommand.Execute(null);
        Pump(200);
        Assert.Single(_dialogs.Confirms);
        Assert.Equal("Titel", Info().Title);

        _dialogs.ConfirmResult = true;
        _vm.ShowPropertiesCommand.Execute(null);
        WaitUntil(() => Info().IsEmpty);
        Assert.Equal(Strings.Props_Removed, _vm.StatusText);
    }

    [AvaloniaFact]
    public void Encrypted_documents_open_the_dialog_read_only()
    {
        var path = TestPdf.Create(_tmp.File("enc.pdf"), pages: 1, password: "geheim");
        _dialogs.Passwords.Enqueue("geheim");
        Open(path);
        _dialogs.OnProperties = info => new PropertiesChoice(info with { Title = "x" });
        _vm.ShowPropertiesCommand.Execute(null);
        Pump(200);
        var (_, facts, canEdit) = Assert.Single(_dialogs.PropertiesShown);
        Assert.False(canEdit);
        Assert.True(facts.Encrypted);
        Assert.False(_vm.IsDirty);
    }

    [AvaloniaFact]
    public void Dialog_shows_values_and_returns_edited_description()
    {
        var info = new DocumentInfo("Alt", "Ana", "Betreff", "a, b", "Word", "Acrobat",
            new DateTimeOffset(2024, 3, 15, 10, 30, 0, TimeSpan.FromHours(1)), null);
        var facts = new DocumentFacts("x.pdf", @"C:\Daten", "12 KB", 4, "A4 hoch (210 × 297 mm)", "1.7", false);
        var dialog = new PropertiesDialog(info, facts, canEdit: true);
        dialog.Window.Show();
        Pump(50);
        TextBox Box(string name) => dialog.Window.GetVisualDescendants().OfType<TextBox>().Single(b => b.Name == name);
        string Value(string name) => dialog.Window.GetVisualDescendants().OfType<SelectableTextBlock>().Single(b => b.Name == name).Text ?? "";

        Assert.Equal("Alt", Box("TitleBox").Text);
        Assert.Equal("a, b", Box("KeywordsBox").Text);
        Assert.Equal("Word", Value("CreatorText"));
        Assert.Equal("–", Value("ModifiedText"));
        Assert.Equal("1.7", Value("VersionText"));
        Assert.Contains(dialog.Window.GetVisualDescendants().OfType<Button>(), b => b.Name == "RemoveMetadataButton");

        Box("TitleBox").Text = "  Neu  ";
        Box("AuthorBox").Text = "";
        Assert.Equal(info with { Title = "Neu", Author = "" }, dialog.Edited());
        dialog.Window.Close();

        var readOnly = new PropertiesDialog(info, facts with { Encrypted = true }, canEdit: false);
        readOnly.Window.Show();
        Pump(50);
        Assert.All(readOnly.Window.GetVisualDescendants().OfType<TextBox>(), b => Assert.True(b.IsReadOnly));
        Assert.DoesNotContain(readOnly.Window.GetVisualDescendants().OfType<Button>(), b => b.Name is "RemoveMetadataButton" or "ApplyButton");
        readOnly.Window.Close();
    }
}

/// <summary>Seitenformat-Text im Dialog „Dokumenteigenschaften“.</summary>
public sealed class PageSizeTextTests
{
    [Theory]
    [InlineData(595.28, 841.89, "A4")]
    [InlineData(841.89, 595.28, "A4")]
    [InlineData(612, 792, "Letter")]
    [InlineData(500, 500, "176 × 176 mm")]
    public void Page_size_is_named(double w, double h, string expected) =>
        Assert.Contains(expected, MainViewModel.PageSizeText(new PageInfo(0, w, h, 0)));
}
