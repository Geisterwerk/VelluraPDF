# VelluraPDF – Architektur

## Technologie

| Thema | Entscheidung | Begründung |
|---|---|---|
| Plattform | Native Desktop-App (Windows, Linux, macOS) | Lokale Verarbeitung, kein Cloud-Zwang |
| Sprache | C# / .NET 10 | Performance, Tooling, einfache Weitergabe als Self-contained-Build |
| UI | Avalonia 12 + Fluent-Theme, MVVM (CommunityToolkit.Mvvm) | Natives, eigenständig gezeichnetes UI ohne Web-Technik; modernes Design inkl. Dark Mode |
| PDF-Engine | PDFium (Google, BSD-3) über eigene schlanke P/Invoke-Bindings | Sehr schnelles Rendering, Reparatur defekter Dateien, Verschlüsselung, Seitenbearbeitung; MIT-kompatibel |

Alle Abhängigkeiten stehen unter freizügigen Lizenzen, die eine Weitergabe unter MIT erlauben (siehe
`THIRD-PARTY-NOTICES.md`); die vollständigen Lizenztexte liegen in `licenses/` und werden zusammen mit `LICENSE` und
`THIRD-PARTY-NOTICES.md` beim Bauen neben das Programm kopiert. Die Texte zu PDFium stammen aus den Releases von
pdfium-binaries, die der nativen SkiaSharp-Bibliotheken und der .NET-Laufzeit aus den jeweiligen NuGet-Paketen – bei
einem Versionswechsel dieser Pakete bitte mit aktualisieren.

## Projekte und Schichten

```
src/VelluraPdf.App      Avalonia-UI: Fenster, PageCanvas, ViewModels, Dialoge     ─┐ UI-Thread
src/VelluraPdf.Core     DocumentSession, DocumentWorker, RenderService, Search,     │ kein UI-Framework
                        Commands + EditHistory (Undo/Redo)                           │
src/VelluraPdf.Engine   IPdfEngine/IPdfDocument + PDFium-Adapter (Native.cs)        ─┘ kein UI-Framework
tests/VelluraPdf.Tests      Engine- und Core-Tests (inkl. verschlüsselter Test-PDFs, 5000-Seiten-Lasttest)
tests/VelluraPdf.App.Tests  Headless-UI-Tests (Avalonia Headless + Skia)
```

* **Engine** kennt nur ihre Schnittstelle (`Abstractions.cs`). `Pdfium/Native.cs` ist die einzige Stelle mit
  nativen Aufrufen. Eine andere Engine = neue `IPdfEngine`-Implementierung, nichts sonst ändert sich.
  PDFium ist nicht threadsicher; die Engine serialisiert deshalb intern über eine globale Sperre.
* **Core** ist UI-unabhängig und testbar. `RenderService<TImage>` ist generisch über den Bildtyp; die App
  liefert die Umwandlung Raster → Avalonia-Bitmap, die bereits im Worker-Thread läuft.
* **App** zeichnet nur. `PageCanvas` ist *ein* Control, das ausschließlich sichtbare Seiten zeichnet – keine
  Steuerelemente pro Seite, dadurch bleiben auch sehr große Dokumente flüssig.

## Datenfluss

```
Öffnen ──► DocumentSession.OpenAsync ──► Worker: Engine.Open, Seitengrößen, Gliederung
                                         └► UI-Thread (await): Zustand setzen, Opened-Event
Scrollen ─► DocumentView meldet sichtbare Seiten ─► RenderService.Request(seite, skalierung)
           ├► Cache-Treffer: sofort zeichnen (sonst bestes vorhandenes Bild skaliert als Platzhalter)
           └► Worker rendert; verwirft Aufträge für alte Revision / nicht mehr sichtbare Seiten
              └► Rendered-Event ─► Canvas neu zeichnen
Bearbeiten ─► Session.Execute(cmd) ─► History.Push ─► Worker: cmd.Do + neue Seiteninfos
           └► Revision+1 ─► Cache ungültig ─► Ansicht/Miniaturen aktualisieren
Speichern ─► Worker: FPDF_SaveAsCopy in Temp-Datei ─► atomar ersetzen (bei Quelle: schließen, ersetzen, neu öffnen)
Einfügen ─► Worker: Quelle öffnen, Seiten-Snapshot, schließen ─► InsertPagesCommand (rückgängig = Seiten wieder löschen)
Bilder ──► ImagePages (Core: JPEG-Kopf/EXIF lesen, sonst dekodieren, Seitengröße) ─► Engine.CreateImagePages ─► Snapshot
           └► wie „Einfügen“; zum Öffnen: Snapshot in Temp-Datei, öffnen, sofort löschen, als unbenannt markieren
Teilen ──► SplitPlanner (Core, rein rechnerisch) ─► je Teil: neues Dokument, Seiten importieren, Temp-Datei, atomar verschieben
Export ─► ExportPlanner (Core) ─► Bilder: je Seite Engine.Render (dpi/72) im Worker, PNG/JPEG per SkiaImageCodec; Text: GetPageText aller Seiten → eine .txt; Bilder: Engine.GetEmbeddedImages (Seitenobjekte inkl. Formular-XObjects; reines DCT-JPEG in RGB/Grau roh, sonst FPDFImageObj_GetBitmap → PNG), doppelte über SHA-256 der Rohdaten
Wasserzeichen/Kopfzeile (WatermarkDialog, HeaderFooterDialog auf StampDialogBase) ─► StampPlanner (Core: Positionen, Platzhalter, Nummern) ─► AddTextStampsCommand ─► Engine.InsertTextStamps: Helvetica-Textobjekt messen, ausrichten, drehen, Deckkraft über Füllfarben-Alpha; Undo = RemovePageObjects
Zuschneiden ─► CropPagesCommand ─► Engine.CropPages: Ränder (Anzeige-Ausrichtung) über Geometry in Seitenkoordinaten → FPDFPage_SetCropBox; Undo setzt die alten Boxen; weiße Ränder erkennt CropPlanner (Core) auf der gerenderten Seite
Seiten pro Blatt ─► SheetPlanner.Plan (Raster, Blattausrichtung, Broschüren-Reihenfolge) ─► Druckfassung.SaveSheets
    (je Quellseite FPDF_NewXObjectFromPage, Form-Objekt skaliert/verschoben, optional Rahmen) ─► neue Datei, neuer Tab
Lesezeichen aus Überschriften ─► Engine.GetTextLines (Zeilen mit wirksamer Schriftgröße = FPDFText_GetFontSize × Skalierung
    der Zeichenmatrix, fett über Gewicht/ForceBold/Schriftname) ─► HeadingPlanner.Detect/BuildOutline ─► SetOutlineCommand
Leere Seite ─► AddBlankPageCommand ─► Engine.InsertBlankPage (FPDFPage_New, Lesezeichen nachgeführt); rückgängig = Seite löschen
```

**Anmerkungen** sind echte PDF-Annotationen (Highlight, Underline, StrikeOut, Square, Circle, Ink, Text, FreeText).
Die Engine liefert sie als `Annotation`-Datensätze in Anzeige-Koordinaten; jede trägt eine stabile Kennung (`/NM`).
Bearbeiten heißt immer: Befehl (`Add`/`Remove`/`ReplaceAnnotationCommand`) – Verschieben, Umfärben und Textänderungen
ersetzen die Anmerkung durch eine neue Fassung mit derselben Kennung. Erscheinungsbilder (`/AP`) erzeugt PDFium sofort,
damit andere Programme die Anmerkungen identisch anzeigen.

**Buchansicht:** `PageCanvas` ordnet die Seiten in Zeilen an – eine Seite je Zeile oder eine Doppelseite
(`PageLayout`). Welche Seiten eine Zeile bilden, bestimmt `Spreads` (bei „Titelseite einzeln“ steht Seite 1 allein
rechts). Seiten einer Zeile teilen die Oberkante; die linke Seite liegt rechtsbündig an der Fuge, die rechte
linksbündig. Trefferprüfung (`PageAt`), sichtbarer Bereich und Blättern arbeiten zeilenweise, Zeichnen und Auswählen
bleiben unverändert seitenbezogen.

**Werkzeugleiste und freier Rand:** Die schwebende Werkzeugleiste ordnet ihre Knöpfe mit `ToolbarPanel` in eine
Spalte, bei zu wenig Höhe in zwei (Teilung an der ausgewogensten Trennlinie); reicht auch das nicht, scrollt
`ToolbarScrollViewer`, der dem Panel die tatsächlich verfügbare Höhe weitergibt. Damit die Leiste keine Seite verdeckt,
hält `PageCanvas.LeftSpace` ihre Breite links frei: Seiten (und die Fuge der Buchansicht) werden in der Fläche rechts
davon zentriert, „Seitenbreite“/„Ganze Seite“ rechnen mit dieser Fläche, und die Navigationsleiste ist über ihr
zentriert. Unten sorgt `BottomSpace` dafür, dass sich die letzte Seite unter der Navigationsleiste hervorscrollen lässt.

