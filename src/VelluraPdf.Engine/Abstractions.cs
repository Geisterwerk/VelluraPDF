using System.Globalization;

namespace VelluraPdf.Engine;

/// <summary>Rechteck in PDF-Punkten (1/72 Zoll), Koordinaten der angezeigten (gedrehten) Seite, y nach unten.</summary>
public readonly record struct PdfRect(double X0, double Y0, double X1, double Y1)
{
    public double Width => X1 - X0;
    public double Height => Y1 - Y0;
}

/// <summary>Seitenmaße in Punkten, Drehung bereits berücksichtigt.</summary>
public sealed record PageInfo(int Index, double Width, double Height, int Rotation);

/// <summary>Ränder in Punkten, bezogen auf die angezeigte (gedrehte) Seite.</summary>
public sealed record PageMargins(double Top, double Right, double Bottom, double Left)
{
    public static readonly PageMargins None = new(0, 0, 0, 0);
    public bool IsEmpty => Top <= 0 && Right <= 0 && Bottom <= 0 && Left <= 0;
}

/// <summary>
/// Lesezeichen (Gliederungseintrag). <paramref name="PageIndex"/> -1 = ohne Ziel; <paramref name="Top"/>: Zielposition
/// in Anzeige-Koordinaten (Punkte ab Seitenoberkante), null = Seitenanfang bzw. unbekannt.
/// </summary>
public sealed record OutlineItem(string Title, int PageIndex, IReadOnlyList<OutlineItem> Children, double? Top = null)
{
    /// <summary>Inhaltlicher Vergleich ganzer Bäume (Listen vergleicht der Record nur als Verweis).</summary>
    public static bool SameTree(IReadOnlyList<OutlineItem> a, IReadOnlyList<OutlineItem> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Title == p.Second.Title && p.First.PageIndex == p.Second.PageIndex
            && Nullable.Equals(p.First.Top, p.Second.Top) && SameTree(p.First.Children, p.Second.Children));
}

/// <summary>
/// Komprimieren: Bilder mit mehr als <paramref name="Dpi"/> (in ihrer Größe auf der Seite) werden verkleinert, Fotos als
/// JPEG mit <paramref name="JpegQuality"/> (1–100) gespeichert.
/// </summary>
/// <summary>Erkanntes Wort (OCR): Text und Rechteck; <see cref="LineEnd"/> = letztes Wort einer Zeile.</summary>
public sealed record RecognizedWord(string Text, PdfRect Box, bool LineEnd);

/// <summary>Texterkennung (OCR) eines Bildes; liefert Wörter in Pixeln des Bildes. Wird von der App gestellt.</summary>
public interface ITextRecognizer
{
    /// <summary>Erkennungssprache zum Anzeigen, z. B. „Deutsch“.</summary>
    string LanguageName { get; }
    /// <summary>Größte Bildkante, die die Erkennung verarbeitet (Pixel).</summary>
    int MaxImageDimension { get; }
    IReadOnlyList<RecognizedWord> Recognize(RasterImage image);
}

public sealed record CompressionOptions(int Dpi, int JpegQuality);

/// <summary>Ergebnis: neue Datei, Größe der normal gespeicherten Fassung zum Vergleich, Anzahl verkleinerter Bilder/Streams.</summary>
public sealed record CompressionResult(byte[] Data, long UncompressedSize, int ImagesReduced, int StreamsCompressed);

/// <summary>Bildkodierung für das Komprimieren (in der App über SkiaSharp). Pixel: BGRA, nicht vormultipliziert, deckend.</summary>
public interface IImageCodec
{
    /// <summary>JPEG dekodieren; null, wenn das nicht geht.</summary>
    RasterImage? DecodeJpeg(byte[] jpeg);
    RasterImage Resize(RasterImage image, int width, int height);
    /// <summary>Als JPEG kodieren – in Graustufen (eine Komponente) oder Farbe.</summary>
    byte[] EncodeJpeg(RasterImage image, int quality, bool grayscale);
}

/// <summary>BGRA-Rasterbild (vormultipliziert, deckend).</summary>
public sealed record RasterImage(int Width, int Height, int Stride, byte[] Pixels, double Scale);

/// <summary>
/// Ein in eine Seite eingebettetes Bild in Originalauflösung: JPEG-Daten unverändert aus der Datei (<see cref="Jpeg"/>),
/// sonst dekodierte Pixel (BGRA) zum verlustfreien Speichern. <see cref="Key"/> erkennt dasselbe Bild auf mehreren Seiten.
/// </summary>
public sealed record EmbeddedImage(int PageIndex, int Width, int Height, string Key, byte[]? Jpeg, RasterImage? Pixels);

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
    /// <summary>Je Bild eine neue Seite (Bild füllt die Seite) als Seiten-Kopie zum Einfügen oder Öffnen.</summary>
    IPageSnapshot CreateImagePages(IReadOnlyList<ImagePage> pages);
    /// <summary>Seiten-Kopie als neue eigenständige PDF-Datei schreiben (z. B. um sie zu öffnen), nur für den Benutzer lesbar.</summary>
    void WriteSnapshot(IPageSnapshot snapshot, string path);
    /// <summary>Neues PDF nur aus Textzeilen (Seiten Breite × Höhe in Punkten) atomar schreiben, z. B. eine Zusammenfassung.</summary>
    void WriteTextDocument(string path, double width, double height, IReadOnlyList<IReadOnlyList<TextStamp>> pages);
}

