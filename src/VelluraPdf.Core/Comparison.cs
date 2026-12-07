using System.Security.Cryptography;
using VelluraPdf.Engine;

namespace VelluraPdf.Core;

public enum PageChange { Same, Changed, Removed, Added }

/// <summary>Ergebnis eines Vergleichs samt beiden Dokumenten (zum Anzeigen). Dispose schließt nur das zweite Dokument.</summary>
public sealed class ComparisonSession(IPdfDocument left, string leftName, IPdfDocument right, string rightName, ComparisonResult result) : IDisposable
{
    public IPdfDocument Left { get; } = left;
    public string LeftName { get; } = leftName;
    public IPdfDocument Right { get; } = right;
    public string RightName { get; } = rightName;
    public ComparisonResult Result { get; } = result;
    public void Dispose() => Right.Dispose();
}

/// <summary>
/// Ein Seitenpaar des Vergleichs. <see cref="PageA"/>/<see cref="PageB"/>: Seite im ersten bzw. zweiten Dokument
/// (null = dort nicht vorhanden). Rechtecke in Anzeige-Koordinaten der jeweiligen Seite.
/// </summary>
public sealed record PageComparison(
    int? PageA, int? PageB, PageChange Change,
    IReadOnlyList<PdfRect> RemovedInA, IReadOnlyList<PdfRect> AddedInB,
    int RemovedWords, int AddedWords, bool Visual)
{
    public bool IsDifferent => Change != PageChange.Same;
}

public sealed record ComparisonResult(IReadOnlyList<PageComparison> Pages)
{
    public int DifferentCount => Pages.Count(p => p.IsDifferent);
    public int RemovedWords => Pages.Sum(p => p.RemovedWords);
    public int AddedWords => Pages.Sum(p => p.AddedWords);
    public bool Identical => DifferentCount == 0;

    public string Summary
    {
        get
        {
            if (Identical) return Strings.Compare_NoDifferences;
            var parts = new List<string> { DifferentCount == 1 ? Strings.Compare_PageDifferentOne : string.Format(Strings.Compare_PagesDifferentMany, DifferentCount) };
            if (RemovedWords > 0) parts.Add(RemovedWords == 1 ? Strings.Compare_WordRemovedOne : string.Format(Strings.Compare_WordsRemovedMany, RemovedWords));
            if (AddedWords > 0) parts.Add(AddedWords == 1 ? Strings.Compare_WordAddedOne : string.Format(Strings.Compare_WordsAddedMany, AddedWords));
            int removed = Pages.Count(p => p.Change == PageChange.Removed), added = Pages.Count(p => p.Change == PageChange.Added);
            if (removed > 0) parts.Add(removed == 1 ? Strings.Compare_PageMissingOne : string.Format(Strings.Compare_PagesMissingMany, removed));
            if (added > 0) parts.Add(added == 1 ? Strings.Compare_PageNewOne : string.Format(Strings.Compare_PagesNewMany, added));
            return string.Join(" · ", parts);
        }
    }
}

/// <summary>
/// Vergleicht zwei PDFs: Seiten werden über ihren Text einander zugeordnet (eingefügte oder gelöschte Seiten
/// verschieben den Rest nicht), dann Wort für Wort verglichen. Seiten ohne Text (Scans) werden pixelweise verglichen.
/// </summary>
public static class PdfComparer
{
    private const double VisualScale = 1.0;  // Pixel je Punkt für den Bildvergleich
    private const int Cell = 8;              // Rastergröße (Pixel) der markierten Bildbereiche

    public static ComparisonResult Compare(IPdfDocument a, IPdfDocument b, CancellationToken cancel = default)
    {
        var wordsA = Enumerable.Range(0, a.PageCount).Select(a.GetWords).ToArray();
        var wordsB = Enumerable.Range(0, b.PageCount).Select(b.GetWords).ToArray();
        cancel.ThrowIfCancellationRequested();
        var keysA = Enumerable.Range(0, a.PageCount).Select(i => PageKey(a, i, wordsA[i])).ToArray();
        var keysB = Enumerable.Range(0, b.PageCount).Select(i => PageKey(b, i, wordsB[i])).ToArray();

        var result = new List<PageComparison>();
        var removed = new List<int>();
        var added = new List<int>();

        void FlushRun()
        {
            // Gelöschte und eingefügte Seiten zwischen zwei gleichen Seiten: paarweise als „geändert“ vergleichen,
            // der Überhang zählt als entfernt bzw. neu.
            int pairs = Math.Min(removed.Count, added.Count);
            for (int k = 0; k < pairs; k++)
            {
                cancel.ThrowIfCancellationRequested();
                result.Add(ComparePages(a, removed[k], wordsA[removed[k]], b, added[k], wordsB[added[k]]));
            }
            foreach (int p in removed.Skip(pairs))
                result.Add(new PageComparison(p, null, PageChange.Removed, [], [], wordsA[p].Count, 0, false));
            foreach (int p in added.Skip(pairs))
                result.Add(new PageComparison(null, p, PageChange.Added, [], [], 0, wordsB[p].Count, false));
            removed.Clear();
            added.Clear();
        }

        foreach (var op in SequenceDiff.Compute(keysA, keysB, StringComparer.Ordinal))
        {
            switch (op.Kind)
            {
                case DiffKind.Equal:
                    FlushRun();
                    result.Add(new PageComparison(op.IndexA, op.IndexB, PageChange.Same, [], [], 0, 0, false));
                    break;
                case DiffKind.Delete: removed.Add(op.IndexA); break;
                case DiffKind.Insert: added.Add(op.IndexB); break;
            }
        }
        FlushRun();
        return new ComparisonResult(result);
    }