**Präsentation:** `PresentationWindow` ist ein randloses Vollbildfenster, das dem Hauptfenster gehört. Es zeichnet
die aktuelle Seite eingepasst auf Schwarz und holt die Bilder aus dem `RenderService` des Dokuments (in
Bildschirmauflösung, Nachbarseiten werden vorab angefordert). `IDialogService.PresentAsync` wartet auf das Schließen
und liefert die zuletzt gezeigte Seite zurück, zu der die Ansicht dann springt.

**Unterschriften** zeichnet der Dialog in einem eigenen Steuerelement (`SignaturePad`); `SavedSignature` (Core)
verschiebt die Striche in den Ursprung und merkt Maße, Farbe und Strichstärke. `SignatureStore` legt bis zu fünf
Unterschriften in `signatures.json` neben `recent.json` ab (nur lokal; unter Windows mit DPAPI für den Benutzer verschlüsselt, `LocalProtection`, sonst Dateirechte nur für den Eigentümer; ältere Klartext-Dateien werden beim Laden verschlüsselt neu geschrieben). Beim Setzen werden die Striche unverzerrt in
den Zielrahmen eingepasst und als Freihand-Anmerkung (`/Ink`, Inhalt „Unterschrift“) eingefügt; die Strichstärke wird
mitskaliert. Eine kryptografische Signatur (Zertifikat, `/Sig`-Feld) entsteht dabei bewusst nicht.

**Digitale Signaturen prüfen:** `PdfiumSignatures` (Engine) liest Signaturwert, `/ByteRange` und Angaben über PDFium und
liefert dazu genau die Bytes der geöffneten Datei. PDFium kennt nur Felder der obersten Ebene; stehen mehr Signaturen in der Datei,
durchsucht `PdfSignatureFields` den ganzen Feldbaum. `SignatureCheck` (Core) prüft ohne Netzzugriff: Die signierten Bereiche
müssen am Dateianfang beginnen und dürfen nur den Signaturwert auslassen, hinter der CMS-Struktur dürfen nur Nullen stehen,
sie darf keinen eigenen Inhalt mitbringen; dann folgen Hash, CMS-Signatur, *signing-certificate* und Zeitstempel. Das Ergebnis sind zwei
getrennte Antworten, `SignatureIntegrity` (unverändert, ergänzt, verändert, nicht prüfbar) und `SignerTrust` (System, Nutzer,
unbekannt, abgelaufen). Grundsatz: im Zweifel „nicht prüfbar“, nie „gültig“. Ein Zertifikat, dessen Verwendungszweck nicht zum
Unterschreiben passt (z. B. für Webserver), gilt nie als bekannt. `TrustedSigners` merkt sich Zertifikate, denen der Nutzer vertraut
(`trusted-signers.json`). Die Tests signieren mit selbst erzeugten Zertifikaten (`TestSigner`).

**Stempel** sind echte `/Stamp`-Anmerkungen mit dem Eigenschlüssel `VelluraStamp` (nur solche liest die Engine als
`AnnotationKind.Stamp`, fremde Stempel bleiben „Sonstige“). Der Inhalt ist der Text, eine optionale zweite Zeile
(z. B. das Datum) wird kleiner gesetzt. `StampLayout` (Engine) teilt Rahmen und Zeilen mit den Laufweiten von
Helvetica-Bold auf; danach baut `PdfiumAnnotations` das Erscheinungsbild per `FPDFAnnot_AppendObject` aus einem
Pfad (abgerundeter Rahmen) und Textobjekten in Helvetica-Bold – über `Geometry.ToPage`, damit der Stempel auch auf
gedrehten Seiten aufrecht steht. Die Vorschau in `PageCanvas` nutzt dasselbe Layout. Verschieben, Umfärben und
Textänderungen laufen wie bei anderen Anmerkungen über `ReplaceAnnotationCommand`, das Erscheinungsbild wird neu gebaut.

**Ebenen (Optional Content):** PDFium hat dafür keine Funktionen, rendert aber nach `/OCProperties /D`. `PdfLayers`
liest Ebenen, Gruppen (`/Order`) und Sichtbarkeit aus den Bytes und schreibt eine geänderte Sichtbarkeit als
`/BaseState /ON` plus `/OFF`-Liste. Umschalten ist nur Ansicht: `PdfiumLayers` merkt die Schalter, sichert beim ersten
Umschalten den ursprünglichen `/D`-Eintrag und öffnet das Dokument über `RewriteAndReopen` neu, das die Schalter bei
jedem Neuöffnen anwendet (auch nach dem Speichern, `ReopenAfterSave`). `SaveTransform` setzt beim Speichern den
ursprünglichen `/D`-Eintrag unverändert zurück; Druck und Bildexport arbeiten mit dem geöffneten Dokument und zeigen
die aktuelle Sichtbarkeit. Die Sitzung meldet das Neuzeichnen über `ContentRefreshed` – kein Bearbeitungsschritt,
Verlauf und „geändert“ bleiben unberührt. Eigene Vorgaben einer Ebene (`/Usage`, `/Intent`) gehen in PDFium der
Standardkonfiguration vor; beim Umschalten werden sie deshalb umbenannt (`/VelluraUsage`, `/VelluraIntent`) und beim
Speichern und Kopieren zurückbenannt (`RestoreUsage`). Verschlüsselte Dokumente zeigen keine Ebenen (Namen sind verschlüsselt).

**Reduzieren (Flatten):** `FlattenCommand` ruft `IPdfDocument.FlattenPages` auf; `PdfiumFlatten` brennt die Seiten mit
`FPDFPage_Flatten` ein (vorher `FORM_OnAfterLoadPage`, damit ausgefüllte Felder ein Erscheinungsbild haben). PDFium
entfernt dabei auch Links – selbst versteckte –, deshalb parkt `PdfFlattenLinks` deren Verweise vorher im Katalog
(`/VelluraKeptLinks`) und hängt dieselben Objekte danach wieder an. `PdfFormFieldWriter.PruneOrphans` streicht Felder,
deren Widgets auf keiner Seite mehr stehen, aus `/AcroForm` (ebenso ein XFA-Formular); danach wird das Dokument über
`RewriteAndReopen` neu geöffnet. Rückgängig läuft über den Dateistand (`PdfiumFileState`, siehe unten); scheitert ein
Schritt, wird der Stand von vorher sofort wiederhergestellt.

**Linien und Pfeile** (Werkzeuge I und A) sind Freihand-Anmerkungen (`/Ink`) mit dem Eigenschlüssel `VelluraShape`
(`line` bzw. `arrow`), denn PDFium erzeugt für `/Line` kein Erscheinungsbild und kann `/L` und `/LE` nicht schreiben.
Andere Programme zeigen sie deshalb als Freihandstriche. Im `Annotation`-Datensatz steht nur ein Strich aus Anfangs-
und Endpunkt; die offene Pfeilspitze (30°, Länge mit der Strichstärke wachsend, höchstens die halbe Linie) berechnet
`LineShape` (Engine) beim Schreiben und für die Vorschau in `PageCanvas` gleich. Beim Lesen zählt nur der erste Strich.
`LineShape.Snap` rastet beim Zeichnen mit Umschalt in 15°-Schritten ein; die Auswahl per Klick trifft nur nahe am
Strich (`LineShape.Distance`), nicht im umgebenden Rechteck.

**Dokumenteigenschaften** (/Info) liest PDFium (`FPDF_GetMetaText`, `FPDF_GetFileVersion`), schreiben kann es sie
nicht. Wie bei den Lesezeichen hält das Dokument Änderungen selbst (`_info`: neue Werte, dazu `Strip` = alles entfernen)
und `PdfInfoWriter` setzt sie beim Speichern (und beim Komprimieren) in die von PDFium geschriebene Datei: neues
/Info im Trailer – eigene Einträge anderer Programme bleiben, außer beim Entfernen –, die XMP-Metadaten des Katalogs
entfallen immer, weil Acrobat & Co. sonst die alten Angaben aus dem XMP zeigen. „Metadaten entfernen“ streicht
zusätzlich /Metadata und /PieceInfo aus allen Objekten; nicht mehr erreichbare Objekte schreibt `PdfObjectFile` nicht.
Rückgängig über `SetInfoCommand`/`RemoveMetadataCommand` (Stand wie bei `RestoreOutline`). Verschlüsselte Dokumente:
nur Anzeige, weil /Info dort mitverschlüsselt ist.

