using VelluraPdf.Engine;

namespace VelluraPdf.Core;

/// <summary>
/// Was die Stapelverarbeitung mit jeder Datei macht – in dieser Reihenfolge: Texterkennung, Wasserzeichen,
/// Komprimieren, Passwortschutz. Ergebnisse landen unter neuem Namen (<see cref="Suffix"/>) in <see cref="OutputFolder"/>;
/// vorhandene Dateien werden nie überschrieben.
/// </summary>
public sealed record BatchOptions(
    string OutputFolder,
    string Suffix,
    bool RecognizeText = false,
    WatermarkSettings? Watermark = null,
    CompressionOptions? Compression = null,
    PdfProtection? Protection = null)
{
    public bool HasWork => RecognizeText || Watermark is not null || Compression is not null || Protection is not null;
}

/// <summary>Ergebnis je Datei: Zielpfad oder Fehlermeldung, Größen vorher/nachher, erkannte Wörter.</summary>
public sealed record BatchFileResult(string Source, string? Target, string? Error, long SizeBefore = 0, long SizeAfter = 0, int Words = 0)
{
    public bool Succeeded => Error is null;
}

/// <summary>Fortschritt: Datei <see cref="Index"/> (ab 0) von <see cref="Count"/>.</summary>
public readonly record struct BatchProgress(int Index, int Count, string FileName);

/// <summary>
/// Verarbeitet mehrere PDF-Dateien nacheinander mit denselben Schritten. Läuft im Hintergrund (eigener Thread);
/// PDFium-Aufrufe sind in der Engine ohnehin gesperrt. Ein Fehler bei einer Datei bricht nur diese ab.
/// </summary>
public sealed class BatchProcessor(IPdfEngine engine, IImageCodec codec, ITextRecognizer? recognizer = null)
{
    public Task<IReadOnlyList<BatchFileResult>> RunAsync(IReadOnlyList<string> files, BatchOptions options,
        IProgress<BatchProgress>? progress = null, CancellationToken cancel = default) =>
        Task.Run<IReadOnlyList<BatchFileResult>>(() =>
        {
            Directory.CreateDirectory(options.OutputFolder);
            var results = new List<BatchFileResult>(files.Count);
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < files.Count; i++)
            {
                cancel.ThrowIfCancellationRequested();
                progress?.Report(new BatchProgress(i, files.Count, Path.GetFileName(files[i])));
                results.Add(ProcessOne(Path.GetFullPath(files[i]), options, taken, cancel));
            }
            return results;
        }, cancel);

    /// <summary>Freier Zielname: „name{suffix}.pdf“, bei Bedarf „name{suffix} (2).pdf“ usw. (öffentlich für Tests).</summary>
    public static string TargetPath(string source, BatchOptions options, ISet<string>? taken = null)
    {
        var name = Path.GetFileNameWithoutExtension(source) + options.Suffix;
        var path = Path.Combine(options.OutputFolder, name + ".pdf");
        for (int n = 2; File.Exists(path) || taken?.Contains(path) == true
             || string.Equals(Path.GetFullPath(path), Path.GetFullPath(source), StringComparison.OrdinalIgnoreCase); n++)
            path = Path.Combine(options.OutputFolder, $"{name} ({n}).pdf");
        return Path.GetFullPath(path);
    }

    private BatchFileResult ProcessOne(string source, BatchOptions options, HashSet<string> taken, CancellationToken cancel)
    {
        long before;
        try { before = new FileInfo(source).Length; }
        catch (Exception e) { return new BatchFileResult(source, null, e.Message); }

        var target = TargetPath(source, options, taken);
        taken.Add(target);
        var temp = Path.Combine(options.OutputFolder, $".vellura-{Guid.NewGuid():N}.pdf.tmp");
        try
        {
            int words = 0;
            using (var doc = OpenPlain(source))
            {
                if (options.RecognizeText) words = Recognize(doc, cancel);
                cancel.ThrowIfCancellationRequested();
                if (options.Watermark is { } wm) Stamp(doc, wm, Path.GetFileName(source));
                cancel.ThrowIfCancellationRequested();
                if (options.Compression is { } compression)
                {
                    File.WriteAllBytes(temp, doc.CreateCompressedCopy(compression, codec).Data);
                }
                else if (options.Protection is null)
                {
                    doc.Save(temp);
                }
                else
                {
                    doc.SaveWithProtection(temp, options.Protection);
                }
            }
            if (options.Compression is not null && options.Protection is { } protection)
            {
                // komprimierte Fassung noch verschlüsseln
                var encrypted = temp + "2";
                using (var compressed = engine.Open(temp).Document) compressed.SaveWithProtection(encrypted, protection);
                File.Move(encrypted, temp, overwrite: true);
            }
            cancel.ThrowIfCancellationRequested();
            File.Move(temp, target, overwrite: false);
            return new BatchFileResult(source, target, null, before, new FileInfo(target).Length, words);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (PdfPasswordRequiredException)
        {
            return new BatchFileResult(source, null, Strings.Batch_Encrypted, before);
        }
        catch (Exception e)
        {
            return new BatchFileResult(source, null, e.Message, before);
        }
        finally
        {
            foreach (var t in new[] { temp, temp + "2" })
                try { if (File.Exists(t)) File.Delete(t); } catch { /* bestmöglich aufräumen */ }
        }
    }

    /// <summary>Öffnet ohne Passwort; Dokumente mit nur Berechtigungsschutz lassen sich ebenfalls nicht bearbeiten.</summary>
    private IPdfDocument OpenPlain(string source)
    {
        var doc = engine.Open(source).Document;
        if (doc.IsEncrypted)
        {
            doc.Dispose();
            throw new PdfPasswordRequiredException(source);
        }
        return doc;
    }

    private int Recognize(IPdfDocument doc, CancellationToken cancel)
    {
        if (recognizer is null) throw new InvalidOperationException(Strings.Batch_NoOcr);
        var pages = doc.GetPageInfos();
        var words = new Dictionary<int, IReadOnlyList<RecognizedWord>>();
        int total = 0;
        for (int page = 0; page < pages.Count; page++)
        {
            cancel.ThrowIfCancellationRequested();
            var info = pages[page];
            double scale = Math.Min(300.0 / 72, recognizer.MaxImageDimension / Math.Max(info.Width, info.Height));
            var image = doc.Render(page, scale);
            double sx = info.Width / image.Width, sy = info.Height / image.Height;
            var placed = OcrPlanner.WithoutExisting(
                recognizer.Recognize(image).Select(w => w with { Box = new PdfRect(w.Box.X0 * sx, w.Box.Y0 * sy, w.Box.X1 * sx, w.Box.Y1 * sy) }).ToList(),
                doc.GetWords(page));
            if (placed.Count == 0) continue;
            words[page] = placed;
            total += placed.Count;
        }
        if (words.Count > 0) new RecognizeTextCommand(words).Do(doc);
        return total;
    }

    private static void Stamp(IPdfDocument doc, WatermarkSettings watermark, string fileName)
    {
        if (StampPlanner.FirstUnsupported(watermark.Text) is { } bad) throw new PdfEditException(string.Format(Strings.Batch_UnsupportedChar, bad));
        var pages = doc.GetPageInfos();
        var plan = StampPlanner.Plan(Enumerable.Range(0, pages.Count).ToList(), pages, watermark, null, DateTime.Now, fileName);
        if (plan.Count > 0) new AddTextStampsCommand(plan, "").Do(doc);
    }
}
