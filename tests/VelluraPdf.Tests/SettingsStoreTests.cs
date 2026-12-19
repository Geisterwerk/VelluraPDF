using VelluraPdf.Core;
using VelluraPdf.Engine;

namespace VelluraPdf.Tests;

public sealed class SettingsStoreTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Changes_are_saved_and_read_back()
    {
        var path = _tmp.File("store/settings.json");
        var store = new SettingsStore(path);
        Assert.Equal(new AppSettings(), store.Current);                     // Standard: wie System, Seitenbreite, mit Datum
        store.Update(s => s with { Theme = ThemeChoice.Dark, OpenZoom = OpenZoom.WholePage, StampWithDate = false });
        Assert.Contains("\"Dark\"", File.ReadAllText(path));                // lesbar gespeichert
        Assert.Equal(new AppSettings(ThemeChoice.Dark, OpenZoom.WholePage, false), new SettingsStore(path).Current);
    }

    [Theory]
    [InlineData("kein JSON")]
    [InlineData("{\"Theme\":\"Lila\"}")]
    [InlineData("{\"Theme\":7,\"OpenZoom\":9,\"OpenSidebar\":5}")]
    public void Damaged_or_unknown_values_fall_back_to_defaults(string json)
    {
        var path = _tmp.File("settings.json");
        File.WriteAllText(path, json);
        var s = new SettingsStore(path).Current;
        Assert.Equal(ThemeChoice.System, s.Theme);
        Assert.Equal(OpenZoom.PageWidth, s.OpenZoom);
        Assert.Equal(OpenSidebar.Contents, s.OpenSidebar);
    }

    [Fact]
    public void Missing_values_keep_their_defaults_and_without_path_nothing_is_written()
    {
        var path = _tmp.File("settings.json");
        File.WriteAllText(path, "{\"Theme\":\"Light\"}");
        Assert.Equal(new AppSettings(ThemeChoice.Light), new SettingsStore(path).Current);
        var memory = new SettingsStore();
        memory.Update(s => s with { Theme = ThemeChoice.Dark });
        Assert.Equal(ThemeChoice.Dark, memory.Current.Theme);
    }

    [Fact]
    public void Signatures_can_be_cleared()
    {
        var path = _tmp.File("signatures.json");
        var store = new SignatureStore(path);
        store.Add(SavedSignature.FromStrokes([[new PdfPoint(0, 0), new PdfPoint(10, 5)]], "#1A1A1A", 2)!);
        store.Clear();
        Assert.Empty(store.Items);
        Assert.Empty(new SignatureStore(path).Items);
    }
}