**Links** liest die Engine je Seite (`GetLinks`): Link-Anmerkungen über `FPDFLink_Enumerate` – Ziel aus `/Dest` bzw. einer
`/GoTo`-Aktion (Seite und Position wie bei Lesezeichen) oder Adresse aus einer `/URI`-Aktion – und zusätzlich als Text
geschriebene Adressen (`FPDFLink_LoadWebLinks`), sofern dort nicht schon eine Link-Anmerkung liegt. `/GoToR`, `/Launch`
und JavaScript-Aktionen liefert sie bewusst nicht. Das ViewModel hält die Links je Seite im Zwischenspeicher (wie die
Formularfelder); die Ansicht zeigt im Auswahl-Werkzeug darüber eine Hand und das Ziel als Tooltip. Ein einfacher Klick
(ohne Ziehen, sonst bleibt es Textauswahl) springt im Dokument oder öffnet die Adresse – aber nur `http`, `https` und
`mailto` (`MainViewModel.IsSafeUri`); andere Schemata könnten aus einem PDF heraus Dateien öffnen oder Programme starten.
Sprünge laufen über `MainViewModel.JumpTo`, das die Stelle davor (`IViewport.CurrentPosition`) für **Zurück/Vor** merkt
(je Tab, höchstens 50 Stellen; ein neuer Sprung verwirft den Vor-Verlauf). Öffnen, Schließen und Seitenumbauten
(`!Session.LayoutUnchanged`) leeren den Verlauf, weil die gemerkten Seitenzahlen dann nicht mehr stimmen.

**Text auswählen und kopieren** nutzt dieselbe Zeichensuche wie das Markieren (`FPDFText_GetCharIndexAtPos`, daneben
das nächstgelegene Zeichen auf etwa gleicher Höhe): Die Engine liefert für zwei Punkte einen `TextSpan` aus
Zeilenrechtecken (`FPDFText_GetRect`) und Text (`FPDFText_GetText`, Steuerzeichen wie weiche Trennstriche entfernt).
Die Auswahl ist reiner Ansichtszustand im ViewModel, ändert das Dokument nicht und wird bei jeder Bearbeitung
aufgehoben. Für den Textcursor hält das ViewModel je Seite die Zeilenrechtecke im Zwischenspeicher.
Deckkraft steht als Standardeintrag `/CA` (Alphawert von `FPDFAnnot_SetColor`), die Füllfarbe von Rechteck und
Ellipse als `/IC`; PDFiums Erscheinungsbilder berücksichtigen beides. Weil PDFium Farben nicht mehr ausliest, sobald
ein Erscheinungsbild existiert, legt die Engine zusätzlich Kopien in `/VelluraColor` und `/VelluraFill` ab.
Die freie Farbwahl („Weitere Farben …“) ist aus Avalonias Farb-Bausteinen (`ColorSpectrum`, `ColorSlider`)
zusammengesetzt und gleicht über HSV ab; zuletzt frei gewählte Farben merkt sich `RecentColors` (Core) in
`colors.json` neben `recent.json`.

**Formulare** (AcroForm) bedient PDFium selbst (`fpdf_formfill.h`): Beim Laden entsteht eine Formularumgebung,
Seiten werden mit `FPDF_FFLDraw` zusätzlich um die Felder ergänzt gezeichnet. Die Ansicht reicht Maus- und
Tastaturereignisse im Auswahlwerkzeug an `IPdfDocument.FormMouse/FormKey/FormText` weiter (Punkte in
Anzeige-Koordinaten); PDFium kümmert sich um Fokus, Schreibmarke, Auswahllisten und Erscheinungsbilder. Die Seite mit
dem aktiven Feld bleibt in der Engine geöffnet, bis eine andere Seite bedient wird; jede strukturelle Änderung
(Seiten, Anmerkungen, Inhalte, Speichern) schließt sie vorher und übernimmt dabei die laufende Eingabe. Nach einem
Ereignis rendert der `RenderService` nur die betroffene Seite neu (`InvalidatePage`: neue Seiten-Epoche im
Cache-Schlüssel, das alte Bild bleibt bis dahin als Platzhalter). Feldwerte gehören nicht zum Rückgängig-Verlauf;
`DocumentSession.FormDirty` markiert das Dokument als geändert, Strg+Z wirkt im fokussierten Feld auf dessen Eingabe.
Unter Windows darf ein Buchstaben-`KeyDown` nicht als verarbeitet gelten, sonst unterdrückt Avalonia das Zeichen
(`WM_CHAR`) – deshalb sperrt die Ansicht bei Feldfokus nur die Werkzeug-Kürzel.

**Drucken** arbeitet immer mit einer **Druckfassung** (`IPdfDocument.CreatePrintCopy`): eine unverschlüsselte Kopie
im Speicher, in der Formularfelder und druckbare Anmerkungen fest im Seiteninhalt stehen (`FPDFPage_Flatten`;
fehlende Feld-Erscheinungsbilder erzeugt vorher eine Formularumgebung auf der Kopie). Nötig, weil PDFium beim
GDI-Druck keine Formularfelder zeichnet; außerdem bleibt so die Feld-Hervorhebung der Ansicht weg. Eingebrannt wird
je Seite erst bei Bedarf, damit die Vorschau auch bei großen Dokumenten sofort erscheint; die Kopie ist threadsicher.
Ablauf (`PrintDialogService`): Drucker ermitteln, Druckfassung aller Seiten erzeugen, eigener Dialog `PrintDialog`
mit Vorschau, dann druckt ein `IPrinterBackend`. Der Dialog fragt das Backend nach den Fähigkeiten des Druckers
(Papierformate, Farbe, Duplex) und nach den Papiermaßen der gewählten Einstellungen. Die Vorschau rendert die
Druckfassung (`IPrintDocument.Render`, wahlweise grau) und legt sie mit denselben Papiermaßen und derselben
`PrintLayout`-Berechnung aufs Blatt wie der Druck selbst (Core, testbar): Seiten, die nicht zur Papierausrichtung
passen, werden gedreht; Skalierung „Standard“ (nur verkleinern), „anpassen“ oder Prozent, mittig. Bei mehreren
Seiten pro Blatt wählt `PrintLayout.Grid` das Raster, dessen Zellen am besten zur Seite passen (2 Hochformatseiten
auf Hochformatpapier liegen gedreht untereinander). `PrintLayout.SideOrder` bestimmt die Reihenfolge der Blattseiten
für Kopien (sortiert oder nicht); beidseitig beginnt jede Kopie auf einem neuen Blatt.
*Windows* (`WindowsPrinterBackend`): Drucker aus dem Spooler (`EnumPrinters`), Einstellungen als DEVMODE je Drucker
(„Druckereinstellungen …“ öffnet `DocumentProperties` des Treibers; Ausrichtung, Papier, Farbe und Duplex von dort
übernimmt der Dialog), Fähigkeiten über `DeviceCapabilities`, Papiermaße über `CreateIC`/`GetDeviceCaps`. Gedruckt wird mit `CreateDC` und diesem DEVMODE; `StartDoc`/`EndDoc`
laufen im UI-Thread (z. B. „Microsoft Print to PDF“ fragt dort nach dem Dateinamen), die Seiten zeichnet ein
Hintergrund-Thread vektoriell mit `FPDF_RenderPage`. Kopien erzeugt VelluraPDF selbst (sortiert oder nicht).
*Linux/macOS* (`CupsPrinterBackend`): Drucker aus `lpstat`, Papierformate, Farbe und Duplex aus `lpoptions -l`, die
gewählten Seiten der Druckfassung gehen als temporäre PDF-Datei an `lp` (mit `media`, `print-color-mode`, `sides`,
`number-up` und Skalierung) und werden danach gelöscht. Ein Test druckt unter Windows echt mit „Microsoft Print to
PDF“ in eine Datei (`WindowsPrinterBackend.PrintToFile`), sofern der Drucker vorhanden ist.

**Bilder und Text** werden dagegen fester Seiteninhalt (Seitenobjekte, `FPDFPage_GenerateContent`). Rückgängig entfernt
genau die eingefügten Objekte (Objektbereich der Seite); bestehender Inhalt bleibt unangetastet. Bilddateien dekodiert die
App (Skia) und übergibt reine BGRA-Pixel – die Engine kennt keine Bildformate.

**Seiten mit Formularfeldern:** PDFium lässt beim Kopieren von Seiten `/Parent` der Widgets unverändert; der Eintrag
verweist danach auf das geschlossene Quelldokument, und das nächste Laden der Seite stürzt ab. `PdfSnapshotFields`
macht die Felder einer Seiten-Kopie deshalb eigenständig (geerbte Einträge übernehmen, `/Parent` entfernen; aus
„Person.Ort“ wird „Person_Ort“). Rückgängig nach dem Löschen solcher Seiten setzt keine Kopie ein, sondern öffnet den
Dateistand von vorher, damit die Felder zum Formular gehören. Nur nach geändertem Passwortschutz bleibt es bei der Kopie.
Beim Einfügen, Extrahieren und Zusammenführen trägt `PdfFormAdopter` die kopierten Felder in `/AcroForm` des neuen
Dokuments ein, samt Schriften und Vorgaben aus `/DR` und `/DA` der Quelle – sonst könnte sie niemand ausfüllen. Mehrere
Widgets eines Felds bekommen wieder ein gemeinsames Eltern-Feld. Schon vergebene Namen werden zu „Name_2“, denn
gleichnamige Felder hätten einen gemeinsamen Wert. Extrahierte Dateien behalten Feldgruppen („Person.Ort“). Rückgängig
nach dem Einfügen läuft über den Dateistand.

