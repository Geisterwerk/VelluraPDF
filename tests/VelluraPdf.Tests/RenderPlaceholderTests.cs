using VelluraPdf.Core;
using VelluraPdf.Engine;
using VelluraPdf.Engine.Pdfium;

namespace VelluraPdf.Tests;

/// <summary>Nach einer Bearbeitung bleiben die alten Seitenbilder als Platzhalter stehen, bis die neuen da sind (kein Flackern).</summary>
public sealed class RenderPlaceholderTests : IDisposable
{
    private readonly TempDir _tmp = new();
    private readonly DocumentSession<RasterImage> _session = new(new PdfiumEngine(), r => r);

    public void Dispose()
    {
        _session.Dispose();
        _tmp.Dispose();
    }

    private async Task<RasterImage> RenderAsync(int page, double scale)
    {
        var done = new TaskCompletionSource();
        void OnRendered(RenderChannel channel, int p, int revision) { if (p == page) done.TrySetResult(); }
        _session.Render.Rendered += OnRendered;
        try
        {
            if (_session.Render.Request(page, scale, RenderChannel.View) is { } cached) return cached;
            await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
            return _session.Render.GetCached(page, scale)!;
        }
        finally
        {
            _session.Render.Rendered -= OnRendered;
        }
    }

    [Fact]
    public async Task Saving_twice_at_once_reports_that_saving_is_in_progress()
    {
        await _session.OpenAsync(TestPdf.Create(_tmp.File("s.pdf"), 2));
        var first = _session.SaveAsync(_tmp.File("s1.pdf"));
        var second = await _session.SaveAsync(_tmp.File("s2.pdf"));
        Assert.Equal(DocumentSession<RasterImage>.SavingInProgress, second);
        Assert.Null(await first);
    }

    [Fact]
    public async Task After_a_page_change_an_older_sharper_image_never_comes_back_as_placeholder()
    {
        // Formularfeld: Text gelöscht, dann erneut geklickt. Vorher gab es ein scharfes Bild (Zoom 2) mit dem Text.
        await _session.OpenAsync(TestPdf.Create(_tmp.File("f.pdf"), 1));
        var oldSharp = await RenderAsync(0, 2);
        _session.Render.InvalidatePage(0);                                       // Text gelöscht
        var afterDelete = await RenderAsync(0, 1);                               // nur in Zoom 1 neu gerendert
        Assert.Same(afterDelete, _session.Render.GetBestAvailable(0));

        _session.Render.InvalidatePage(0);                                       // erneuter Klick: Seite neu zeichnen
        var placeholder = _session.Render.GetBestAvailable(0);
        Assert.NotSame(oldSharp, placeholder);                                   // nicht das alte Bild mit Text
        Assert.Same(afterDelete, placeholder);
        Assert.Null(_session.Render.GetCached(0, 2));                            // alter Stand ist verworfen
    }

    [Fact]
    public async Task Content_edits_keep_old_images_until_the_new_ones_are_rendered()
    {
        await _session.OpenAsync(TestPdf.Create(_tmp.File("a.pdf"), 2));
        var before = await RenderAsync(0, 1);

        await _session.Execute(new AddAnnotationCommand(0, new Annotation("a", AnnotationKind.Ellipse, new PdfRect(100, 300, 200, 360), new PdfColor(229, 57, 53))));
        Assert.True(_session.LayoutUnchanged);
        Assert.Null(_session.Render.GetCached(0, 1)); // muss neu gerendert werden …
        Assert.Same(before, _session.Render.GetBestAvailable(0)); // … bis dahin steht das alte Bild

        var after = await RenderAsync(0, 1);
        Assert.NotSame(before, after);
        Assert.Same(after, _session.Render.GetBestAvailable(0));

        // Gleich große Seiten verschoben: Platzhalter zeigten sonst die falsche Seite.
        await RenderAsync(1, 1);
        await _session.Execute(new MovePageCommand(1, 0));
        Assert.False(_session.LayoutUnchanged);
        Assert.Null(_session.Render.GetBestAvailable(0));
        Assert.Null(_session.Render.GetBestAvailable(1));
        await RenderAsync(0, 1);

        // Seiten gedreht: alte Bilder passen nicht mehr und werden verworfen.
        await _session.Execute(new RotatePagesCommand([0], 90));
        Assert.False(_session.LayoutUnchanged);
        Assert.Null(_session.Render.GetBestAvailable(0));
    }
}