/// <summary>
/// Bild für eine neue Seite. Entweder <see cref="Jpeg"/> (wird unverändert eingebettet) oder <see cref="Bitmap"/>
/// (BGRA, nicht vormultipliziert); ist beides gesetzt, dient das Bitmap als Ersatz, falls das JPEG nicht passt.
/// <see cref="PixelWidth"/>/<see cref="PixelHeight"/>: gespeicherte Größe; <see cref="Orientation"/>: EXIF-Ausrichtung (1–8),
/// die Seite (<see cref="PageWidth"/> × <see cref="PageHeight"/> Punkte) zeigt das Bild aufrecht.
/// </summary>
public sealed record ImagePage(string Name, byte[]? Jpeg, RasterImage? Bitmap, int PixelWidth, int PixelHeight, int Orientation,
                               double PageWidth, double PageHeight)
{
    /// <summary>Vertauscht die EXIF-Ausrichtung Breite und Höhe (Drehung um 90° bzw. 270°)?</summary>
    public static bool SwapsSides(int orientation) => orientation is >= 5 and <= 8;

    /// <summary>
    /// PDF-Bildmatrix: bildet das Einheitsquadrat des gespeicherten Bildes (u nach rechts, v nach oben) so auf die Seite ab,
    /// dass das Bild aufrecht und seitenfüllend erscheint.
    /// </summary>
    public static (double A, double B, double C, double D, double E, double F) Matrix(int orientation, double w, double h) => orientation switch
    {
        2 => (-w, 0, 0, h, w, 0),     // gespiegelt
        3 => (-w, 0, 0, -h, w, h),    // 180°
        4 => (w, 0, 0, -h, 0, h),     // vertikal gespiegelt
        5 => (0, -h, -w, 0, w, h),    // transponiert
        6 => (0, -h, w, 0, 0, h),     // 90° im Uhrzeigersinn
        7 => (0, h, w, 0, 0, 0),      // quer transponiert
        8 => (0, h, -w, 0, w, 0),     // 90° gegen den Uhrzeigersinn
        _ => (w, 0, 0, h, 0, 0),
    };
}

/// <summary>Eine digitale Signatur, wie sie in der Datei steht – ungeprüft.</summary>
/// <param name="Contents">CMS-Struktur mit den Füllbytes dahinter.</param>
/// <param name="ByteRange">Signierte Bereiche: Anfang und Länge im Wechsel.</param>
/// <param name="Time">Angegebener Zeitpunkt als PDF-Datum („D:2026…“).</param>
public sealed record PdfSignature(byte[] Contents, IReadOnlyList<int> ByteRange, string SubFilter, string Reason, string Time);

/// <param name="File">Bytes der geöffneten Datei; null, wenn sie zum Prüfen zu groß ist.</param>
public sealed record PdfSignatureSet(IReadOnlyList<PdfSignature> Signatures, byte[]? File);

/// <summary>Ein geöffnetes Dokument. Implementierungen müssen threadsicher sein (intern serialisiert).</summary>
public interface IPdfDocument : IDisposable
{
    string Path { get; }
    int PageCount { get; }
    bool IsEncrypted { get; }
    /// <summary>Enthält das Dokument eine digitale Signatur? Speichern schreibt die Datei neu und macht sie ungültig.</summary>
    bool IsSigned { get; }
    /// <summary>Digitale Signaturen samt der Datei, zu der sie gehören; null, wenn es keine gibt.</summary>
    PdfSignatureSet? ReadSignatures();
    /// <summary>Unverändertes Dokument Byte für Byte an einen anderen Ort kopieren (Signaturen bleiben gültig) und dort weiterarbeiten.</summary>
    void SaveUnchanged(string path);

    IReadOnlyList<PageInfo> GetPageInfos();
    IReadOnlyList<OutlineItem> GetOutline();
    /// <summary>
    /// Lesezeichen ersetzen (wird beim Speichern als Gliederung in die Datei geschrieben). Liefert den bisherigen Stand
    /// für <see cref="RestoreOutline"/> (Rückgängig). Nicht bei verschlüsselten Dokumenten.
    /// </summary>
    object SetOutline(IReadOnlyList<OutlineItem> outline);
    /// <summary>Stand aus <see cref="SetOutline"/> wiederherstellen.</summary>
    void RestoreOutline(object state);

    /// <summary>Dokumenteigenschaften (/Info) – geänderte, sobald <see cref="SetInfo"/> oder <see cref="RemoveMetadata"/> lief.</summary>
    DocumentInfo GetInfo();
    /// <summary>PDF-Version der Datei, z. B. 17 für 1.7; 0 = unbekannt.</summary>
    int PdfVersion { get; }
    /// <summary>
    /// Eigenschaften ersetzen (wird beim Speichern als /Info geschrieben; XMP-Metadaten des Dokuments entfallen dabei,
    /// weil andere Programme sonst die alten Angaben zeigen). Liefert den bisherigen Stand für <see cref="RestoreInfo"/>.
    /// Nicht bei verschlüsselten Dokumenten.
    /// </summary>
    object SetInfo(DocumentInfo info);
    /// <summary>
    /// Alle Metadaten entfernen: /Info, XMP-Metadaten (/Metadata) aller Objekte und Programmdaten (/PieceInfo).
    /// Wirkt beim Speichern. Liefert den bisherigen Stand für <see cref="RestoreInfo"/>. Nicht bei verschlüsselten Dokumenten.
    /// </summary>
    object RemoveMetadata();
    /// <summary>Stand aus <see cref="SetInfo"/> bzw. <see cref="RemoveMetadata"/> wiederherstellen.</summary>
    void RestoreInfo(object state);