**Rückgängig über den Dateistand** (`PdfiumFileState`): Was sich nicht einzeln zurücknehmen lässt – Schwärzen,
Reduzieren, Formularfelder ändern oder entfernen, Formularseiten löschen oder einfügen –, läuft in `WithFileState`. Das hält die Datei
von vorher im Speicher und stellt sie wieder her, auch wenn die Änderung mittendrin scheitert. Formulareingaben stehen
nicht im Verlauf; was seit der Änderung eingetragen wurde, wird nach dem Zurücksetzen erneut eingetragen. Nach geändertem
Passwortschutz wird Rückgängig abgelehnt, weil der alte Stand den alten Schutz hätte. Für gelöschte Seiten ohne
Formularfelder wäre die ganze Datei zu viel: Dort setzt `DeletePagesCommand` die Seiten-Kopie ein, danach bekommen Links
von und zu diesen Seiten ihr Ziel (`RestoreLinkTargets`, über `/VelluraDest`) und das Dokument seine Seitennummern zurück.
In verschlüsselten Dateien lassen sich Linkziele nicht schreiben, dort gilt bei betroffenen Links wieder der Dateistand.

**Schwärzen** (`IPdfDocument.RedactPages`, `RedactCommand`): Die Seite wird samt Anmerkungen und Formularfeldern (ohne
deren farbige Hervorhebung) mit 300 dpi gerendert, die Bereiche werden schwarz gefüllt, dann werden alle Seitenobjekte und Anmerkungen entfernt und das
Bild als einziger Inhalt eingesetzt (deckend, ohne Maske). Werte entfernter Formularfelder (`/V`, `/DV`, `/RV`, `/I`, `/AS`, auch in
übergeordneten Feldern) werden geleert, weil das AcroForm die Felder weiter kennt. In verschlüsselten Dateien sind auch
die Feldnamen verschlüsselt; `PdfGarbage.FindFields` sucht die Objektnummern dann in einer unverschlüsselten Fassung im
Speicher. PDFium schreibt beim Speichern auch **verwaiste Objekte** mit (z. B. gelöschte
Anmerkungen, das Seitenbild einer früheren Schwärzung derselben Seite). Nach einer Schwärzung läuft das Speichern
deshalb über `PdfGarbage.Collect`: Die von PDFium geschriebene Datei wird anhand der Querverweistabelle zerlegt, vom
Trailer aus werden alle erreichbaren Objekte gesucht (Verweise `n g R`, Stream-Daten ausgenommen), und nur diese werden
mit neuer Tabelle geschrieben. Vorher entfernt `PdfGarbage` aus dem Katalog `/StructTreeRoot` und `/MarkInfo`
(`/ActualText`, `/Alt`), aus dem AcroForm `/XFA` und aus allen Seiten `/Thumb`, `/PieceInfo` und `/StructParents` –
dort kann Text der Seiten ein zweites Mal stehen. Mit geänderten Lesezeichen läuft erst `PdfOutlineWriter`, dann
`PdfGarbage`. Klappt das Zerlegen nicht, wird nicht gespeichert. Eine komprimierte Kopie durchläuft dieselben Schritte
(`SaveTransform`). Rückgängig öffnet wie beim Reduzieren den Dateistand von vorher (`RestoreRedaction`), damit auch
geleerte Felder auf anderen Seiten und Links zurückkommen; Formulareingaben seit dem Schwärzen werden danach erneut
eingetragen (bei Listenfeldern mit Mehrfachauswahl nur ein Eintrag). Wurde inzwischen der Passwortschutz geändert,
lehnt Rückgängig ab, weil der alte Stand den alten Schutz hätte. Die Tests prüfen den gespeicherten
Dateiinhalt (inklusive entpackter Streams) auf Reste. Vorgemerkte Bereiche hält das `MainViewModel`; sie gelten nur bis
zur nächsten Änderung der Seitenanordnung.

**Lesezeichen** (Gliederung): PDFium liest sie nur. `IPdfDocument.SetOutline` legt geänderte Lesezeichen deshalb im
Dokument ab (`PdfiumOutline.cs`: Seitenindex und Zielpunkt im Seitenraum, sodass gedrehte Seiten stimmen); Seiten
löschen, verschieben und einfügen führt die Seitenindizes nach. Beim Speichern schreibt `PdfOutlineWriter` sie als
normale `/Outlines` in die von PDFium geschriebene Datei: `PdfObjectFile` zerlegt sie anhand der Querverweistabelle
(wie beim Schwärzen, dort nutzt `PdfGarbage` dieselbe Klasse), `PdfSyntax` liest Katalog und Seitenbaum, der Katalog
bekommt den neuen `/Outlines`-Verweis, Titel stehen als UTF-16 (`<FEFF…>`), Ziele als `[Seite /XYZ x y null]` bzw.
`/Fit`. Danach wird nur Erreichbares mit neuer Tabelle geschrieben – alte Gliederungsobjekte samt Titeln gelöschter
Lesezeichen verschwinden so aus der Datei. Passt die Datei nicht zu diesem Aufbau, wird nicht gespeichert. Unveränderte
Gliederungen schreibt PDFium wie bisher selbst. `SetOutlineCommand` liefert Rückgängig (der vorherige Stand bleibt auch
nach dem Speichern erhalten), `DocumentSession` liest die Gliederung nach jeder Änderung neu (`OutlineChanged`). Im
`MainViewModel` (`MainViewModel.Bookmarks.cs`) wird der Baum direkt bearbeitet und als Ganzes übergeben, damit
Aufklappzustand und Auswahl bleiben. Verschlüsselte Dokumente: nur lesen (Titel müssten verschlüsselt werden).

**Texterkennung (OCR, nur Windows):** `WindowsOcr` (App) spricht `Windows.Media.Ocr` direkt über die
WinRT-ABI an (`RoGetActivationFactory`, Methoden über die vtable, Reihenfolgen und IIDs aus den SDK-Headern) – ohne
CsWinRT-Projektion, damit die App weiter `net10.0` bleibt und kein Paket dazukommt. Die Pixel gehen als IBuffer
(`CryptographicBuffer.CreateFromByteArray`) in ein `SoftwareBitmap`, `RecognizeAsync` wird durch Abfragen von
`IAsyncInfo.Status` abgewartet; alles läuft in einem MTA-Thread. Erkennungssprache: die des Benutzerprofils.
`DocumentSession.RecognizeTextAsync` liest alle Seiten – ob ein PDF „Text“ enthält, sagt wenig: Scans mit digitaler
Kopfzeile, Text in Bildern und in Pfade umgewandelte Schrift (InDesign-Export) sehen für PDFium unterschiedlich aus.
Jede Seite wird gerendert (300 dpi, höchstens `MaxImageDimension`) und erkannt, die Wortrechtecke werden in
Anzeige-Koordinaten umgerechnet, und `OcrPlanner.WithoutExisting` verwirft Wörter, die schon als Text an derselben
Stelle stehen (Überlappung über 40 %; auch anders getrennte Wörter). Ein zweiter Durchgang ergänzt daher nichts.
Abbrechen (Knopf in der Statusleiste) wirkt vor der nächsten Seite und ändert nichts. Während der Erkennung ist Bearbeiten gesperrt (`DocumentSession.IsRecognizing` → `CanEdit` false), weil die Wörter zu Seitenindex und Seitenmaßen vom Start gehören; ein laufendes Speichern wartet sie ab. `IPdfDocument.InsertInvisibleText` legt je
Wort ein Textobjekt (Helvetica, Darstellungsmodus 3 = unsichtbar) auf die Seite, auf die Wortbreite gestreckt, mit
Leerzeichen dahinter, damit Suche und Kopieren Wörter trennen; Zeichen außerhalb der Standardschrift werden ersetzt.
`RecognizeTextCommand` fasst alle Seiten zu einem Rückgängig-Schritt zusammen. Die Engine kennt nur
`ITextRecognizer`; ohne gesetzte Quelle (Linux, macOS, Tests) gibt es den Menüpunkt nicht.

**Komprimieren** (`PdfCompressor.cs`): `CreateCompressedCopy` ermittelt zuerst mit PDFium, wie groß jedes Bild auf
den Seiten dargestellt wird (Seitenobjekte samt Formular-XObjects, Matrizen verkettet; Schlüssel ist ein SHA-256 der
kodierten Bilddaten, die größte Darstellung zählt). Dann wird der aktuelle Stand in den Speicher geschrieben (geänderte
Lesezeichen wie beim Speichern) und mit `PdfObjectFile` zerlegt. Bilder werden nur angefasst, wenn ihr Aufbau sicher
verstanden ist: 8 Bit, RGB oder Graustufen (auch ICC mit N = 1/3), kein `/Decode`, keine Farbschlüssel-Maske, keine
Soft-Maske, JPEG mit passender Komponentenzahl bzw. Flate (auch mit PNG-Prädiktor) oder unkomprimiert. Liegt die
Auflösung deutlich über dem Ziel, wird verkleinert; Bilder mit vielen Farben (Fotos) werden JPEG, wenige Farben
(Grafiken, Bildschirmfotos) bleiben Flate. Ersetzt wird nur, wenn das Ergebnis mindestens 10 % kleiner ist.
Unkomprimierte übrige Streams (außer Metadaten) werden mit Flate gepackt, beim Schreiben fällt Unerreichbares weg.
Dekodieren/Kodieren von JPEG und das Verkleinern liefert die App (`IImageCodec`, `SkiaImageCodec` mit SkiaSharp), die
Engine bleibt ohne Bildbibliothek. Das ViewModel zeigt die Größen, schreibt die neue Datei atomar (nie die geöffnete)
und öffnet sie in einem neuen Tab.