    /// <summary>Schlüssel für die Seitenzuordnung: der Text – bei Seiten ohne Text ein grober Bild-Hash.</summary>
    private static string PageKey(IPdfDocument doc, int page, IReadOnlyList<TextWord> words)
    {
        if (words.Count > 0) return "t:" + string.Join(' ', words.Select(w => w.Text));
        var img = doc.Render(page, 0.25);
        var q = new byte[img.Width * img.Height];
        for (int y = 0; y < img.Height; y++)
            for (int x = 0; x < img.Width; x++)
            {
                int i = y * img.Stride + x * 4;
                q[y * img.Width + x] = (byte)((img.Pixels[i] + img.Pixels[i + 1] + img.Pixels[i + 2]) / 3 >> 5); // 8 Graustufen
            }
        return $"i:{img.Width}x{img.Height}:" + Convert.ToHexString(SHA256.HashData(q));
    }

    private static PageComparison ComparePages(IPdfDocument a, int pa, IReadOnlyList<TextWord> wa, IPdfDocument b, int pb, IReadOnlyList<TextWord> wb)
    {
        if (wa.Count == 0 && wb.Count == 0)
        {
            var regions = VisualDiff(a.Render(pa, VisualScale), b.Render(pb, VisualScale));
            return new PageComparison(pa, pb, regions.Count > 0 ? PageChange.Changed : PageChange.Same, regions, regions, 0, 0, true);
        }
        var removedRects = new List<PdfRect>();
        var addedRects = new List<PdfRect>();
        foreach (var op in SequenceDiff.Compute(wa.Select(w => w.Text).ToArray(), wb.Select(w => w.Text).ToArray(), StringComparer.Ordinal))
        {
            if (op.Kind == DiffKind.Delete) removedRects.Add(wa[op.IndexA].Bounds);
            else if (op.Kind == DiffKind.Insert) addedRects.Add(wb[op.IndexB].Bounds);
        }
        var change = removedRects.Count + addedRects.Count > 0 ? PageChange.Changed : PageChange.Same;
        return new PageComparison(pa, pb, change, Merge(removedRects), Merge(addedRects), removedRects.Count, addedRects.Count, false);
    }

    /// <summary>Benachbarte Wortrechtecke derselben Zeile zusammenfassen (ruhigere Markierung).</summary>
    private static List<PdfRect> Merge(List<PdfRect> rects)
    {
        var result = new List<PdfRect>();
        foreach (var r in rects)
        {
            if (result.Count > 0 && result[^1] is var last && Math.Abs(last.Y0 - r.Y0) < 2 && Math.Abs(last.Y1 - r.Y1) < 2 &&
                r.X0 >= last.X0 && r.X0 - last.X1 < (r.Y1 - r.Y0) * 1.2)
                result[^1] = new PdfRect(last.X0, Math.Min(last.Y0, r.Y0), Math.Max(last.X1, r.X1), Math.Max(last.Y1, r.Y1));
            else result.Add(r);
        }
        return result;
    }

    /// <summary>Unterschiedliche Bildbereiche (Rasterzellen, zeilenweise zusammengefasst) in Punkten.</summary>
    private static List<PdfRect> VisualDiff(RasterImage x, RasterImage y)
    {
        if (x.Width != y.Width || x.Height != y.Height)
            return [new PdfRect(0, 0, Math.Max(x.Width, y.Width) / x.Scale, Math.Max(x.Height, y.Height) / x.Scale)];
        int cols = (x.Width + Cell - 1) / Cell, rows = (x.Height + Cell - 1) / Cell;
        var diff = new bool[rows, cols];
        for (int py = 0; py < x.Height; py++)
            for (int px = 0; px < x.Width; px++)
            {
                int i = py * x.Stride + px * 4, j = py * y.Stride + px * 4;
                if (Math.Abs(x.Pixels[i] - y.Pixels[j]) + Math.Abs(x.Pixels[i + 1] - y.Pixels[j + 1]) + Math.Abs(x.Pixels[i + 2] - y.Pixels[j + 2]) > 96)
                    diff[py / Cell, px / Cell] = true;
            }
        var result = new List<PdfRect>();
        for (int r = 0; r < rows; r++)
        {
            int c = 0;
            while (c < cols)
            {
                if (!diff[r, c]) { c++; continue; }
                int start = c;
                while (c < cols && diff[r, c]) c++;
                var rect = new PdfRect(start * Cell / x.Scale, r * Cell / x.Scale, c * Cell / x.Scale, (r + 1) * Cell / x.Scale);
                // mit dem Bereich direkt darüber verbinden, wenn gleich breit
                int above = result.FindIndex(q => q.X0 == rect.X0 && q.X1 == rect.X1 && Math.Abs(q.Y1 - rect.Y0) < 0.01);
                if (above >= 0) result[above] = result[above] with { Y1 = rect.Y1 };
                else result.Add(rect);
            }
        }
        return result;
    }
}