    /// <summary>
    /// Sichtbaren Bereich der Seiten verkleinern (CropBox): <paramref name="margins"/> in Punkten, bezogen auf die angezeigte
    /// (gedrehte) Seite; null = Zuschnitt aufheben (ganze MediaBox). Liefert den Zustand für <see cref="RestoreCrop"/>.
    /// </summary>
    object CropPages(IReadOnlyList<int> indices, PageMargins? margins);
    void RestoreCrop(object state);
    /// <summary>
    /// Anmerkungen und Formularfelder der Seiten fest in den Seiteninhalt einbrennen (Flatten); Links bleiben.
    /// Liefert den Zustand für <see cref="RestoreFlatten"/>. Nicht bei verschlüsselten Dokumenten.
    /// </summary>
    object FlattenPages(IReadOnlyList<int> indices);
    void RestoreFlatten(object state);

    /// <summary>Ebenen (Optional Content) in Dokumentreihenfolge; leer ohne Ebenen und bei verschlüsselten Dokumenten.</summary>
    IReadOnlyList<PdfLayer> GetLayers();
    /// <summary>
    /// Ebene nur für die Ansicht ein- oder ausblenden (Anzeige, Druck, Bildexport). Gespeichert wird immer die
    /// ursprüngliche Sichtbarkeit; das Dokument gilt dadurch nicht als geändert.
    /// </summary>
    void SetLayerVisible(int id, bool visible);
    /// <summary>Ist die Seite zugeschnitten (sichtbarer Bereich kleiner als die MediaBox)?</summary>
    bool IsCropped(int pageIndex);
    /// <summary>Seite rendern. <paramref name="highlightFields"/> false: ohne die farbige Hervorhebung ausfüllbarer Felder (Export, Schwärzen).</summary>
    RasterImage Render(int pageIndex, double scale, long maxPixels = 32_000_000, bool highlightFields = true);
    /// <summary>Ausschnitt (Pixel bei <paramref name="scale"/>) einer Seite rendern – für Kacheln bei hohem Zoom.</summary>
    RasterImage RenderRegion(int pageIndex, double scale, int x, int y, int width, int height);
    /// <summary>Fundstellen eines Begriffs auf der Seite (Anzeige-Koordinaten); ohne Optionen ohne Rücksicht auf Groß-/Kleinschreibung.</summary>
    IReadOnlyList<PdfRect> Search(int pageIndex, string query, SearchOptions options = SearchOptions.None);

    void RotatePages(IReadOnlyList<int> indices, int delta);
    IPageSnapshot SnapshotPages(IReadOnlyList<int> indices);
    void InsertFromSnapshot(IPageSnapshot snapshot, int snapshotIndex, int at);
    /// <summary>
    /// Alle Seiten des Snapshots ab Index <paramref name="at"/> einfügen (Zusammenführen). Links zwischen ihnen bleiben;
    /// Formularfelder kommen ins Formular dieses Dokuments, bei schon vergebenem Namen als „Name_2“ (nicht in
    /// verschlüsselten Dokumenten). Liefert mit Formularfeldern den Zustand für <see cref="RestorePages"/>, sonst null.
    /// </summary>
    object? InsertSnapshotForUndo(IPageSnapshot snapshot, int at);
    /// <summary>Leere Seite (Breite × Höhe in Punkten, ungedreht) ab Index <paramref name="at"/> einfügen.</summary>
    void InsertBlankPage(int at, double width, double height);
    void DeletePages(IReadOnlyList<int> indices);
    /// <summary>
    /// Wie <see cref="DeletePages"/>. Haben die Seiten Formularfelder, kommt der Zustand für <see cref="RestorePages"/>
    /// zurück – mit einer Seiten-Kopie allein gehörten die Felder nicht mehr zum Formular; sonst die Ziele betroffener
    /// Links für <see cref="RestoreLinkTargets"/> oder null.
    /// </summary>
    object? DeletePagesForUndo(IReadOnlyList<int> indices);
    /// <summary>
    /// Stand vor <see cref="DeletePagesForUndo"/> oder <see cref="InsertSnapshotForUndo"/> wiederherstellen; spätere Formulareingaben bleiben. false, wenn der
    /// Passwortschutz seitdem geändert wurde oder nur Linkziele vorliegen – dann ist nichts passiert.
    /// </summary>
    bool RestorePages(object state);
    /// <summary>
    /// Nach dem Einsetzen der Seiten-Kopien: Links von und zu den wiederhergestellten Seiten erhalten ihre Ziele zurück
    /// (<paramref name="state"/> aus <see cref="DeletePagesForUndo"/>; ohne Linkziele geschieht nichts).
    /// </summary>
    void RestoreLinkTargets(object state);
    /// <summary>Die angegebenen Seiten (in dieser Reihenfolge) als neues, unverschlüsseltes PDF atomar speichern.</summary>
    void ExportPages(IReadOnlyList<int> indices, string path);
    /// <summary>Seite <paramref name="source"/> so verschieben, dass sie danach den Index <paramref name="target"/> hat.</summary>
    void MovePage(int source, int target);