**Links anlegen** (`PdfiumLinks.cs`): `AddLink` legt eine Link-Anmerkung mit `/Border [0 0 0]` und `/NM` an;
Adressen setzt `FPDFAnnot_SetURI`. Für Sprünge im Dokument hat PDFium keine Funktion – das Ziel steht deshalb vorläufig
als `/VelluraDest` („Seite y“) an der Anmerkung, `GetLinks` liest es von dort, Seitenoperationen führen es wie die
Lesezeichen nach (`RemapLinks` aus `RemapOutline`), und beim Speichern macht `PdfLinkWriter` daraus ein echtes
`/Dest [Seite /XYZ null y null]` (die Seitenverweise liefert `PdfOutlineWriter.PageRefs`). In verschlüsselten
Dokumenten gibt es deshalb nur Adress-Links. `GetLinks` geht jetzt über die Anmerkungen (`FPDFAnnot_GetLink`), damit
jeder Link eine Id hat (`/NM` oder aus der Lage); `RemoveLink` liefert den entfernten Link für Rückgängig zurück.
Beim Kopieren von Seiten verliert PDFium Ziele auf später kopierte Seiten. `CarryLinks` merkt sie deshalb als
`/VelluraDest` in Seiten der Kopie vor; beim Extrahieren schreibt `PdfLinkWriter` sie gleich, beim Einfügen verschiebt
`PlaceInsertedLinks` sie an die neue Stelle. Links auf nicht mitkopierte Seiten bleiben ohne Wirkung.

**Dateianhänge** (`PdfiumAttachments.cs`): über die Anhang-Funktionen von PDFium (`FPDFDoc_*Attachment*`), also nur
der Namensbaum `/EmbeddedFiles`, nicht Dateianhang-Anmerkungen auf Seiten. Anhänge werden über den Namen angesprochen
(Indizes ändern sich, der Namensbaum ist sortiert); doppelte Namen bekommen „ (2)“ – beim Anhängen und, nur in der
Anzeige, auch wenn die Datei schon mehrere gleichnamige Anhänge enthält (`AttachmentNames`). PDFium liefert für leere Dateien
den unentpackten Flate-Stream, das wird erkannt. `AddAttachmentCommand`/`RemoveAttachmentCommand` sind normale
Bearbeitungsschritte; die Liste im ViewModel lädt nach jedem Schritt neu (`DocumentSession.Edited`). Öffnen schreibt
den Anhang schreibgeschützt in einen eigenen Temp-Ordner (`OpenedAttachments`) und übergibt ihn der Shell – nie bei ausführbaren oder
skriptfähigen Endungen (`RiskyExtensions`) oder ohne Endung; Namen aus dem PDF gehen nur über
`PdfAttachment.SafeFileName` ins Dateisystem. Dort liegt der Anhang unverschlüsselt, auch aus geschützten PDFs: Beim
Beenden löscht VelluraPDF den Ordner der Instanz, Reste (noch gesperrte Dateien, Absturz) räumt der nächste Start weg.
Eine offene Sperrdatei schützt die Ordner anderer laufender Instanzen.

**Temporäre Dateien** (`PrivateTemp`): Zwischenstände im Temp-Ordner enthalten das ganze Dokument. Unter Linux/macOS
bekommen sie die Rechte 600, geöffnete Anhänge einen Ordner mit 700. Temp-Dateien neben dem Ziel sind ebenso privat,
wenn es die Zieldatei schon gibt; deren Rechte bekommen sie erst beim Ersetzen.

**Vorlesen** (`Core/ReadAloud.cs`, `App/Services/SystemSpeech.cs`): `ISpeechOutput.SpeakAsync` spricht einen Text und
hält beim Abbrechen sofort an. Unter Windows SAPI (`SAPI.SpVoice` per IDispatch/`dynamic`, je Ausgabe ein eigener
STA-Thread, asynchrones `Speak` mit `WaitUntilDone`-Schleife, Abbruch per `PurgeBeforeSpeak`), sonst ein externes
Programm (`say`, `spd-say`, `espeak-ng`), dem der Text über die Standardeingabe gegeben wird – nie als Argument; Abbruch
beendet den Prozess. Das ViewModel liest seitenweise (`ReadAloudText.Clean` zieht Silbentrennungen zusammen) und
blättert mit; in Tests ersetzt eine Fake-Ausgabe die Stimme.

**Eigene Seitennummern** (`Engine/PageLabels.cs`, `PdfiumPageLabels.cs`): Bereiche (`PageLabelRange`: Startseite,
Format, Präfix, Startzahl) entsprechen dem Zahlenbaum `/PageLabels` im Katalog. PDFium liest Beschriftungen nur
seitenweise (`FPDF_GetPageLabel`, genutzt bei verschlüsselten Dokumenten) und schreibt sie nicht; deshalb liest
`PdfPageLabelWriter.Read` die Bereiche aus den Bytes (auch Bäume mit `/Kids`), geänderte Bereiche hält das Dokument
wie Lesezeichen selbst und schreibt sie im `SaveTransform` als `/Nums`-Array. Seitenoperationen führen die Startseiten
über `RemapOutline` nach (gelöschte Startseite → nächste erhaltene); sobald das passiert, gelten auch Bereiche der
Datei als geändert. `PageLabels.Find` löst Eingaben im Seitenfeld auf (erst Beschriftung, dann Seitenzahl), der
TOC-Planer verschiebt die Bereiche um die eingefügten Verzeichnisseiten.

**Stapelverarbeitung** (`Core/Batch.cs`, `BatchProcessor`): öffnet jede Datei mit einer eigenen Engine-Instanz außerhalb
der Sitzungen (PDFium ist über `Pdfium.Sync` ohnehin serialisiert) und wendet dieselben Bausteine an wie die
Einzelfunktionen – `RecognizeTextCommand`, `AddTextStampsCommand` (über `StampPlanner`), `CreateCompressedCopy`,
`SaveWithProtection` (bei Komprimieren + Passwort: komprimierte Temp-Datei öffnen und verschlüsselt speichern).
Geschrieben wird in eine versteckte Temp-Datei im Zielordner und erst am Ende ohne Überschreiben umbenannt; der
Zielname wird um „ (2)“ usw. erweitert, falls er existiert oder der Quelle entspricht. Fehler gelten je Datei,
Abbrechen wirft `OperationCanceledException` und räumt die Temp-Datei weg.

**Formularfelder anlegen** (`PdfiumFormFields.cs`, `PdfFormFieldWriter`): PDFium kann keine Felder erzeugen, deshalb
wird die Datei auf Byte-Ebene umgeschrieben (`RewriteAndReopen`: aktueller Stand mit `SaveTransform` in eine Temp-Datei,
Änderung anwenden, neu öffnen – ungespeicherte Änderungen bleiben so erhalten, `Path` ändert sich nicht). Ein Feld ist
ein zusammengelegtes Feld-/Widget-Objekt (`/FT /Tx`, `/Btn` oder `/Ch` mit Combo-Bit) in `/AcroForm /Fields` und
`/Annots` der Seite; `/DR` bekommt bei Bedarf Helvetica und ZapfDingbats. Weil die eigenen Erscheinungsbilder nur Rahmen
bzw. Häkchen enthalten, setzt der Writer `/NeedAppearances true` – PDFium (und andere Programme) erzeugen dann das
Bild für Text- und Auswahlwerte. Auf gedrehten Seiten bekommt `/MK /R` die Drehung, damit der Text aufrecht steht.
Entfernen sucht das Feld über den vollen Namen im Feldbaum und streicht es aus `/Fields` bzw. `/Kids` und allen `/Annots`.
`GetFormFieldAt` liest ein vorhandenes Feld als `FormFieldDefinition` zurück; Ändern ist Entfernen + Anlegen in einem
Schritt (`ReplaceFormField`): Scheitert das Anlegen, bleibt das alte Feld. Rückgängig stellt nach Ändern und Entfernen
den Dateistand wieder her, damit auch Eigenschaften zurückkommen, die `FormFieldDefinition` nicht kennt (`/MaxLen`,
`/TU`). Namen sind eindeutig, auch gegenüber Feldgruppen. Punkte (Trenner im Feldbaum) werden zu „_“; nur ein Feld, das
schon in einer Gruppe steht („Person.Ort“), behält beim Ändern seinen Namen und seinen Platz.

