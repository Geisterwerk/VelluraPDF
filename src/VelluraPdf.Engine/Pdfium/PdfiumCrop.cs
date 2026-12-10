namespace VelluraPdf.Engine.Pdfium;

/// <summary>Seiten zuschneiden: setzt die CropBox; Inhalt außerhalb bleibt in der Datei, ist aber nicht mehr sichtbar.</summary>
internal sealed unsafe partial class PdfiumDocument
{
    /// <summary>Kleinste Kantenlänge nach dem Zuschneiden (Punkte, ≈ 1 cm).</summary>
    public const double MinCropSize = 28;

    private sealed record CropState(IReadOnlyList<(int Index, FS_RECTF Box)> Boxes);

    public object CropPages(IReadOnlyList<int> indices, PageMargins? margins)
    {
        if (margins is { } m && (m.Top < 0 || m.Right < 0 || m.Bottom < 0 || m.Left < 0))
            throw new ArgumentOutOfRangeException(nameof(margins));
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            var idx = CheckIndices(indices);
            // Erst alle neuen Boxen berechnen, dann setzen: Eine zu kleine Seite bricht ab, bevor sich etwas ändert.
            var plan = new List<(int Index, FS_RECTF Old, FS_RECTF New)>(idx.Length);
            foreach (var i in idx)
            {
                var page = LoadPage(i);
                try
                {
                    var old = VisibleBox(page);
                    FS_RECTF box;
                    if (margins is null)
                        box = MediaBox(page);
                    else
                    {
                        double w = Native.FPDF_GetPageWidthF(page), h = Native.FPDF_GetPageHeightF(page);
                        if (w - margins.Left - margins.Right < MinCropSize || h - margins.Top - margins.Bottom < MinCropSize)
                            throw new PdfEditException(string.Format(Strings.Crop_TooSmall, i + 1));
                        box = new Geometry(page).ToPage(new PdfRect(margins.Left, margins.Top, w - margins.Right, h - margins.Bottom));
                    }
                    plan.Add((i, old, box));
                }
                finally { Native.FPDF_ClosePage(page); }
            }
            foreach (var (i, _, box) in plan) SetCropBox(i, box);
            return new CropState(plan.Select(p => (p.Index, p.Old)).ToArray());
        }
    }

    public void RestoreCrop(object state)
    {
        if (state is not CropState s) throw new ArgumentException(null, nameof(state));
        lock (Pdfium.Sync)
        {
            ReleaseFormPage();
            foreach (var (i, box) in s.Boxes) SetCropBox(i, box);
        }
    }

    public bool IsCropped(int pageIndex)
    {
        lock (Pdfium.Sync)
        {
            var page = LoadPage(pageIndex);
            try
            {
                var (v, m) = (VisibleBox(page), MediaBox(page));
                const float tolerance = 0.5f;
                return v.Left - m.Left > tolerance || m.Right - v.Right > tolerance || v.Bottom - m.Bottom > tolerance || m.Top - v.Top > tolerance;
            }
            finally { Native.FPDF_ClosePage(page); }
        }
    }

    private void SetCropBox(int index, FS_RECTF box)
    {
        var page = LoadPage(index);
        try { Native.FPDFPage_SetCropBox(page, box.Left, box.Bottom, box.Right, box.Top); }
        finally { Native.FPDF_ClosePage(page); }
    }

    /// <summary>Sichtbarer Bereich (CropBox ∩ MediaBox) in Seitenkoordinaten.</summary>
    private static FS_RECTF VisibleBox(nint page)
    {
        FS_RECTF r;
        if (Native.FPDF_GetPageBoundingBox(page, &r) == 0) return MediaBox(page);
        return Normalize(r);
    }

    private static FS_RECTF MediaBox(nint page)
    {
        float l, b, r, t;
        if (Native.FPDFPage_GetMediaBox(page, &l, &b, &r, &t) == 0)
        {
            // Ohne /MediaBox gilt Letter (PDFium nimmt dasselbe an)
            (l, b, r, t) = (0, 0, 612, 792);
        }
        return Normalize(new FS_RECTF { Left = l, Bottom = b, Right = r, Top = t });
    }

    private static FS_RECTF Normalize(FS_RECTF r) => new()
    {
        Left = Math.Min(r.Left, r.Right), Right = Math.Max(r.Left, r.Right),
        Bottom = Math.Min(r.Bottom, r.Top), Top = Math.Max(r.Bottom, r.Top),
    };
}