    /// <summary>Sichtbare Anmerkungen der Seite (ohne Links, Formularfelder und Popups).</summary>
    IReadOnlyList<Annotation> GetAnnotations(int pageIndex);
    void AddAnnotation(int pageIndex, Annotation annotation);
    /// <summary>Verfasser (/T) und Änderungsdatum (/M) der Anmerkungen der Seite, nach <see cref="Annotation.Id"/>.</summary>
    IReadOnlyDictionary<string, AnnotationInfo> GetAnnotationInfo(int pageIndex);
    void RemoveAnnotation(int pageIndex, string id);
    /// <summary>Zeilenrechtecke des Textes zwischen zwei Punkten (für Markierungen); leer, wenn dort kein Text ist.</summary>
    IReadOnlyList<PdfRect> GetTextRects(int pageIndex, PdfPoint from, PdfPoint to);
    /// <summary>Text zwischen zwei Punkten samt Zeilenrechtecken (Textauswahl zum Kopieren); leer, wenn dort kein Text ist.</summary>
    TextSpan GetText(int pageIndex, PdfPoint from, PdfPoint to);
    /// <summary>Gesamter Text der Seite samt Zeilenrechtecken.</summary>
    TextSpan GetPageText(int pageIndex);
    /// <summary>Wörter der Seite in Lesereihenfolge mit ihren Rechtecken (für den Vergleich zweier PDFs).</summary>
    IReadOnlyList<TextWord> GetWords(int pageIndex);
    /// <summary>Textzeilen der Seite in Lesereihenfolge mit Schriftgröße und Fettdruck (für Lesezeichen aus Überschriften).</summary>
    IReadOnlyList<TextLine> GetTextLines(int pageIndex);
    /// <summary>
    /// Links der Seite: Link-Anmerkungen mit Ziel im Dokument oder Web-Adresse sowie als Text geschriebene Adressen
    /// („https://…“, „www.…“, E-Mail). Sprünge in andere Dateien und Programmstarts werden nicht geliefert.
    /// </summary>
    IReadOnlyList<PdfLink> GetLinks(int pageIndex);
    /// <summary>
    /// Link-Anmerkung anlegen (unsichtbarer Rahmen): Web-/Mail-Adresse oder Sprung zu einer Seite (Top null = Seitenanfang).
    /// <see cref="PdfLink.Id"/> muss gesetzt sein; mit ihr entfernt <see cref="RemoveLink"/> den Link wieder.
    /// </summary>
    void AddLink(int pageIndex, PdfLink link);
    /// <summary>Link-Anmerkung entfernen; liefert sie (zum Wiederherstellen) oder null, wenn es sie nicht gibt.</summary>
    PdfLink? RemoveLink(int pageIndex, string id);

    /// <summary>Bild als festen Seiteninhalt einfügen. Pixel: BGRA, nicht vormultipliziert. Ziel in Anzeige-Koordinaten.</summary>
    PageObjectRange InsertImage(int pageIndex, RasterImage image, PdfRect target);
    /// <summary>Text (mehrzeilig) in einer PDF-Standardschrift als festen Seiteninhalt einfügen; <paramref name="topLeft"/> in Anzeige-Koordinaten.</summary>
    PageObjectRange InsertText(int pageIndex, string text, PdfPoint topLeft, double fontSize, PdfColor color, StandardFont font = StandardFont.Helvetica);
    /// <summary>Zeilen (Wasserzeichen, Kopf-/Fußzeile) als festen Inhalt auf eine Seite schreiben; entfernen mit RemovePageObjects.</summary>
    PageObjectRange InsertTextStamps(int pageIndex, IReadOnlyList<TextStamp> stamps);
    /// <summary>Laufweite einer Zeile in Helvetica bzw. Helvetica-Bold bei Schriftgröße 1 (wie <see cref="InsertTextStamps"/> sie setzt).</summary>
    double MeasureText(string text, bool bold);
    /// <summary>Eingebettete Bilder einer Seite (auch in Formular-XObjects); kleinere als <paramref name="minSide"/> Pixel entfallen.</summary>
    IReadOnlyList<EmbeddedImage> GetEmbeddedImages(int pageIndex, int minSide = 16);
    /// <summary>
    /// Erkannten Text (OCR) unsichtbar über die Seite legen: je Wort ein Textobjekt, auf die Breite seines Rechtecks
    /// (Anzeige-Koordinaten) gestreckt – so lässt er sich suchen, markieren und kopieren, ohne das Bild zu verändern.
    /// </summary>
    PageObjectRange InsertInvisibleText(int pageIndex, IReadOnlyList<RecognizedWord> words);
    /// <summary>
    /// Bereiche (Anzeige-Koordinaten) unwiderruflich schwärzen: Die Seite wird dabei samt Anmerkungen zu einem Bild,
    /// der darunterliegende Inhalt verschwindet vollständig. Text auf der Seite ist danach nicht mehr markierbar.
    /// </summary>
    void Redact(int pageIndex, IReadOnlyList<PdfRect> areas);
    /// <summary>Bereiche mehrerer Seiten schwärzen (je Seite wie <see cref="Redact"/>); liefert den Zustand für <see cref="RestoreRedaction"/>.</summary>
    object RedactPages(IReadOnlyDictionary<int, IReadOnlyList<PdfRect>> areas);
    /// <summary>
    /// Stand vor <see cref="RedactPages"/> wiederherstellen, samt Feldwerten, Links und Lesezeichen; spätere Formulareingaben
    /// bleiben erhalten. Wirft <see cref="PdfEditException"/>, wenn der Passwortschutz seitdem geändert wurde.
    /// </summary>
    void RestoreRedaction(object state);
    /// <summary>Entfernt zuvor eingefügte Seitenobjekte (Rückgängig).</summary>
    void RemovePageObjects(int pageIndex, PageObjectRange range);

    /// <summary>
    /// Unabhängige Druckfassung der Seiten <paramref name="pages"/> (aufsteigend): unverschlüsselt, Formularfelder und
    /// druckbare Anmerkungen fest in den Seiteninhalt eingebrannt, laufende Feldeingaben übernommen.
    /// </summary>
    IPrintDocument CreatePrintCopy(IReadOnlyList<int> pages);