**Versteckte Daten entfernen** (`PdfSanitizer.cs`): arbeitet wie `PdfGarbage` auf der von PDFium geschriebenen Datei
(`PdfObjectFile`), nach den übrigen Speicher-Transformationen. `Inspect` zählt, `Apply` entfernt je gewählter Art:
Metadaten (Trailer-`/Info`, `/Metadata`, `/PieceInfo`, `/LastModified`, `/Thumb` in allen Objekten, auch in
Stream-Wörterbüchern), Kommentare (alle Anmerkungen außer Link und Widget, aus den `/Annots`-Arrays gestrichen),
Anhänge (`/Names /EmbeddedFiles`, Dateianhang-Anmerkungen, `/AF`) und Skripte (`/Names /JavaScript`, `/AA`, `/XFA` und
`/A`, `/OpenAction`, `/Next`, wenn die Aktion – auch über `/Next`-Ketten – Code ausführt, Programme startet, Daten
sendet oder fremde Dateien öffnet). `PdfObjectFile.Write` schreibt nur noch Erreichbares, damit verschwinden auch die
entfernten Objekte und alte Fassungen. Durchsucht werden auch direkt eingebettete Wörterbücher und Arrays; Schlüssel von
Namenslisten (`/Font`, `/XObject`, `/AP`-Zustände …) zählen dabei nicht, eine Schrift darf `/AA` heißen. Entfernte
Anmerkungen werden zusätzlich zu `null`, weil in getaggten Dateien auch die Tag-Struktur (`/OBJR`) auf sie zeigt;
Strukturelemente, die nur eine solche Anmerkung beschrieben, verlieren `/Alt`, `/ActualText`, `/E` und `/T`.
`SaveSanitized` speichert wie „Speichern unter“ und öffnet das Ergebnis; der
Rückgängig-Verlauf wird geleert. Verschlüsselte Dokumente werden abgelehnt.

**Kommentar-Zusammenfassung** (`CommentSummary.cs`, Core): sammelt je Seite die Anmerkungen (von oben nach unten),
dazu Verfasser (/T) und Änderungsdatum (/M) über `IPdfDocument.GetAnnotationInfo` – dieselben Kennungen wie
`GetAnnotations`, weil beide die Anmerkungen in gleicher Reihenfolge durchzählen. Bei Markierungen kommt der Text
der Wörter dazu, deren Mitte in einem markierten Viereck liegt. Ausgabe als UTF-8-Text oder über
`IPdfEngine.WriteTextDocument` als neues PDF aus Helvetica-Zeilen (umgebrochen nach `MeasureText`, Zeichen außerhalb
von WinAnsi werden „?“). Das geöffnete Dokument bleibt unverändert.

**Inhaltsverzeichnis** (`Toc.cs`, Core): `TocPlanner` nimmt die Lesezeichen bis zur gewählten Tiefe (ohne Ziel oder
Text fallen sie weg; Zeichen außerhalb von WinAnsi werden „?“) und verteilt sie nach Zeilenhöhe auf Seiten – das hängt
nicht von Laufweiten ab, deshalb kann der Dialog die Seitenzahl ohne Engine anzeigen. Erst beim Setzen misst
`IPdfDocument.MeasureText` (Helvetica/-Bold über PDFium, zwischen zwei „x“ gemessen, damit Leerzeichen und Punkte mit
voller Laufweite zählen): zu lange Titel werden mit „…“ gekürzt, die Punktreihen stehen rechtsbündig vor der Zahl,
die Zahl selbst nach Laufweite. Die Seitenzahlen rechnen die eingefügten Seiten schon ein. `InsertTocCommand` fügt
erst alle leeren Seiten ein (Lesezeichen rücken dabei mit), dann Text (`InsertTextStamps`) und Links (`AddLink`);
Rückgängig löscht die Seiten wieder. Wie bei den Lesezeichen gibt es das nicht für verschlüsselte Dokumente.

**Passwortschutz** (`PdfEncryptor.cs`): PDFium kann Verschlüsselung nur lesen (und eine vorhandene beim Speichern
beibehalten), aber keine neue anlegen. `SaveWithProtection` schreibt deshalb mit `FPDF_REMOVE_SECURITY` unverschlüsselt
in den Speicher, wendet die Änderungen wie beim Speichern an (Lesezeichen, Eigenschaften, Bereinigung) und
verschlüsselt dann selbst nach ISO 32000-2 (V 5 / R 6, AES-256): zufälliger 256-Bit-Dateischlüssel, jede Zeichenkette
und jeder Stream AES-256-CBC mit eigenem IV, `/U`, `/UE`, `/O`, `/OE` und `/Perms` mit der Hash-Funktion 2.B (SHA-256/384/512
und AES aus .NET). Zeichenketten werden dabei als Hex geschrieben; Streams, deren Länge sich nicht sicher lesen lässt,
brechen ab statt geraten zu werden. Danach wird die Datei mit dem neuen Passwort neu geöffnet. Passwörter gehen als
UTF-8 an PDFium; der Standard kürzt über 127 Bytes, PDFium nicht – längere werden daher abgelehnt. Einschränkungen eines
fremden Dokuments (`/P`) lassen sich nur ändern, wenn es mit dem Berechtigungspasswort geöffnet wurde oder dieses
nachträglich bestätigt wird (`UnlockWithOwnerPassword` lädt die Datei dazu ein zweites Mal); `FPDF_GetDocPermissions`
liefert dann alle Rechte, `FPDF_GetDocUserPermissions` die eingetragenen. Die Tests öffnen die Ergebnisse mit PDFium;
geprüft wurde außerdem mit einer unabhängigen Umsetzung des Standards in Python.

**Vergleichen** (`PdfComparer`, Core): `IPdfDocument.GetWords` liefert die Wörter einer Seite mit Rechteck. Seiten
werden zuerst über ihren Text einander zugeordnet (Myers-Diff über die Seitentexte; Seiten ohne Text über einen groben
Bild-Hash), sodass eingefügte oder gelöschte Seiten den Rest nicht verschieben. Zwischen zwei gleichen Seiten werden
entfernte und neue Seiten paarweise Wort für Wort verglichen (wieder Myers, `SequenceDiff`, höchstens 4000 Unterschiede
je Seite, sonst gilt die ganze Seite als geändert). Seiten ohne Text werden pixelweise in 8-Pixel-Zellen verglichen. Das
zweite Dokument öffnet die `DocumentSession` nur lesend (`ComparisonSession`), das `CompareWindow` rendert beide Seiten
selbst und schließt das zweite Dokument wieder.

**Standard-PDF-Programm und eine Instanz:** `WindowsDefaultApp` trägt unter HKCU die ProgID `VelluraPDF.Document`,
„Öffnen mit“, `Capabilities` und `RegisteredApplications` ein und öffnet `ms-settings:defaultapps?registeredAppUser=…`;
die Wahl trifft der Benutzer dort (Windows schützt die Zuordnung, Programme dürfen sie nicht selbst setzen). Der Installer
schreibt dieselben Einträge (HKCU oder HKLM). `SingleInstance` (Core) reicht beim Start mit Dateien die Pfade über eine
benannte Pipe (nur für den eigenen Benutzer) an eine laufende Instanz weiter, die sie als Tabs öffnet; `--new-window`
erzwingt ein eigenes Fenster.

Mehrere Dateien zu öffnen erzeugt ein **unbenanntes Dokument** (`DocumentSession.MarkUntitled`): Es basiert
technisch auf der ersten Datei, gilt aber als neu – „Speichern“ fragt nach einem Ziel, die Quellen bleiben unverändert.

**Seiten aus Bildern:** `ImagePages` (Core) liest bei JPEG nur den Kopf (Größe, Farbkanäle, EXIF-Ausrichtung) und
reicht die Datei unverändert an `PdfiumEngine.CreateImagePages` weiter, das sie per `FPDFImageObj_LoadJpegFileInline` als
DCT-Bild einbettet. Andere Formate (und CMYK- oder verlustfreie JPEGs) dekodiert die App (`ImageLoader`, höchstens
4000 px). Die EXIF-Ausrichtung steckt nur in der Bildmatrix (`ImagePage.Matrix`), die Pixel werden nicht gedreht. Die
Seite ist so groß wie möglich innerhalb von A4 in der Ausrichtung des Bildes.

**Kachel-Rendering:** Würde eine Seite bei der aktuellen Skalierung mehr als 6 Megapixel ergeben, rendert der
`RenderService` nur die sichtbaren 512×512-Kacheln (`IPdfDocument.RenderRegion`). Darunter liegt ein Hintergrundbild
fester Auflösung (≈ 3 MP), das unabhängig vom Zoom nur einmal entsteht und beim Scrollen/Zoomen sofort etwas zeigt.
Kachelaufträge, die beim Abarbeiten nicht mehr sichtbar sind, werden verworfen.

`DocumentWorker` ist ein einzelner Hintergrund-Thread mit Prioritätswarteschlange:
Bearbeiten/Öffnen/Speichern (strikt FIFO) vor sichtbaren Seiten vor Suche vor Miniaturen.
`await` kehrt über den SynchronizationContext automatisch in den UI-Thread zurück.

