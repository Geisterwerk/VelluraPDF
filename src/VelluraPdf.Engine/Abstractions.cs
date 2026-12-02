namespace VelluraPdf.Engine;

/// <summary>Rechteck in PDF-Punkten (1/72 Zoll), Koordinaten der angezeigten (gedrehten) Seite, y nach unten.</summary>
public readonly record struct PdfRect(double X0, double Y0, double X1, double Y1)
{
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;
}

/// <summary>Seitenmaße in Punkten, Drehung bereits berücksichtigt.</summary>
public sealed record PageInfo(int Index, double Width, double Height, int Rotation);

public sealed record OutlineItem(string Title, int PageIndex, IReadOnlyList<OutlineItem> Children);

/// <summary>BGRA-Rasterbild (vormultipliziert, deckend).</summary>
public sealed record RasterImage(int Width, int Height, int Stride, byte[] Pixels, double Scale);

public sealed record PdfOpenResult(IPdfDocument Document, IReadOnlyList<PageInfo> Pages, IReadOnlyList<OutlineItem> Outline, IReadOnlyList<string> Warnings);

/// <summary>Undurchsichtige Kopie von Seiten, z. B. für Undo von „Löschen“. Rein verwaltet, kein natives Handle.</summary>
public interface IPageSnapshot
{
    int PageCount { get; }
}

public interface IPdfEngine
{
    string Name { get; }
    PdfOpenResult Open(string path, string? password = null);
}

/// <summary>Ein geöffnetes Dokument. Implementierungen müssen threadsicher sein (intern serialisiert).</summary>
public interface IPdfDocument : IDisposable
{
    string Path { get; }
    int PageCount { get; }
    bool IsEncrypted { get; }

    IReadOnlyList<PageInfo> GetPageInfos();
    IReadOnlyList<OutlineItem> GetOutline();
    RasterImage Render(int pageIndex, double scale, long maxPixels = 32_000_000);
    IReadOnlyList<PdfRect> Search(int pageIndex, string query);

    void RotatePages(IReadOnlyList<int> indices, int delta);
    IPageSnapshot SnapshotPages(IReadOnlyList<int> indices);
    void InsertFromSnapshot(IPageSnapshot snapshot, int snapshotIndex, int at);
    /// <summary>Alle Seiten des Snapshots ab Index <paramref name="at"/> einfügen (Zusammenführen).</summary>
    void InsertSnapshot(IPageSnapshot snapshot, int at);
    void DeletePages(IReadOnlyList<int> indices);
    /// <summary>Die angegebenen Seiten (in dieser Reihenfolge) als neues, unverschlüsseltes PDF atomar speichern.</summary>
    void ExportPages(IReadOnlyList<int> indices, string path);
    /// <summary>Seite <paramref name="source"/> so verschieben, dass sie danach den Index <paramref name="target"/> hat.</summary>
    void MovePage(int source, int target);

    /// <summary>Atomar speichern. Bei Fehler bleibt die Zieldatei unverändert und die Änderungen im Speicher erhalten.</summary>
    void Save(string path);
}

/// <summary>Basis aller Engine-Fehler; <see cref="Exception.Message"/> ist für Nutzer formuliert.</summary>
public class PdfException(string message, Exception? inner = null) : Exception(message, inner);
public class PdfOpenException(string message, Exception? inner = null) : PdfException(message, inner);
public class PdfPasswordRequiredException(string path, string? message = null) : PdfException(message ?? "Das Dokument ist passwortgeschützt.")
{
    public string FilePath { get; } = path;
}
public sealed class PdfWrongPasswordException(string path) : PdfPasswordRequiredException(path, "Das Passwort ist falsch.");
public sealed class PdfSaveException(string message, Exception? inner = null) : PdfException(message, inner);
public sealed class PdfEditException(string message, Exception? inner = null) : PdfException(message, inner);