    /// <summary>Atomar speichern. Bei Fehler bleibt die Zieldatei unverändert und die Änderungen im Speicher erhalten.</summary>
    void Save(string path);
    /// <summary>
    /// Speichern mit neuem Passwortschutz (AES-256); <paramref name="protection"/> null = ungeschützt speichern. Danach ist
    /// die gespeicherte Datei geöffnet – mit dem neuen Passwort zum Öffnen.
    /// </summary>
    void SaveWithProtection(string path, PdfProtection? protection);
    /// <summary>Was der Ersteller ohne Berechtigungspasswort erlaubt (unverschlüsselt: alles).</summary>
    PdfPermissions Permissions { get; }
    /// <summary>
    /// Darf der Schutz geändert werden? Ja, wenn unverschlüsselt, ohne Einschränkungen oder mit dem Berechtigungspasswort
    /// geöffnet bzw. entsperrt.
    /// </summary>
    bool HasFullAccess { get; }
    /// <summary>Dateianhänge des Dokuments (eingebettete Dateien, nicht Dateianhang-Kommentare auf Seiten).</summary>
    IReadOnlyList<PdfAttachment> GetAttachments();
    /// <summary>Inhalt des Anhangs <paramref name="name"/>.</summary>
    byte[] GetAttachmentData(string name);
    /// <summary>Datei anhängen; gibt es den Namen schon, wird „Name (2).ext“ usw. gewählt. Ergebnis: der verwendete Name.</summary>
    string AddAttachment(string name, byte[] data);
    /// <summary>Anhang entfernen.</summary>
    void RemoveAttachment(string name);
    /// <summary>Versteckte Daten im aktuellen Stand (mit ungespeicherten Änderungen) zählen. Nicht für verschlüsselte Dokumente.</summary>
    HiddenDataReport InspectHiddenData();
    /// <summary>Speichern ohne die gewählten versteckten Daten und die gespeicherte Datei weiter bearbeiten (wie Speichern unter).</summary>
    void SaveSanitized(string path, HiddenData remove);
    /// <summary>Berechtigungspasswort nachträglich eingeben; true, wenn es stimmt (danach <see cref="HasFullAccess"/>).</summary>
    bool UnlockWithOwnerPassword(string password);

    /// <summary>
    /// Verkleinerte Fassung des aktuellen Stands (inkl. ungespeicherter Änderungen) als Dateiinhalt; das Dokument selbst
    /// bleibt unverändert. Nicht bei verschlüsselten Dokumenten.
    /// </summary>
    CompressionResult CreateCompressedCopy(CompressionOptions options, IImageCodec codec);

    // ------------------------------------------------------------------ Formulare (AcroForm)
    /// <summary>Enthält das Dokument ein ausfüllbares Formular?</summary>
    bool HasForm { get; }
    /// <summary>Formularfelder der Seite (Anzeige-Koordinaten), ohne versteckte.</summary>
    IReadOnlyList<FormField> GetFormFields(int pageIndex);
    /// <summary>Formularfeld anlegen (Name muss frei sein). Nicht für verschlüsselte Dokumente.</summary>
    void AddFormField(FormFieldDefinition field);
    /// <summary>Formularfeld mit allen Widgets entfernen.</summary>
    void RemoveFormField(string name);
    /// <summary>Wie <see cref="RemoveFormField"/>; liefert den Zustand für <see cref="RestoreFormFields"/>.</summary>
    object RemoveFormFieldForUndo(string name);
    /// <summary>
    /// Feld <paramref name="name"/> durch <paramref name="field"/> ersetzen – ganz oder gar nicht. Bleibt der Name gleich,
    /// bleibt das Feld in seiner Gruppe („Person.Name“). Liefert den Zustand für <see cref="RestoreFormFields"/>.
    /// </summary>
    object ReplaceFormField(string name, FormFieldDefinition field);
    /// <summary>
    /// Stand vor dem Entfernen oder Ersetzen wiederherstellen; spätere Formulareingaben bleiben. Wirft
    /// <see cref="PdfEditException"/>, wenn der Passwortschutz seitdem geändert wurde.
    /// </summary>
    void RestoreFormFields(object state);
    /// <summary>Bearbeitbares Feld an der Stelle (Text, Kontrollkästchen, Auswahlliste mit genau einem Widget); sonst null.</summary>
    FormFieldDefinition? GetFormFieldAt(int pageIndex, PdfPoint point);
    /// <summary>Vollständige Namen aller Formularfelder.</summary>
    IReadOnlySet<string> GetFormFieldNames();

    /// <summary>Bereiche eigener Seitennummern (leer = keine; bei verschlüsselten Dokumenten immer leer).</summary>
    IReadOnlyList<PageLabelRange> GetPageLabelRanges();
    /// <summary>Beschriftung je Seite; null = das Dokument hat keine eigenen Seitennummern.</summary>
    IReadOnlyList<string>? GetPageLabels();
    /// <summary>Eigene Seitennummern festlegen (leer = entfernen); wird beim Speichern geschrieben.</summary>
    void SetPageLabelRanges(IReadOnlyList<PageLabelRange> ranges);
    /// <summary>Mausereignis an das Formular weiterreichen (Punkt in Anzeige-Koordinaten).</summary>
    FormResult FormMouse(int pageIndex, FormMouseAction action, PdfPoint point, FormModifiers modifiers);
    /// <summary>Taste (Windows-Virtual-Key-Code, z. B. 0x08 = Rücktaste) an das fokussierte Feld.</summary>
    FormResult FormKey(int virtualKey, FormModifiers modifiers);
    /// <summary>Eingegebenen Text an das fokussierte Feld.</summary>
    FormResult FormText(string text);
    FormResult FormCommand(FormEditCommand command);
    /// <summary>Markierung im fokussierten Feld durch Text ersetzen (Einfügen).</summary>
    FormResult FormPaste(string text);
    /// <summary>Markierter Text im fokussierten Feld (für „Kopieren“).</summary>
    string FormSelectedText();
    /// <summary>Fokus vom Feld nehmen; eine laufende Eingabe wird dabei übernommen.</summary>
    FormResult FormKillFocus();
}