## Zentraler Zustand

`DocumentSession` hält Dokument, Seiten, Gliederung, **Revision** und `EditHistory`. Jede Änderung erhöht
die Revision; sie ist Teil jedes Cache-Schlüssels, veraltete Render-Ergebnisse werden verworfen.
Der Undo-Verlauf wird optimistisch im UI-Thread geführt; da der Worker Befehle in derselben Reihenfolge
abarbeitet, bleiben beide konsistent. Schlägt ein Schritt fehl, wird der Verlauf verworfen.
Ansichtszustand (Zoom, Fit-Modus, aktuelle Seite) liegt im `MainViewModel`.

**Tabs:** Jeder Tab ist ein eigenes `MainViewModel` mit eigener `DocumentSession` (eigener Worker-Thread; PDFium
selbst ist über `Pdfium.Sync` global serialisiert). `TabsViewModel` verwaltet die Liste und den aktuellen Tab und
entscheidet beim Öffnen: leerer aktueller Tab wird benutzt, sonst ein neuer; eine bereits offene Datei wird nur
angezeigt; bricht das Öffnen ab, verschwindet der neue Tab wieder. Das Fenster setzt seinen `DataContext` immer auf
den aktuellen Tab, sodass Werkzeugleiste, Seitenleiste und Statuszeile unverändert binden. Die Dokumentfläche gibt
es dagegen einmal je Tab (`DocHost` enthält pro Tab eine `DocumentView`, nur die aktuelle ist sichtbar) – so
behält jeder Tab Zoom und Scrollposition ohne Umrechnen. Der letzte Tab wird beim Schließen nicht entfernt, sondern
zur Startseite. Beim Beenden fragt das Fenster für jeden geänderten Tab einzeln nach. Ziehen eines Tabs
(`MainWindow.InitTabDrag`) verschiebt ihn per `TabsViewModel.Move`, sobald der Zeiger die Mitte des Nachbarn
überquert – so springt ein Tab neben einem breiteren Nachbarn nicht hin und her.

**Suche über alle Tabs:** Ist der Schalter an (`TabsViewModel.SearchAllTabs`, gilt fürs ganze Fenster), sucht der
aktive Tab sein Dokument wie gewohnt in Häppchen (`SearchService`) und durchsucht danach die anderen Tabs nacheinander
mit `DocumentSession.SearchAllAsync` – jeweils auf deren eigenem Worker. Die Trefferliste bekommt je Dokument eine
Überschrift; ein Klick auf einen fremden Treffer ruft `TabsViewModel.ShowSearchResult` auf, das in den Tab wechselt
und dort dieselbe Suche mit Sprung zur Seite startet. Eine neue Suche macht laufende über einen Zähler ungültig.

**Sitzung:** Beim Schließen des Fensters merkt `SessionStore` (Core) die Pfade der offenen Tabs in Reihenfolge und den
aktiven Tab in `session.json` – nie Passwörter oder Inhalte. Startet VelluraPDF ohne Dateien,
öffnet `TabsViewModel.RestoreSessionAsync` sie wieder; die Leseposition kommt aus `RecentFiles`. Nicht mehr vorhandene
und verschlüsselte Dateien werden übersprungen (sonst käme beim Start eine Passwortabfrage). Der Schalter in den
Einstellungen wird in derselben Datei gespeichert.

**Unerwartete Fehler:** `ErrorReporter` (App) fängt Ausnahmen im UI-Thread (`Dispatcher.UIThread.UnhandledException`,
auch aus `async void`), protokolliert sie in `error.log` (nur lokal, ab 512 KB nach `error.log.old`)
und zeigt eine Meldung – höchstens eine gleichzeitig; die App läuft weiter, ungespeicherte Tabs bleiben offen.
Ausnahmen anderer Threads und nicht beobachtete Tasks werden nur protokolliert.

**Einstellungen:** `SettingsStore` (Core) hält `AppSettings` (Erscheinungsbild, Zoom beim Öffnen, Stempel mit Datum)
in `settings.json` neben `recent.json`; Enums als Text, unbekannte Werte und beschädigte Dateien fallen auf die
Standardwerte zurück. `MainViewModel.Settings` ist für alle Tabs gemeinsam (in Tests ein Speicher ohne Datei). Der
Dialog (`SettingsDialog`, im Code gebaut wie die übrigen Dialoge) arbeitet auf einem `SettingsViewModel`, das jede
Änderung sofort übernimmt; Werte, die schon eine Ablage haben (Sitzung, zuletzt geöffnet, Unterschriften), bleiben
dort. „Standard-PDF-Programm festlegen“ schließt den Dialog und läuft danach wie auf der Startseite.

**Update-Hinweis:** `UpdateCheck` (Core) fragt `api.github.com/repos/Geisterwerk/VelluraPDF/releases/latest` (nur
User-Agent mit Versionsnummer, keine Kennung) und vergleicht den Tag (`v1.2.3`) mit der Assembly-Version; Entwürfe,
Vorabversionen und Tags mit Zusatz zählen nicht, verlinkt wird nur auf Release-Seiten des Projekts. `UpdateNotifier`
(für alle Tabs gemeinsam, `MainViewModel.Updates`) sucht drei Sekunden nach dem Start, wenn `CheckForUpdates` an ist;
Netzwerkfehler bleiben still. Der Hinweis in der Statusleiste öffnet die Release-Seite, ✕ merkt die Version in
`SkippedUpdate` (erst eine neuere wird wieder gemeldet, „Jetzt suchen“ zeigt sie trotzdem). Ohne gesetzte Abfrage
(Tests) wird nie gesucht.

**Ablageort:** Alle Programmdaten (`settings.json`, `recent.json`, `colors.json`, `session.json`, `signatures.json`, `trusted-signers.json`,
`error.log`) liegen im Ordner `AppPaths.Directory`: unter Windows `%LOCALAPPDATA%\VelluraPDF` – bewusst nicht im
Roaming-Ordner, der in Firmennetzen mit dem Profil auf einen Server wandern kann; Dateien vom früheren Ort
`%APPDATA%\VelluraPDF` zieht `AppPaths.File` beim ersten Zugriff um. Linux: `~/.config/VelluraPDF`, macOS:
`~/Library/Application Support/VelluraPDF`.

**Zuletzt geöffnet:** `RecentFiles` (Core) merkt sich bis zu 12 Pfade samt zuletzt angezeigter Seite in
`recent.json`. Die Datei bleibt lokal, wird
atomar geschrieben und bei Beschädigung stillschweigend neu angelegt. Die Position wird beim Schließen, beim
Öffnen einer anderen Datei und beim Beenden gespeichert; beim erneuten Öffnen springt die Ansicht dorthin.
Nicht mehr vorhandene Dateien werden beim Anklicken mit Hinweis aus der Liste entfernt. Tests übergeben
einen eigenen Speicherort; ohne `Recent` merkt sich das ViewModel nichts.

## Sprache der Oberfläche

Alle sichtbaren Texte stehen je Projekt in `Localization/Strings.resx` (Deutsch, neutrale Sprache im
Hauptassembly) und `Strings.en.resx` (Englisch, als Satellit `en/*.resources.dll`). Die Klasse `Strings`
erzeugt MSBuild beim Bauen (`StronglyTypedClassName` in der .csproj); in XAML über
`{x:Static l:Strings.Schlüssel}`. Texte mit Werten sind Formatvorlagen (`{0}`), Einzahl/Mehrzahl eigene Schlüssel.

`Program.Main` setzt die `CurrentUICulture` vor dem ersten Text aus der Einstellung (`UiLanguage`: wie System –
Deutsch bei deutschem System, sonst Englisch –, Deutsch, Englisch; `--lang=de|en` übersteuert). Ein Wechsel gilt
erst nach dem Neustart, deshalb lesen Oberfläche und ViewModels die Texte einfach beim Aufbau. Zahlen- und
Datumsformate folgen weiter dem System. Die Tests laufen fest deutsch (Modulinitialisierer `TestCulture`);
`LocalizationTests` prüft, dass jeder deutsche Text eine englische Übersetzung mit denselben Platzhaltern hat.

## Fehlerbehandlung

