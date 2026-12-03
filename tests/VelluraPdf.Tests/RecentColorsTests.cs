using VelluraPdf.Core;

namespace VelluraPdf.Tests;

public sealed class RecentColorsTests : IDisposable
{
    private readonly TempDir _tmp = new();

    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Newest_first_without_duplicates_limited_and_persisted()
    {
        var path = _tmp.File("store/colors.json");
        var colors = new RecentColors(path, max: 3);
        colors.Add("#ff8800");
        colors.Add("00897b");
        colors.Add("#FF8800"); // doppelt -> nach vorn
        colors.Add("kein Hex");
        Assert.Equal(["#FF8800", "#00897B"], colors.Items);
        colors.Add("#111111");
        colors.Add("#222222");
        Assert.Equal(["#222222", "#111111", "#FF8800"], colors.Items);
        Assert.Equal(colors.Items, new RecentColors(path, max: 3).Items);

        colors.Clear();
        Assert.Empty(new RecentColors(path).Items);
    }

    [Fact]
    public void Damaged_store_starts_empty()
    {
        var path = _tmp.File("store/colors.json");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "{ kaputt");
        Assert.Empty(new RecentColors(path).Items);
    }
}