/// <summary>Druckfassung eines Dokuments (siehe <see cref="IPdfDocument.CreatePrintCopy"/>). Threadsicher; Dispose erst, wenn nichts mehr darauf arbeitet.</summary>
public interface IPrintDocument : IDisposable
{
    int PageCount { get; }
    /// <summary>Seitengröße in Punkten, Drehung berücksichtigt.</summary>
    (double Width, double Height) PageSize(int index);
    /// <summary>
    /// Nur Windows: Seite vektoriell in einen GDI-Gerätekontext (Drucker) zeichnen; Rechteck in Gerätepixeln.
    /// <paramref name="rotate"/>: um 90° im Uhrzeigersinn gedreht (Querformat auf Hochformatpapier).
    /// <paramref name="grayscale"/>: in Graustufen.
    /// </summary>
    void RenderToDeviceContext(int index, nint hdc, int x, int y, int width, int height, bool rotate = false, bool grayscale = false);
    /// <summary>Druckbild als Rasterbild für die Vorschau (Maßstab: Pixel je Punkt), wahlweise um 90° gedreht oder grau.</summary>
    RasterImage Render(int index, double scale, bool rotate = false, bool grayscale = false);
    /// <summary>Als PDF-Datei schreiben (z. B. für das Drucksystem unter Linux/macOS), wahlweise nur ausgewählte Seiten.</summary>
    void SaveAs(string path, IReadOnlyList<int>? pages = null);
    /// <summary>Seiten verkleinert auf Blätter setzen (mehrere Seiten pro Blatt, Broschüre) und als neue PDF-Datei schreiben.</summary>
    void SaveSheets(string path, SheetPlan layout);
}

/// <summary>Was Programme mit einem geschützten PDF tun dürfen (ohne das Berechtigungspasswort).</summary>
[Flags]
public enum PdfPermissions
{
    None = 0,
    /// <summary>Drucken (auch in hoher Qualität).</summary>
    Print = 1,
    /// <summary>Text und Bilder kopieren.</summary>
    Copy = 2,
    /// <summary>Ändern: Seiten, Anmerkungen, Formulare ausfüllen.</summary>
    Modify = 4,
    All = Print | Copy | Modify,
}

/// <summary>
/// Passwortschutz. <see cref="OpenPassword"/>: zum Öffnen (null oder leer = öffnet ohne Passwort);
/// <see cref="OwnerPassword"/>: Berechtigungspasswort, hebt die Einschränkungen auf (null = zufällig, niemand kennt es).
/// </summary>
public sealed record PdfProtection(string? OpenPassword, string? OwnerPassword, PdfPermissions Permissions = PdfPermissions.All);

/// <summary>Eine Seite auf einem Blatt: Rechteck in Punkten (Ursprung unten links), in das die Seite – Drehung berücksichtigt – gesetzt wird.</summary>
public sealed record PlacedPage(int PageIndex, double X, double Y, double Width, double Height);

/// <summary>Blätter gleicher Größe (Punkte), je Blatt die gesetzten Seiten; <see cref="Frames"/> = dünner Rahmen um jede Seite.</summary>
public sealed record SheetPlan(double Width, double Height, IReadOnlyList<IReadOnlyList<PlacedPage>> Sheets, bool Frames);

public enum FormFieldKind { Unknown, PushButton, CheckBox, RadioButton, ComboBox, ListBox, Text, Signature }

/// <summary>Ein Formularfeld-Widget. <see cref="Value"/>: aktueller Wert (Text, Auswahl bzw. Exportwert).</summary>
/// <summary>
/// Link auf einer Seite (<paramref name="Bounds"/> in Anzeige-Koordinaten): entweder ein Ziel im Dokument
/// (<paramref name="PageIndex"/> ≥ 0, <paramref name="Top"/> wie bei <see cref="OutlineItem"/>) oder eine Adresse
/// (<paramref name="Uri"/>).
/// </summary>
/// <summary>Dokumenteigenschaften (Informationsverzeichnis /Info). Leere Texte bzw. null = nicht angegeben.</summary>
public sealed record DocumentInfo(
    string Title = "", string Author = "", string Subject = "", string Keywords = "",
    string Creator = "", string Producer = "", DateTimeOffset? Created = null, DateTimeOffset? Modified = null)
{
    public static DocumentInfo Empty { get; } = new();
    public bool IsEmpty => this == Empty;
}

public sealed record PdfLink(PdfRect Bounds, int PageIndex = -1, double? Top = null, string? Uri = null)
{
    /// <summary>Kennung einer Link-Anmerkung (zum Entfernen); null bei Adressen, die nur als Text auf der Seite stehen.</summary>
    public string? Id { get; init; }
}

public sealed record FormField(string Name, PdfRect Bounds, FormFieldKind Kind, bool ReadOnly, string Value, bool IsChecked);

/// <summary>
/// Formularfeld zum Anlegen bzw. ein bestehendes, das sich bearbeiten lässt: Text (ein- oder mehrzeilig),
/// Kontrollkästchen oder Auswahlliste (Dropdown). <see cref="Bounds"/> in Anzeige-Koordinaten der Seite.
/// <see cref="Value"/>: Vorgabetext bzw. vorausgewählte Option; bei Kontrollkästchen „ja“, wenn angehakt.
/// </summary>
public sealed record FormFieldDefinition(string Name, FormFieldKind Kind, int PageIndex, PdfRect Bounds,
                                         bool Multiline = false, bool Required = false, IReadOnlyList<string>? Options = null, string Value = "",
                                         double FontSize = 0)
{
    public static bool IsSupported(FormFieldKind kind) => kind is FormFieldKind.Text or FormFieldKind.CheckBox or FormFieldKind.ComboBox;
    public bool IsChecked => Kind == FormFieldKind.CheckBox && Value.Length > 0;
}

public enum FormMouseAction { Move, Down, Up, DoubleClick }

public enum FormEditCommand { SelectAll, Undo, Redo, Cut }

[Flags]
public enum FormModifiers { None = 0, Shift = 1, Control = 2, Alt = 4 }

