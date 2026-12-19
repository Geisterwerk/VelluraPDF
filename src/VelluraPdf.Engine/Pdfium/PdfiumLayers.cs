namespace VelluraPdf.Engine.Pdfium;

/// <summary>
/// Ebenen ein- und ausblenden – nur für die Ansicht: Die geänderte Sichtbarkeit steht im geöffneten Dokument (danach
/// rendert und druckt PDFium), beim Speichern schreibt <see cref="SaveTransform"/> den ursprünglichen <c>/D</c>-Eintrag
/// zurück. Jedes Neuöffnen (<see cref="RewriteAndReopen"/>, Speichern) wendet die Schalter wieder an.
/// </summary>
internal sealed unsafe partial class PdfiumDocument
{
    private readonly Dictionary<int, bool> _layerOverrides = [];
    private PdfLayers.Config? _layerDefault; // /D der Datei, gesichert beim ersten Umschalten
    private (int Version, IReadOnlyList<PdfLayer> Layers)? _layers;

    public IReadOnlyList<PdfLayer> GetLayers()
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) return []; // Namen sind verschlüsselt, die Datei-Ebene kann sie nicht lesen
            if (_layers is { } cached && cached.Version == _fileVersion) return cached.Layers;
            var layers = PdfLayers.Read(CurrentBytes());
            _layers = (_fileVersion, layers);
            return layers;
        }
    }

    public void SetLayerVisible(int id, bool visible)
    {
        lock (Pdfium.Sync)
        {
            if (IsEncrypted) throw new PdfEditException(Strings.Layers_Encrypted);
            if (_layerOverrides.Count == 0) _layerDefault = PdfLayers.DefaultConfig(CurrentBytes());
            _layerOverrides[id] = visible;
            RewriteAndReopen(bytes => bytes); // wendet die Schalter an
        }
    }

    /// <summary>Werden Ebenen gerade anders angezeigt, als sie in der Datei stehen?</summary>
    public bool LayersChanged
    {
        get { lock (Pdfium.Sync) return _layerOverrides.Count > 0; }
    }

    /// <summary>Stand des geöffneten Dokuments als Bytes (ohne die erst beim Speichern geschriebenen Änderungen).</summary>
    private byte[] CurrentBytes()
    {
        ReleaseFormPage();
        using var ms = new MemoryStream();
        PdfStreamWriter.Save(Doc, ms, Native.FPDF_NO_INCREMENTAL);
        return ms.ToArray();
    }

    private byte[] ApplyLayerOverrides(byte[] bytes) =>
        _layerOverrides.Count > 0 ? PdfLayers.SetVisibility(bytes, _layerOverrides) : bytes;

    private byte[] RestoreLayerDefault(byte[] bytes) =>
        _layerOverrides.Count > 0 && _layerDefault is { } d ? PdfLayers.RestoreDefault(bytes, d) : bytes;

    /// <summary>Nach dem Neuöffnen der gespeicherten Datei (ursprüngliche Sichtbarkeit) die Schalter wieder anwenden.</summary>
    private void ReapplyLayers()
    {
        if (_layerOverrides.Count > 0) RewriteAndReopen(bytes => bytes);
    }
}