| Fall | Behandlung |
|---|---|
| Beschädigte PDFs | PDFium rekonstruiert die Xref-Tabelle automatisch; nicht reparierbar → `PdfOpenException` mit verständlicher Meldung |
| Defekte Einzelseiten | Platzhalter in der Übersicht, Meldung in der Statusleiste statt Absturz |
| Passwortschutz | `PdfPasswordRequiredException` / `PdfWrongPasswordException` → Dialog mit erneutem Versuch; Passwort nur im Speicher, wird beim Schließen überschrieben; Verschlüsselung bleibt beim Speichern erhalten |
| Große Dateien | Datei wird gestreamt statt komplett geladen, Rendering nur sichtbarer Seiten, LRU-Cache mit Byte-Limit, Pixel-Obergrenze pro Seite, Suche in Häppchen und abbrechbar |
| Fehlende Schriften | PDFium ersetzt nicht eingebettete Schriften durch Systemschriften |
| Schreibfehler / gesperrte Datei | Temp-Datei + atomares Ersetzen; Original bleibt unverändert, Änderungen bleiben in der App. Auch nach gescheitertem Bereinigen oder Schützen geht es mit dem bisherigen Stand weiter (`ReplaceAndReopen`) |
| Datei von anderem Programm geändert | `DocumentSession` merkt sich Änderungszeit und Größe beim Öffnen und Speichern; bei Abweichung fragt `MayWriteAsync` vor dem Überschreiben |
| Digital signierte Datei | Speichern schreibt neu und macht die Signatur ungültig → Rückfrage vor dem ersten Überschreiben (`IPdfDocument.IsSigned`); `PdfSignatureRemover` nimmt sie dann heraus. „Speichern unter“ ohne Änderungen kopiert Byte für Byte (`SaveUnchanged`), die Signatur bleibt gültig |
| Ziel in anderem Tab offen | Wird abgelehnt: Speichern unter, Bereinigen, Schützen, Exportieren, Komprimieren, Mehrere Seiten pro Blatt, Kommentar-Zusammenfassung |
| Symbolische Links, Zugriffsrechte | Gespeichert wird in die verlinkte Datei; unter Linux/macOS bleiben deren Zugriffsrechte (`ReplaceFile`) |

## Bekannte Grenzen

* Bestehenden PDF-Text „wie in Word“ umbrechen ist nicht möglich (PDF hat kein Fließtextmodell).
* Unterschriften sind sichtbare Freihand-Anmerkungen, keine digitalen Signaturen: Sie lassen sich in anderen
  Programmen verschieben oder entfernen und belegen nicht, wer unterschrieben hat.
* Digitale Signaturen werden nur geprüft, nicht erstellt. Sperrungen werden nicht abgefragt (kein Netzzugriff). Welche
  Aussteller bekannt sind, bestimmt der Zertifikatspeicher des Systems – dieselbe Datei kann also je nach Rechner anders
  beurteilt werden. Nachträgliche Ergänzungen werden gemeldet, aber nicht danach bewertet, ob sie harmlos sind.
* Textauswahl folgt der Zeichenreihenfolge im PDF und bleibt auf einer Seite; bei mehrspaltigem Satz kann sie
  daher über Spalten springen. Gescannte Seiten haben erst nach der Texterkennung (nur Windows) auswählbaren Text.
* Texterkennung: schräg eingescannte Seiten, Handschrift und kleine Schrift werden schlechter erkannt; Zeichen
  außerhalb von Latin-1 (z. B. kyrillisch) werden durch „?“ ersetzt. Es werden immer alle Seiten gelesen (etwa eine
  Sekunde je Seite), auch solche mit vollständigem Text.
* PDFium entfernt beim Speichern keine verwaisten Objekte gelöschter Seiten – die Datei kann dadurch
  größer bleiben als nötig. Nur nach dem Schwärzen, nach geänderten Lesezeichen und beim Komprimieren werden
  sie entfernt (`PdfObjectFile`).
* Komprimieren lässt CMYK-, indizierte und 16-Bit-Bilder, Bilder mit Masken oder Decode-Arrays sowie Schriften
  unverändert; Dateien mit solchen Inhalten werden entsprechend weniger kleiner.
* Schwärzen wandelt die betroffenen Seiten in Bilder um; Dateiname, Lesezeichen, Dokumenteigenschaften
  (Titel, Autor, XMP-Metadaten), eingebettete Dateien sowie Feldnamen (`/T`, `/TU`) und Auswahllisten (`/Opt`)
  werden nicht geschwärzt. Die Tag-Struktur geht beim Speichern für das ganze Dokument verloren.
* Der PDF-Vergleich vergleicht Text (Wörter) und bei Seiten ohne Text das Bild – Formatierung, Farben oder
  geänderte Bilder auf Seiten mit Text erkennt er nicht; Anmerkungen werden nicht verglichen.
* Gliederungseinträge, die auf gelöschte Seiten zeigen, verlieren ihr Ziel; Rückgängig (Löschen oder Schwärzen)
  setzt die Lesezeichen von vorher wieder – dabei werden sie wie beim Bearbeiten neu geschrieben. Beim Bearbeiten der Lesezeichen werden Ziele als Seite + Position gespeichert: Andere
  Zieltypen (z. B. „Breite anpassen“, Web-Links in der Gliederung) und der Aufklappzustand gehen dabei verloren.
* Freitext nutzt die PDF-Standardschrift Helvetica (Zeichensatz WinAnsi, also u. a. alle deutschen und
  westeuropäischen Zeichen); andere Schriften werden abgelehnt – Notizen dürfen beliebigen Text enthalten.
* Eingefügte Bilder und Texte sind nach dem Einfügen nur über Rückgängig entfernbar, nicht verschiebbar.
  Bilder werden verlustfrei (Flate) eingebettet; sehr große Fotos auf 4000 Pixel Kantenlänge begrenzt.
* Ändern legt eine Anmerkung neu an. Verfasser, Datum und Betreff bleiben erhalten (unverändert, auch das Datum);
  andere Einträge fremder Programme, etwa Antworten und Status, gehen dabei verloren.
* Anmerkungen anderer Art (z. B. Stempel, Linien) werden angezeigt, aber nicht bearbeitet. Formularfelder lassen
  sich ausfüllen, anlegen, ändern und entfernen, aber nicht verschieben; bearbeitbar sind nur Textfelder,
  Kontrollkästchen und Auswahllisten mit genau einem Widget (keine Optionsfeld-Gruppen, Listenfelder, Unterschriftfelder).
* Formular-JavaScript (Berechnungen, Formatierungen, Plausibilitätsprüfungen) wird nicht ausgeführt – die
  verwendete PDFium-Ausgabe enthält keine JavaScript-Engine. Reine XFA-Formulare (Adobe LiveCycle) werden nicht
  unterstützt; Formulare mit XFA und AcroForm-Fallback funktionieren über den AcroForm-Teil.
* Drucken: Der CUPS-Weg (Linux/macOS) ist nur mit Attrappen getestet, nicht an einem echten Linux- oder
  Mac-Drucker; dort kennt die Vorschau den genauen Druckrand nicht (angenommen: 12 pt).
* Kontrollkästchen und Auswahlfelder werden sofort übernommen; Rückgängig gilt dort nicht (nur bei Texteingaben im Feld).
* „Tabs zusammenführen“ nimmt je Tab `DocumentSession.SnapshotAllPagesAsync` (aktueller Stand inkl. ungespeicherter
  Änderungen) und fügt die Kopien entweder per `InsertSnapshotAsync` an das eigene Dokument an (je Tab ein Schritt im
  Verlauf) oder baut daraus mit `OpenSnapshotsAsync` ein neues, unbenanntes Dokument in einem neuen Tab.
* Beim Zusammenführen und Extrahieren werden Seiten übernommen, Gliederung/Lesezeichen der eingefügten bzw.
  exportierten Seiten aber nicht. Extrahierte und geteilte Dateien sind immer unverschlüsselt. In verschlüsselte
  Dokumente eingefügte Formularfelder und Seitenlinks bleiben ohne Funktion (die Datei lässt sich dort nicht umschreiben);
  bereits digital unterschriebene Felder werden in Kopien nur noch angezeigt.

**Fensterrahmen:** Das Hauptfenster zieht seinen Inhalt in die Titelleiste (`ExtendClientAreaToDecorationsHint`).
Seit Avalonia 12 zeichnet Avalonia die Fensterknöpfe selbst; `WindowDrawnDecorations.TitleBarDecorations` blendet
den eingebauten Titel aus, weil die eigene Werkzeugleiste Logo und Dateinamen zeigt. Die UI-Tests laufen mit
`Avalonia.Headless.XUnit` auf xUnit v3.

## Auslieferung

`dotnet publish` erzeugt pro Plattform eine eigenständige Anwendung (self-contained, ReadyToRun) inklusive der
passenden PDFium-Bibliothek. [release.yml](.github/workflows/release.yml) verpackt sie bei einem Tag `v*`:
Windows als ZIP und Inno-Setup-Installer ([build/installer.iss](build/installer.iss), Installation ohne
Administratorrechte, optional „Öffnen mit“), Linux als `tar.gz` mit `.desktop`-Datei und Installationsskript,
macOS als ad-hoc-signiertes `.app`-Bundle (arm64 und x64, auf Linux cross-gebaut und mit `rcodesign` signiert, weil macOS-Runner oft lange nicht verfügbar sind).
Nur macOS wird als Single File veröffentlicht: Lose .NET-DLLs in `Contents/MacOS` kann `rcodesign` nicht signieren, und
macOS meldet die App dann als „beschädigt“. Der Workflow bricht ab, wenn dort etwas anderes als Mach-O liegt. Das Symbol in `src/VelluraPdf.App/Assets` erzeugt
`build/make-icon.py` ohne Fremdbibliotheken. Code-Signierung und Notarisierung sind nicht eingerichtet.