/// <summary>
/// Ergebnis eines Formular-Ereignisses. <see cref="Changed"/>: ein Feldwert hat sich geändert.
/// <see cref="FocusPage"/>: Seite des fokussierten Felds (null = kein Fokus). <see cref="Repaint"/>: neu zu zeichnende Seiten.
/// </summary>
public sealed record FormResult(bool Handled, bool Changed, int? FocusPage, IReadOnlyList<int> Repaint)
{
    public static readonly FormResult None = new(false, false, null, []);
}

/// <summary>Basis aller Engine-Fehler; <see cref="Exception.Message"/> ist für Nutzer formuliert.</summary>
public class PdfException(string message, Exception? inner = null) : Exception(message, inner);
public class PdfOpenException(string message, Exception? inner = null) : PdfException(message, inner);
public class PdfPasswordRequiredException(string path, string? message = null) : PdfException(message ?? Strings.Pdf_PasswordRequired)
{
    public string FilePath { get; } = path;
}
public sealed class PdfWrongPasswordException(string path) : PdfPasswordRequiredException(path, Strings.Pdf_WrongPassword);
public sealed class PdfSaveException(string message, Exception? inner = null) : PdfException(message, inner);
public sealed class PdfEditException(string message, Exception? inner = null) : PdfException(message, inner);

public readonly record struct PdfPoint(double X, double Y);

/// <summary>
/// Eintrag der Ebenenliste (Optional Content) in der Reihenfolge des Dokuments: eine Ebene (<see cref="Id"/> &gt; 0,
/// schaltbar) oder eine Überschrift (<see cref="Id"/> = 0). <see cref="Depth"/> = Einrückung.
/// </summary>
public sealed record PdfLayer(int Id, string Name, bool Visible, int Depth, bool Locked = false)
{
    public bool IsHeading => Id == 0;
}

/// <summary>Suchoptionen; die Werte entsprechen den PDFium-Flags (FPDF_MATCHCASE, FPDF_MATCHWHOLEWORD).</summary>
[Flags]
public enum SearchOptions { None = 0, MatchCase = 1, WholeWord = 2 }

/// <summary>Ausgewählter Text einer Seite: Zeilenrechtecke (Anzeige-Koordinaten) und der Text selbst.</summary>
/// <summary>
/// Eine Textzeile: Text, Rechteck (Anzeige-Koordinaten), häufigste Schriftgröße in Punkt (wie auf der Seite dargestellt,
/// also samt Skalierung durch die Textmatrix) und ob sie überwiegend fett gesetzt ist.
/// </summary>
public sealed record TextLine(string Text, PdfRect Bounds, double FontSize, bool Bold);

public sealed record TextSpan(IReadOnlyList<PdfRect> Rects, string Text)
{
    public static readonly TextSpan Empty = new([], "");
    public bool IsEmpty => Rects.Count == 0;
}

/// <summary>Ein Wort einer Seite (Anzeige-Koordinaten).</summary>
public readonly record struct TextWord(string Text, PdfRect Bounds);