public enum DiffKind { Equal, Delete, Insert }

/// <summary>Ein Schritt des Diffs: Equal (beide Indizes), Delete (nur A), Insert (nur B).</summary>
public readonly record struct DiffOp(DiffKind Kind, int IndexA, int IndexB);

/// <summary>Kürzeste Bearbeitungsfolge zweier Folgen (Myers, O((N+M)·D)).</summary>
public static class SequenceDiff
{
    /// <summary>Höchstzahl an Unterschieden, die genau gesucht wird.</summary>
    public const int MaxEdits = 4000;

    public static List<DiffOp> Compute<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, IEqualityComparer<T> eq)
    {
        // Gemeinsamen Anfang und Ende abschneiden – meist bleibt nur ein kleiner Kern.
        int pre = 0;
        while (pre < a.Count && pre < b.Count && eq.Equals(a[pre], b[pre])) pre++;
        int suf = 0;
        while (suf < a.Count - pre && suf < b.Count - pre && eq.Equals(a[a.Count - 1 - suf], b[b.Count - 1 - suf])) suf++;

        var ops = new List<DiffOp>(a.Count + b.Count);
        for (int i = 0; i < pre; i++) ops.Add(new DiffOp(DiffKind.Equal, i, i));
        int n = a.Count - pre - suf, m = b.Count - pre - suf;
        ops.AddRange(Core(a, b, pre, n, m, eq));
        for (int k = 0; k < suf; k++) ops.Add(new DiffOp(DiffKind.Equal, pre + n + k, pre + m + k));
        return ops;
    }

    private static List<DiffOp> Core<T>(IReadOnlyList<T> a, IReadOnlyList<T> b, int off, int n, int m, IEqualityComparer<T> eq)
    {
        var ops = new List<DiffOp>();
        if (n == 0) { for (int j = 0; j < m; j++) ops.Add(new DiffOp(DiffKind.Insert, -1, off + j)); return ops; }
        if (m == 0) { for (int i = 0; i < n; i++) ops.Add(new DiffOp(DiffKind.Delete, off + i, -1)); return ops; }

        int max = n + m;
        var v = new int[2 * max + 2];
        var trace = new List<int[]>(); // je Schritt d nur der Bereich k = −d … d (Speicher O(D²) statt O(D·(N+M)))
        int found = -1;
        for (int d = 0; d <= max && found < 0; d++)
        {
            if (d > MaxEdits)
            {
                // Zu verschieden: alles als entfernt bzw. hinzugefügt werten statt endlos zu suchen.
                for (int i = 0; i < n; i++) ops.Add(new DiffOp(DiffKind.Delete, off + i, -1));
                for (int j = 0; j < m; j++) ops.Add(new DiffOp(DiffKind.Insert, -1, off + j));
                return ops;
            }
            trace.Add(v[(max - d)..(max + d + 1)]);
            for (int k = -d; k <= d; k += 2)
            {
                int x = k == -d || (k != d && v[k - 1 + max] < v[k + 1 + max]) ? v[k + 1 + max] : v[k - 1 + max] + 1;
                int y = x - k;
                while (x < n && y < m && eq.Equals(a[off + x], b[off + y])) { x++; y++; }
                v[k + max] = x;
                if (x >= n && y >= m) { found = d; break; }
            }
        }

        // Rückwärts durch die gespeicherten Stände gehen
        int cx = n, cy = m;
        var rev = new List<DiffOp>();
        for (int d = found; d > 0; d--)
        {
            var pv = trace[d]; // pv[k + d] = Stand vor Schritt d auf Diagonale k
            int k = cx - cy;
            int prevK = k == -d || (k != d && pv[k - 1 + d] < pv[k + 1 + d]) ? k + 1 : k - 1;
            int prevX = pv[prevK + d], prevY = prevX - prevK;
            while (cx > prevX && cy > prevY) { cx--; cy--; rev.Add(new DiffOp(DiffKind.Equal, off + cx, off + cy)); }
            if (cx == prevX) { cy--; rev.Add(new DiffOp(DiffKind.Insert, -1, off + cy)); }
            else { cx--; rev.Add(new DiffOp(DiffKind.Delete, off + cx, -1)); }
        }
        while (cx > 0 && cy > 0) { cx--; cy--; rev.Add(new DiffOp(DiffKind.Equal, off + cx, off + cy)); }
        rev.Reverse();
        return rev;
    }
}
