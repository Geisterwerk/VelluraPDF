using VelluraPdf.Core;

namespace VelluraPdf.Tests;

public sealed class RecentFilesTests : IDisposable
{
    private readonly TempDir _tmp = new();
    public void Dispose() => _tmp.Dispose();

    [Fact]
    public void Newest_first_deduplicated_limited_and_persisted()
    {
        var store = _tmp.File("cfg/recent.json");
        var r = new RecentFiles(store, max: 3);
        foreach (var n in new[] { "a", "b", "c", "d" }) r.Add(_tmp.File(n + ".pdf"));
        r.Add(_tmp.File("b.pdf"));
        Assert.Equal(["b.pdf", "d.pdf", "c.pdf"], r.Items.Select(i => Path.GetFileName(i.Path)));

        r.SetLastPage(_tmp.File("d.pdf"), 7);
        var reloaded = new RecentFiles(store, max: 3);
        Assert.Equal(r.Items.Select(i => i.Path), reloaded.Items.Select(i => i.Path));
        Assert.Equal(7, reloaded.Find(_tmp.File("d.pdf"))!.LastPage);

        reloaded.Add(_tmp.File("d.pdf")); // erneutes Öffnen behält die Seite
        Assert.Equal(7, reloaded.Items[0].LastPage);
        reloaded.Remove(_tmp.File("c.pdf"));
        Assert.Equal(2, new RecentFiles(store).Items.Count);
        reloaded.Clear();
        Assert.Empty(new RecentFiles(store).Items);
    }

    [Fact]
    public void Corrupt_store_starts_empty()
    {
        var store = _tmp.File("recent.json");
        File.WriteAllText(store, "{ kaputt");
        var r = new RecentFiles(store);
        Assert.Empty(r.Items);
        r.Add(_tmp.File("x.pdf"));
        Assert.Single(new RecentFiles(store).Items);
    }

    [Fact]
    public void Hand_edited_store_with_null_entries_and_negative_pages_still_loads()
    {
        var store = _tmp.File("recent.json");
        File.WriteAllText(store, """[ null, { "Path": "C:/a.pdf", "LastOpened": "2026-01-01T00:00:00", "LastPage": -5 }, { "Path": null } ]""");
        var item = Assert.Single(new RecentFiles(store).Items);
        Assert.Equal(0, item.LastPage);
    }

    [Fact]
    public void Hand_edited_session_with_null_tabs_and_bad_index_still_loads()
    {
        var store = _tmp.File("session.json");
        File.WriteAllText(store, """{ "Tabs": [ null, { "Path": "C:/a.pdf" } ], "Current": -3, "Enabled": true }""");
        var last = new SessionStore(store).Last;
        Assert.Single(last.Tabs);
        Assert.Equal(0, last.Current);
        File.WriteAllText(store, """{ "Tabs": [ { "Path": "C:/a.pdf" } ], "Current": 7 }""");
        Assert.Equal(0, new SessionStore(store).Last.Current);
    }
}