/// <summary>RGB-Farbe (0–255).</summary>
public readonly record struct PdfColor(byte R, byte G, byte B)
{
    public static PdfColor FromHex(string hex) =>
        TryFromHex(hex) ?? throw new FormatException(string.Format(Strings.Pdf_InvalidColor, hex));

    /// <summary>„#RRGGBB“ lesen; null bei anderem Inhalt (z. B. aus fremden PDFs).</summary>
    public static PdfColor? TryFromHex(string? hex)
    {
        var s = hex?.Trim().TrimStart('#') ?? "";
        if (s.Length != 6 || !uint.TryParse(s, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var v)) return null;
        return new PdfColor((byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    public string ToHex() => $"#{R:X2}{G:X2}{B:X2}";
}

/// <summary>
/// Art einer Anmerkung. <see cref="Line"/> und <see cref="Arrow"/> werden als Freihand-Anmerkung (/Ink) mit eigener
/// Kennung gespeichert (siehe <see cref="LineShape"/>): PDFium erzeugt für /Line kein Erscheinungsbild.
/// </summary>
public enum AnnotationKind { Highlight, Underline, StrikeOut, Rectangle, Ellipse, Ink, Note, FreeText, Stamp, Line, Arrow, Other }

/// <summary>
/// Anmerkung in Anzeige-Koordinaten der Seite (Punkte, gedreht, y nach unten). <see cref="Id"/> entspricht dem PDF-Schlüssel /NM.
/// Für alle Arten außer <see cref="AnnotationKind.Other"/> lässt sich die Anmerkung aus diesen Daten vollständig neu erzeugen.
/// </summary>
public sealed record Annotation(
    string Id,
    AnnotationKind Kind,
    PdfRect Bounds,
    PdfColor Color,
    string Contents = "",
    double LineWidth = 2,
    double FontSize = 14,
    IReadOnlyList<PdfRect>? Quads = null,
    IReadOnlyList<IReadOnlyList<PdfPoint>>? Strokes = null,
    double Opacity = 1,
    PdfColor? Fill = null)
{
    public bool IsEditable => Kind != AnnotationKind.Other;
    /// <summary>Rechteck und Ellipse können gefüllt werden (/IC).</summary>
    public bool CanFill => Kind is AnnotationKind.Rectangle or AnnotationKind.Ellipse;
    /// <summary>Deckkraft (/CA) gilt für alle Arten außer Freitext (dessen Farbe steht im Text-Erscheinungsbild).</summary>
    public bool HasOpacity => Kind is not (AnnotationKind.FreeText or AnnotationKind.Other);
    public bool IsTextMarkup => Kind is AnnotationKind.Highlight or AnnotationKind.Underline or AnnotationKind.StrikeOut;

    public static string NewId() => "vellura-" + Guid.NewGuid().ToString("N");

    /// <summary>Um (dx, dy) verschobene Kopie (gleiche Id).</summary>
    public Annotation Offset(double dx, double dy) => this with
    {
        Bounds = Move(Bounds, dx, dy),
        Quads = Quads?.Select(q => Move(q, dx, dy)).ToArray(),
        Strokes = Strokes?.Select(s => (IReadOnlyList<PdfPoint>)s.Select(p => new PdfPoint(p.X + dx, p.Y + dy)).ToArray()).ToArray(),
    };

    private static PdfRect Move(PdfRect r, double dx, double dy) => new(r.X0 + dx, r.Y0 + dy, r.X1 + dx, r.Y1 + dy);
}

/// <summary>In das PDF eingebettete Datei (Dokument-Anhang). <see cref="Index"/> gilt nur bis zur nächsten Änderung.</summary>
public sealed record PdfAttachment(int Index, string Name, long Size, DateTimeOffset? Modified)
{
    /// <summary>Als Dateiname brauchbar: ohne Pfad, Steuer- und verbotene Zeichen (Namen im PDF sind frei wählbar).</summary>
    public string FileName => SafeFileName(Name);

    public static string SafeFileName(string name)
    {
        var file = name.Replace('\\', '/');
        file = file[(file.LastIndexOf('/') + 1)..];
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var sb = new System.Text.StringBuilder();
        foreach (var c in file)
            sb.Append(char.IsControl(c) || invalid.Contains(c) || c is '<' or '>' or ':' or '"' or '|' or '?' or '*' ? '_' : c);
        var clean = sb.ToString().Trim().TrimEnd('.', ' ');
        if (clean is "" or "." or "..") return "Anhang";
        // Reservierte Gerätenamen unter Windows (CON, NUL, COM1 …)
        var stem = System.IO.Path.GetFileNameWithoutExtension(clean).ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL" || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])))
            clean = "_" + clean;
        return clean.Length > 200 ? clean[..(200 - System.IO.Path.GetExtension(clean).Length)] + System.IO.Path.GetExtension(clean) : clean;
    }
}

/// <summary>Arten versteckter Daten, die sich vor dem Weitergeben entfernen lassen.</summary>
[Flags]
public enum HiddenData
{
    None = 0,
    /// <summary>Dokumenteigenschaften, XMP-Metadaten, Programmdaten, Vorschaubilder.</summary>
    Metadata = 1,
    /// <summary>Kommentare und Markierungen (nicht Links und Formularfelder).</summary>
    Comments = 2,
    /// <summary>Eingebettete Dateien und Dateianhang-Kommentare.</summary>
    Attachments = 4,
    /// <summary>JavaScript, Zusatzaktionen und Aktionen, die Programme starten oder Daten senden.</summary>
    Scripts = 8,
    All = Metadata | Comments | Attachments | Scripts,
}

/// <summary>Gefundene versteckte Daten (Anzahl der Einträge je Art).</summary>
public sealed record HiddenDataReport(int Metadata, int Comments, int Attachments, int Scripts)
{
    public int Count(HiddenData kind) => kind switch
    {
        HiddenData.Metadata => Metadata,
        HiddenData.Comments => Comments,
        HiddenData.Attachments => Attachments,
        HiddenData.Scripts => Scripts,
        _ => 0,
    };
}

/// <summary>Verfasser und letzte Änderung einer Anmerkung (beides kann fehlen).</summary>
public sealed record AnnotationInfo(string Author, DateTimeOffset? Modified);

/// <summary>Bereich von Seitenobjekten (Index in der Objektliste der Seite).</summary>
public readonly record struct PageObjectRange(int First, int Count);

public enum StandardFont { Helvetica, TimesRoman, Courier }

public enum StampAlign { Left, Center, Right }

/// <summary>Zeichenvorrat der PDF-Standardschriften (WinAnsi): Latin-1 plus einige Sonderzeichen.</summary>
public static class StandardFontText
{
    private const string WinAnsiExtra = "€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ";

    /// <summary>Zeichen, die die Standardschriften nicht darstellen können, durch „?“ ersetzen.</summary>
    public static string Sanitize(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var rune in text.EnumerateRunes()) // Emoji usw. (Ersatzpaare) werden zu einem einzigen „?“
        {
            var s = rune.ToString();
            sb.Append(FirstUnsupported(s) is null ? s : "?");
        }
        return sb.ToString();
    }

    /// <summary>Erstes Zeichen, das die Standardschriften nicht darstellen können; null = alles darstellbar.</summary>
    public static char? FirstUnsupported(string text)
    {
        foreach (var c in text)
            if (c < ' ' || (c > '~' && c < '\u00A0') || (c > '\u00FF' && !WinAnsiExtra.Contains(c)))
                return c;
        return null;
    }
}

/// <summary>
/// Eine Zeile Text als festen Seiteninhalt (Wasserzeichen, Kopf-/Fußzeile), in Anzeige-Koordinaten der Seite:
/// <paramref name="Anchor"/> ist je nach <paramref name="Align"/> der linke, mittlere oder rechte Punkt der Grundlinie –
/// bei <paramref name="CenterVertically"/> die Mitte der Zeilenhöhe. <paramref name="Angle"/> in Grad gegen den Uhrzeigersinn.
/// <paramref name="FitWidth"/> &gt; 0 skaliert die Schrift so, dass die Zeile so breit wird (statt <paramref name="FontSize"/>).
/// </summary>
public sealed record TextStamp(string Text, PdfPoint Anchor, double FontSize, PdfColor Color,
                               StampAlign Align = StampAlign.Center, bool CenterVertically = false,
                               double Angle = 0, double Opacity = 1, bool Bold = false, double FitWidth = 0);
