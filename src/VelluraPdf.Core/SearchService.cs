using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>Volltextsuche in Häppchen (Rendering läuft dazwischen weiter), jederzeit abbrechbar.</summary>
public sealed class SearchService(DocumentWorker worker)
{
    private const int Chunk = 16;
    private int _generation;

    public bool IsRunning { get; private set; }
    public event Action<int, IReadOnlyList<PdfRect>>? PageHits;
    public event Action<int, int>? Progress;
    public event Action<int>? Finished;
    public event Action<string>? Failed;

    public void Cancel()
    {
        _generation++;
        IsRunning = false;
    }

    public async void Start(IPdfDocument doc, string query, int pageCount, SearchOptions options = SearchOptions.None)
    {
        Cancel();
        int gen = _generation;
        IsRunning = true;
        int total = 0;
        try
        {
            for (int start = 0; start < pageCount; start += Chunk)
            {
                int from = start;
                var hits = await worker.Run(WorkPriority.Search, () =>
                {
                    var found = new List<(int, IReadOnlyList<PdfRect>)>();
                    for (int p = from; p < Math.Min(from + Chunk, pageCount) && gen == _generation; p++)
                        if (doc.Search(p, query, options) is { Count: > 0 } r) found.Add((p, r));
                    return found;
                });
                if (gen != _generation) return;
                foreach (var (page, rects) in hits)
                {
                    total += rects.Count;
                    PageHits?.Invoke(page, rects);
                }
                Progress?.Invoke(Math.Min(start + Chunk, pageCount), pageCount);
            }
            IsRunning = false;
            Finished?.Invoke(total);
        }
        catch (Exception e)
        {
            if (gen != _generation) return;
            IsRunning = false;
            Failed?.Invoke(e.Message);
        }
    }
}
