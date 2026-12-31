![VelluraPDF – schneller, moderner PDF-Viewer und -Editor](docs/social-preview.png)

[![CI](https://github.com/Geisterwerk/VelluraPDF/actions/workflows/ci.yml/badge.svg)](https://github.com/Geisterwerk/VelluraPDF/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Geisterwerk/VelluraPDF)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D4)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![Linux](https://img.shields.io/badge/Linux-x64-FCC624)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![macOS](https://img.shields.io/badge/macOS-x64%20%7C%20ARM64-555555)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![License: MIT](https://img.shields.io/github/license/Geisterwerk/VelluraPDF)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)

[English](README.md) · **Deutsch**

Schneller, moderner PDF-Viewer und -Editor für den Desktop. Alles läuft lokal, ohne Cloud, ohne Konto, ohne Wasserzeichen.
Die Oberfläche gibt es auf Deutsch und Englisch.

**[⬇ Download für Windows, Linux und macOS](https://github.com/Geisterwerk/VelluraPDF/releases/latest)** – sofort startklar, ohne .NET-Installation ([Details](#installation)).

![VelluraPDF – helles Design](docs/screenshot-light.png)

<details>
<summary>Dunkles Design</summary>

![VelluraPDF – dunkles Design](docs/screenshot-dark.png)
</details>

## Funktionen

- **Bequem lesen:** Tabs, Suche über alle offenen Dokumente, Lesezeichen, Buchansicht und Präsentation im Vollbild
- **Kommentieren & ausfüllen:** Markierungen, Formen, Notizen, Formulare ausfüllen, handschriftliche Unterschrift und Stempel
- **Seiten organisieren:** Zusammenführen, Teilen, Drehen, Umsortieren und Löschen – oder PDFs aus Fotos und Scans erstellen
- **Starke Werkzeuge:** Texterkennung (OCR, Windows), zwei PDFs vergleichen, echtes Schwärzen, Komprimieren
- **Drucken** mit Vorschau, mehreren Seiten pro Blatt und beidseitigem Druck
- **Privat:** Alles läuft lokal – die einzige Verbindung ist eine abschaltbare Versionsabfrage
- **Plattformübergreifend:** Windows, Linux und macOS, helles und dunkles Design, Deutsch und Englisch

<details>
<summary><b>Alle Funktionen im Detail</b></summary>

### Anzeigen & Navigieren

- **Anzeigen & Navigieren:** flüssiges Scrollen auch bei Tausenden Seiten, Zoom bis 1600 % (Strg+Mausrad am Cursor verankert, Seitenbreite, ganze Seite; bei hohem Zoom gestochen scharf durch Kachel-Rendering), Miniaturen, Gliederung/Lesezeichen, Volltextsuche mit Hervorhebung (wahlweise „Groß-/Kleinschreibung beachten“ und „Nur ganze Wörter“) – auf Wunsch („In allen offenen Tabs suchen“) über alle offenen Dokumente, die Treffer nach Dokument gruppiert; ein Klick auf einen Treffer in einem anderen Dokument wechselt in dessen Tab und springt zur Fundstelle
- **Tabs:** mehrere Dokumente gleichzeitig offen, jedes in einem eigenen Tab mit eigener Ansicht und eigenem Rückgängig-Verlauf; ist eine Datei schon offen, wird nur zu ihrem Tab gewechselt. Schließen per Kreuz, mittlerer Maustaste oder Strg+W, beim Beenden wird für jedes geänderte Dokument nachgefragt. Tabs lassen sich mit der Maus umsortieren (oder Strg+Umschalt+Bild↑/↓). Beim nächsten Start sind die zuletzt offenen Tabs in derselben Reihenfolge wieder da, jeweils an der zuletzt gelesenen Stelle – abschaltbar in den Einstellungen; passwortgeschützte Dateien werden dabei nicht automatisch geöffnet
- **Lesezeichen:** im Tab „Inhalt“ mit „Lesezeichen“ (Strg+B) die oben sichtbare Stelle merken, umbenennen (F2), verschieben, ein- und ausrücken (Alt+Pfeiltasten), löschen (Entf) oder auf eine neue Stelle setzen – auch vorhandene Lesezeichen des Dokuments. Gespeichert wird als normale PDF-Gliederung, die Acrobat, Edge, Chrome, Firefox und andere PDF-Programme anzeigen; gelöschte Lesezeichen bleiben dabei nicht unsichtbar in der Datei zurück. „Aus Überschriften erstellen“ (Zauberstab-Knopf) legt eine ganze Gliederung automatisch an: Überschriften werden an Schriftgröße und Fettdruck erkannt, jede Schrift ergibt eine Ebene – auch kleinere fette Titel wie „Übung 1.2:“ –, fett oder größer gesetzte Absätze, wiederkehrende Kopf- und Fußzeilen sowie Seitenzahlen werden übergangen; Vorschau mit Seitenzahlen, 1–4 Ebenen, vorhandene Lesezeichen ersetzen oder ergänzen, in einem Schritt rückgängig. Nicht bei verschlüsselten PDFs
- **Inhaltsverzeichnis-Seite** (Knopf im Tab „Inhalt“): setzt aus den Lesezeichen eine Seite mit allen Kapiteln (1–4 Ebenen, Hauptkapitel fett, Punkte bis zur Seitenzahl) – am Anfang oder nach einem Deckblatt, bei langen Gliederungen auf mehreren Seiten. Jeder Eintrag ist ein Link, die Seitenzahlen zählen das neue Verzeichnis mit; in einem Schritt rückgängig
- **Kommentare zusammenfassen** (Tab „Notizen“ oder Menü „Kommentieren“): alle Anmerkungen nach Seiten geordnet – Art, Verfasser, Datum, der markierte Text und der Kommentar – als PDF oder Textdatei speichern
- **Dateianhänge** (Büroklammer-Tab, erscheint bei PDFs mit Anhängen; „Datei anhängen …“ im Menü „Werkzeuge“): eingebettete Dateien – etwa die XML-Daten einer E-Rechnung (ZUGFeRD/Factur-X) – auflisten, öffnen, speichern, Dateien anhängen und entfernen (mit Rückgängig). Programme und Skripte werden nicht direkt geöffnet, nur gespeichert
- **Ebenen** (Tab „Ebenen“, nur bei PDFs mit Ebenen – z. B. Pläne, Karten oder Druckvorlagen): Ebenen per Kästchen ein- und ausblenden, gruppiert und eingerückt wie im Dokument; gesperrte Ebenen bleiben, wie sie sind. Das ändert nur die Ansicht – Drucken und Bildexport zeigen, was sichtbar ist, gespeichert wird die ursprüngliche Sichtbarkeit, und das Dokument gilt nicht als geändert. Nicht bei verschlüsselten PDFs
- **Buchansicht:** zwei Seiten nebeneinander – wahlweise mit einzelner Titelseite wie in einem gedruckten Buch (Knopf mit dem Buch in der Zoomleiste); Blättern springt dann eine Doppelseite weiter, „Ganze Seite“ zeigt die ganze Doppelseite
- **Präsentation:** F5 / Strg+L oder der Knopf neben der Suche zeigt das Dokument ab der aktuellen Seite im Vollbild auf Schwarz; Pfeiltasten, Leertaste, Bild auf/ab, Mausrad oder Klick blättern, Pos1/Ende springen an Anfang/Ende, Esc beendet – danach steht die Ansicht auf der zuletzt gezeigten Seite
- **Text kopieren:** im Auswahl-Werkzeug über den Text ziehen (Textcursor zeigt, wo Text ist), dann Strg+C oder Rechtsklick → „Kopieren“; Strg+A wählt den Text der aktuellen Seite. Gescannte Seiten enthalten nur ein Bild und keinen auswählbaren Text
- **Links:** Links im Dokument lassen sich im Auswahl-Werkzeug anklicken – Sprünge an eine andere Stelle im Dokument ebenso wie Web- und E-Mail-Adressen, auch solche, die nur als Text dastehen („https://…“, „www.…“). Beim Darüberfahren erscheint das Ziel. Webadressen öffnen sich im Browser, E-Mail-Adressen im Mailprogramm; andere Arten von Links (andere Dateien, Programme, Skripte) werden bewusst nicht ausgeführt. Ziehen über einen Link markiert weiterhin dessen Text
- **Links anlegen** (Werkzeug „Link“, Taste L): einen Bereich aufziehen und mit einer Seite im Dokument oder einer Web- bzw. E-Mail-Adresse verknüpfen. Im Werkzeug sind alle Links als Rahmen zu sehen; ein Klick auf einen Link ändert sein Ziel oder entfernt ihn (auch vorhandene Links). Rückgängig machbar; die Links sind unsichtbar und funktionieren in jedem PDF-Programm
- **Zurück & vor:** Nach einem Sprung über Link, Lesezeichen, Notizen-Liste, Seitenzahl oder erste/letzte Seite führt Alt+← (oder die Zurück-Taste der Maus bzw. ← in der Navigationsleiste) an die Stelle davor zurück, Alt+→ wieder vor – wie im Browser
- **Zuletzt geöffnet:** Liste auf dem Startbildschirm und in der Titelleiste; jede Datei öffnet wieder auf der zuletzt gelesenen Seite

### Kommentieren & Bearbeiten

- **Anmerkungen:** Text markieren, unterstreichen, durchstreichen; Rechtecke, Ellipsen, Linien und Pfeile (mit Umschalt in 15°-Schritten), Freihandlinien; Notizen (Kommentare) und Freitext – auswählen, verschieben, umfärben, löschen, alles mit Rückgängig. 18 Palettenfarben (kräftig, gedeckt, Textmarker-Töne) und „Weitere Farben …“ mit freier Farbwahl und Hex-Eingabe; frei gewählte Farben bleiben unter „Eigene Farben“ erhalten. Rechtecke und Ellipsen lassen sich füllen, Deckkraft 25–100 % – auch nachträglich für eine ausgewählte Anmerkung. Übersicht aller Anmerkungen in der Seitenleiste „Notizen“. Gespeichert als Standard-PDF-Anmerkungen, sichtbar in jedem PDF-Programm
- **Formulare ausfüllen:** Textfelder, Kontrollkästchen, Optionsfelder, Auswahl- und Listenfelder direkt im Dokument bedienen (Tab springt zum nächsten Feld, Strg+A/C/X/V und Rückgängig im Feld); ausfüllbare Felder sind dezent hervorgehoben, die Werte werden normal gespeichert
- **Formularfelder anlegen** (Werkzeug „Formularfeld“, Taste D): einen Rahmen aufziehen und ein Textfeld (ein- oder mehrzeilig), Kontrollkästchen oder eine Auswahlliste anlegen – mit Name, Vorgabewert, Optionen, Pflichtfeld und Schriftgröße. Im Werkzeug sind alle Felder als Rahmen zu sehen; ein Klick auf ein Feld ändert es oder entfernt es (auch Felder vorhandener Formulare). Rückgängig machbar; die Felder lassen sich danach in jedem PDF-Programm ausfüllen. Nicht bei verschlüsselten PDFs
- **Unterschreiben:** Unterschrift einmal mit Maus, Stift oder Finger zeichnen (schwarz oder blau); sie wird nur lokal gespeichert (unter Windows verschlüsselt, nicht im Roaming-Profil) und lässt sich danach per Klick setzen – in Standardgröße oder in einen aufgezogenen Rahmen eingepasst. Eingefügt als Freihand-Anmerkung: verschiebbar, löschbar, rückgängig zu machen. Das ist eine sichtbare Unterschrift, keine digitale (zertifikatsbasierte) Signatur
- **Digitale Signaturen prüfen:** Trägt ein PDF eine zertifikatsbasierte Signatur (PAdES oder das verbreitete ältere Format), zeigt eine Leiste gleich nach dem Öffnen, ob das Dokument seit dem Signieren verändert wurde und wessen Zertifikat verwendet wurde; „Details“ nennt Aussteller, angegebene Zeit, Zeitstempel, Grund und Fingerabdruck. Wurde später etwas ergänzt, lässt sich der signierte Stand als eigene Datei speichern. Zertifikaten kann man nach dem Vergleich des Fingerabdrucks vertrauen. Geht ohne Internet und auf allen Plattformen – Sperrungen werden nicht abgefragt, und welche Aussteller bekannt sind, hängt vom System ab. Eine unveränderte signierte Datei behält beim Speichern unter anderem Namen ihre Signatur; beim Speichern von Änderungen wird sie nach Rückfrage entfernt. Digitale Signaturen erstellen kann VelluraPDF nicht
- **Stempel:** fertige Stempel wie „ENTWURF“, „GEPRÜFT“, „GENEHMIGT“ oder „VERTRAULICH“ (Stempel-Knopf in der Werkzeugleiste), auf Wunsch mit dem heutigen Datum als zweiter Zeile, oder ein eigener Text. Setzen per Klick oder aufgezogenem Rahmen; als echte PDF-Stempel-Anmerkung eingefügt, die auch andere PDF-Programme anzeigen – verschiebbar, umfärbbar, Text per Doppelklick änderbar
- **Anmerkungen und Formulare reduzieren** (Menü „Kommentieren“): Anmerkungen, Notizen und ausgefüllte Formularfelder werden fest in die Seiten übernommen – sie sehen gleich aus, lassen sich aber auch in anderen PDF-Programmen nicht mehr bearbeiten, verschieben oder ausfüllen (z. B. bevor man ein unterschriebenes oder ausgefülltes Formular verschickt). Für alle Seiten oder nur die aktuelle bzw. die ausgewählten; Links bleiben erhalten, nicht mehr vorhandene Felder werden aus dem Formular entfernt. Rückgängig bis zum Schließen des Dokuments. Nicht bei verschlüsselten PDFs
- **Bilder & Text einfügen:** PNG, JPEG, BMP, GIF oder WebP per Klick in Originalgröße oder in einen aufgezogenen Bereich setzen; Text in Standardschrift als festen Seiteninhalt – auch auf gedrehten Seiten aufrecht, mit Rückgängig
- **Seiten bearbeiten:** drehen, löschen, per Drag-and-Drop in der Miniaturleiste umsortieren, leere Seiten einfügen (vor oder nach der aktuellen Seite, im Format der Nachbarseite) – alles mit Rückgängig/Wiederholen
- **Seiten zuschneiden** (Menü „Seiten“ oder Kontextmenü der Miniaturen): Ränder in mm abschneiden, den Bereich in der Vorschau aufziehen oder mit „Weiße Ränder erkennen“ automatisch bis an den Inhalt – für die aktuelle, die ausgewählten oder alle Seiten. Der abgeschnittene Teil wird nur ausgeblendet und bleibt in der Datei (zum echten Entfernen: Schwärzen); „Zuschnitt aufheben“ zeigt wieder die ganze Seite
- **Wasserzeichen, Kopf- und Fußzeile** (Menü „Bearbeiten“, je ein eigener Dialog): ein Wasserzeichen wie „ENTWURF“ – diagonal oder waagerecht, in drei Größen, grau, rot, blau oder schwarz, mit einstellbarer Deckkraft – oder eine Kopf- bzw. Fußzeile an einer von sechs Positionen, mit den Platzhaltern `{seite}`, `{seiten}`, `{datum}` und `{datei}` (z. B. „Seite 3 von 12“), Schriftgröße, Abstand zum Rand und erster Seitenzahl. Für die Auswahl oder alle Seiten, mit Vorschau; wird jeweils in einem Schritt (rückgängig machbar) in den Seiteninhalt geschrieben. Verwendet die PDF-Standardschrift (lateinische Buchstaben inkl. Umlaute und Akzente)

### Seiten & Dateien

- **Zusammenführen:** mehrere PDFs auf einmal öffnen oder auf der Startseite ablegen ergibt ein neues Dokument (auf ein offenes Dokument abgelegte Dateien öffnen sich in eigenen Tabs); weitere PDFs am Ende, am Anfang, nach der aktuellen Seite oder per Drag-and-Drop an beliebiger Stelle der Miniaturleiste einfügen (auch passwortgeschützte Quellen); bereits offene Tabs über „Tabs zusammenführen …“ im Menü „Seiten“ zu einem neuen Dokument kombinieren oder über Einfügen → „Aus offenen Tabs …“ an das aktuelle anhängen – Reihenfolge wählbar, ungespeicherte Änderungen der Tabs werden mitgenommen
- **Teilen & Extrahieren:** gewählte Seiten als neue Datei, nach Bereichen (`1-3, 5, 8-`), alle N Seiten oder jede Seite einzeln – mit Live-Vorschau der entstehenden Dateien
- **Als Bild oder Text exportieren:** „Als Bild oder Text exportieren …“ im Menü „Werkzeuge“ oder in der Miniaturleiste speichert Seiten als PNG (verlustfrei) oder JPEG mit 96, 150 oder 300 dpi – je Seite eine Datei, Anmerkungen und ausgefüllte Formularfelder inklusive – oder den Text der gewählten Seiten als eine .txt-Datei, oder die eingebetteten Bilder (Fotos, Grafiken) in Originalauflösung – JPEGs genau so, wie sie im PDF stecken, alles andere als PNG; ein Bild, das auf mehreren Seiten vorkommt, wird nur einmal gespeichert. Vorschau der Dateinamen und Pixelgröße; vorhandene Dateien werden nur nach Rückfrage ersetzt
- **Seiten aus Bildern:** Bilder (JPEG, PNG, BMP, GIF, WebP) öffnen oder auf der Startseite ablegen ergibt ein neues PDF mit einer Seite je Bild – z. B. für Scans und Fotos vom Handy. Über „PDF oder Bilder einfügen“ bzw. per Drag-and-Drop in die Miniaturleiste kommen Bilder als neue Seiten in ein offenes Dokument (ein Schritt zum Rückgängigmachen). Jede Seite ist so groß wie möglich innerhalb von A4, im Hoch- oder Querformat wie das Bild, ohne Ränder. Fotos werden anhand der Kamera-Angaben (EXIF) aufrecht gedreht; JPEG-Dateien werden unverändert übernommen, das PDF wird also kaum größer als die Fotos
- **PDF komprimieren:** „PDF komprimieren …“ im Menü „Werkzeuge“ verkleinert Bilder auf eine Zielauflösung (Klein 100 dpi, Mittel 150 dpi, Hoch 220 dpi – gemessen an ihrer tatsächlichen Größe auf der Seite), speichert Fotos als JPEG neu, packt unkomprimierte Inhalte und entfernt Unbenutztes. Vorher zeigt VelluraPDF die Größe vorher/nachher; das Ergebnis wird immer eine neue Datei („Speichern unter“) und öffnet sich in einem neuen Tab, das Original bleibt unverändert. Grafiken und Bildschirmfotos mit wenigen Farben bleiben verlustfrei, Transparenzmasken und Sonderformate (z. B. CMYK) werden nicht angefasst. Nicht bei verschlüsselten PDFs
- **Vorlesen:** der Knopf mit dem Sprecher oben rechts, „Vorlesen“ im Menü „Ansicht“ oder Strg+Umschalt+Y liest mit der Sprachausgabe des Systems ab der aktuellen Seite bis zum Ende vor – die Ansicht blättert mit, Silbentrennungen am Zeilenende werden zusammengezogen –, oder nur den markierten Text (Rechtsklick → „Vorlesen“). „Stopp“ in der Statusleiste, ein erneuter Klick auf den Knopf oder noch einmal Strg+Umschalt+Y hält an. Windows nutzt die eingestellte Windows-Stimme, macOS `say`, Linux `spd-say` oder `espeak-ng`; es wird nichts ins Netz geschickt
- **Eigene Seitennummern:** „Seitennummern …“ im Menü „Seiten“ legt Bereiche mit eigenem Format fest – z. B. „i, ii, iii“ für das Vorwort, danach „1, 2, 3“, oder „Anhang A, B“ (Format, Präfix, Startzahl; Vorschau im Dialog). Die Nummern erscheinen im Seitenfeld (mit der echten Seite in Klammern), unter den Miniaturen, bei den Lesezeichen und im Inhaltsverzeichnis; ins Seitenfeld kann man sie auch eintippen („iv“). Sie werden als normale Seitenbeschriftungen gespeichert, die auch andere PDF-Programme zeigen, rücken beim Löschen und Einfügen von Seiten mit und sind rückgängig machbar
- **Stapelverarbeitung:** „Stapelverarbeitung …“ im Menü „Werkzeuge“ bearbeitet mehrere PDFs in einem Rutsch – Texterkennung, Wasserzeichen, Komprimieren und Passwortschutz, einzeln oder kombiniert (in dieser Reihenfolge). Die Ergebnisse landen mit Namenszusatz (z. B. „ (bearbeitet)“) im gewählten Ordner; Originale und vorhandene Dateien bleiben unangetastet, passwortgeschützte PDFs werden übersprungen. Fortschritt und Abbrechen in der Statusleiste, am Ende eine Übersicht mit „Ordner öffnen“
- **Seiten pro Blatt & Broschüre:** „Seiten pro Blatt …“ im Menü „Seiten“ erstellt ein neues PDF mit 2, 4, 6, 9 oder 16 verkleinerten Seiten pro Blatt (A4, A3, Letter oder Originalgröße; das Blatt wird automatisch so gedreht, dass die Seiten möglichst groß erscheinen) – oder eine Broschüre: Die Seiten werden so angeordnet, dass die beidseitig gedruckten und in der Mitte gefalteten Blätter ein geheftetes Heft ergeben; fehlende Seiten am Ende bleiben leer. Reihenfolge zeilen- oder spaltenweise, Rand und auf Wunsch Rahmen; Vorschau der ersten Blätter. Die Seiten werden als Vektorgrafik eingebettet, Text bleibt scharf und durchsuchbar; Anmerkungen und ausgefüllte Formularfelder sind mit drauf. Das Ergebnis öffnet sich in einem neuen Tab, das Original bleibt unverändert. Nicht bei verschlüsselten PDFs
- **Mit Passwort schützen** (Menü „Werkzeuge“): AES-256-Verschlüsselung (wie Acrobat) mit einem Passwort zum Öffnen und/oder Einschränkungen für Drucken, Kopieren und Ändern mit eigenem Berechtigungspasswort; die Datei wird gleich gespeichert. Bei einem geschützten Dokument lässt sich der Schutz ändern oder entfernen – sind Einschränkungen gesetzt, nur mit dem Berechtigungspasswort
- **Versteckte Daten entfernen** (Menü „Werkzeuge“): zeigt, was in der Datei steckt, ohne auf den Seiten sichtbar zu sein – Metadaten (Titel, Autor, XMP, Vorschaubilder), Kommentare, Dateianhänge sowie Skripte und Aktionen – und speichert eine bereinigte Kopie ohne die gewählten Daten; alte Fassungen und verwaiste Objekte fallen immer weg. Das Original bleibt unverändert
- **Dokumenteigenschaften** (Menü „Werkzeuge“ oder Strg+D): Titel, Autor, Betreff und Stichwörter lassen sich ändern; dazu Anzeige von erstellendem Programm, PDF-Erzeuger, Erstell- und Änderungsdatum, Ordner, Dateigröße, Seitenzahl und -format, PDF-Version und Verschlüsselung. „Metadaten entfernen …“ löscht alle diese Angaben aus der Datei – auch versteckte XMP-Metadaten und Programmdaten aus Office- oder Adobe-Programmen –, z. B. vor der Weitergabe. Änderungen wirken beim Speichern und lassen sich bis dahin rückgängig machen; beim Bearbeiten entfallen die XMP-Metadaten des Dokuments, damit andere PDF-Programme nicht weiter die alten Angaben zeigen. Verschlüsselte PDFs: nur Anzeige
- **Drucken:** eigener Druckdialog mit Seitenvorschau – Drucker, Seiten, Kopien, Hoch-/Querformat, Farbe oder Schwarz-Weiß; unter „Weitere Einstellungen“ Papierformat, Seiten pro Blatt (bis 16), Skalieren (Standard, an Papier anpassen, Prozent) und beidseitiger Druck. Unter Windows zusätzlich die Einstellungen des Druckertreibers. Die Vorschau zeigt das Blatt so, wie es aus dem Drucker kommt. Unter Windows gehen die Seiten vektoriell an den Drucker, unter Linux und macOS über CUPS (`lp`). Seiten, die nicht zur Papierausrichtung passen, werden gedreht, zu große passend verkleinert; ausgefüllte Formularfelder und Anmerkungen werden mitgedruckt
- **Speichern:** atomar über eine Temp-Datei; schlägt das Schreiben fehl, bleibt das Original unverändert und die Änderungen bleiben in der App erhalten. Verschlüsselung bleibt erhalten.
- **Robust:** beschädigte PDFs werden repariert, passwortgeschützte Dokumente per Dialog geöffnet, verständliche Fehlermeldungen

### Werkzeuge

- **Texterkennung (OCR, Windows):** „Text erkennen (OCR) …“ im Menü „Werkzeuge“ macht Text durchsuchbar, der nur als Bild oder Grafik vorliegt – gescannte Seiten, Text in Bildern und in Pfade umgewandelte Schrift (z. B. aus InDesign). Alle Seiten werden mit der in Windows 10/11 eingebauten Texterkennung gelesen (offline, in der Sprache des Benutzerkontos); was noch nicht als Text vorhanden ist, liegt danach unsichtbar über der Seite – Suchen, Markieren und Kopieren funktionieren, das Aussehen bleibt gleich, vorhandener Text wird nicht verdoppelt. Bei langen Dokumenten lässt sich die Erkennung in der Statusleiste abbrechen. Rückgängig mit Strg+Z, gespeichert wird er wie jeder andere Text, sodass auch andere PDF-Programme ihn finden. Fehlt die Erkennungssprache, erklärt VelluraPDF, wo man sie in Windows hinzufügt. Unter Linux und macOS gibt es den Menüpunkt nicht
- **Zwei PDFs vergleichen:** „Mit anderem PDF vergleichen …“ im Menü „Werkzeuge“ vergleicht das offene Dokument mit einer zweiten Datei: Seiten werden über ihren Text einander zugeordnet (eingefügte oder gelöschte Seiten verschieben den Rest nicht), dann Wort für Wort verglichen – links rot, was entfernt wurde, rechts grün, was neu ist. Seiten ohne Text (Scans) werden als Bild verglichen. Liste aller Seitenpaare, F3 / Umschalt+F3 springen zur nächsten bzw. vorigen Änderung
- **Schwärzen:** Werkzeug „Schwärzen“ (X): Bereiche aufziehen, ausgewählten Text per Rechtsklick vormerken oder einen Begriff (z. B. einen Namen) im ganzen Dokument vormerken; „Schwärzen anwenden“ entfernt den Inhalt darunter vollständig. Die betroffenen Seiten werden dabei zu Bildern (300 dpi, Text darauf ist danach nicht mehr auswählbar), Anmerkungen und Formularwerte dieser Seiten werden mit entfernt, und beim Speichern bleiben keine alten Reste in der Datei. Dabei werden auch Tag-Struktur (Barrierefreiheit), XFA-Formulardaten und Vorschaubilder des ganzen Dokuments entfernt, weil sie Text der Seiten ein zweites Mal enthalten können. Rückgängig bis zum Speichern. Das Ergebnis vor der Weitergabe bitte selbst prüfen – Dateiname, Lesezeichen, Dokumenteigenschaften, eingebettete Dateien sowie Feldnamen und Auswahllisten von Formularfeldern werden nicht geschwärzt. Dokumenteigenschaften und versteckte Metadaten entfernt „Metadaten entfernen …“ in den Dokumenteigenschaften

### Programm

- **Menüleiste:** oben in der Titelleiste stehen Ansicht, Kommentieren, Bearbeiten, Seiten und Werkzeuge – wie eine klassische Menüleiste: Ist ein Menü offen, öffnet das Überfahren das nächste, Pfeiltasten wechseln zwischen den Menüs, Alt+Buchstabe öffnet sie direkt (z. B. Alt+S für „Seiten“). „Ansicht“ bündelt Zoom, Seitenanordnung, Blättern und Vorlesen; die übrigen Menüs enthalten alle Werkzeuge und Funktionen dieser Kategorie samt Tastenkürzeln, Stempeln und gespeicherten Unterschriften. Die Anmerkungswerkzeuge stehen weiterhin in der senkrechten Werkzeugleiste links neben dem Dokument
- **Einstellungen** (Menü ⋮ oben rechts oder Strg+,): Erscheinungsbild (wie System, hell oder dunkel – wird gemerkt, auch beim Knopf Hell/Dunkel), Zoom für neu geöffnete Dokumente (Seitenbreite, ganze Seite, 100 %), Tab der Seitenleiste beim Öffnen („Inhalt“ bei PDFs mit Lesezeichen oder immer „Seiten“), Sprache (wie System, Deutsch oder Englisch – gilt nach einem Neustart), letzte Tabs beim Start, Standard-PDF-Programm (Windows), Stempel mit Datum. Außerdem lassen sich die Liste „Zuletzt geöffnet“ leeren und gespeicherte Unterschriften löschen. Änderungen gelten sofort
- **Standard-PDF-Programm (Windows):** „VelluraPDF als Standard-PDF-Programm festlegen“ auf der Startseite trägt VelluraPDF für das eigene Benutzerkonto ein und öffnet die Windows-Einstellungen, in denen man es auswählt (Windows erlaubt Programmen nicht, das selbst zu tun). Ein Doppelklick auf ein PDF öffnet es dann als neuen Tab im bereits laufenden Fenster
- **Update-Hinweis:** Beim Start fragt VelluraPDF bei GitHub, ob es eine neuere Version gibt, und zeigt sie unten rechts in der Statusleiste an; ein Klick öffnet die Release-Seite im Browser. Es wird nichts automatisch heruntergeladen oder installiert und außer der Versionsnummer nichts übertragen. Das ✕ blendet den Hinweis für diese Version aus. Abschaltbar in den Einstellungen, dort auch „Jetzt suchen“. Das ist die einzige Internetverbindung, die VelluraPDF selbst aufbaut
- **Modern:** Fluent-Design, helles und dunkles Theme (folgt dem System), eigene Titelleiste, Drag-and-Drop von Dateien

</details>

## Datenschutz

- Dokumente werden nur auf dem eigenen Rechner geöffnet, bearbeitet und gespeichert – nichts wird hochgeladen, es gibt kein Konto und keine Telemetrie. Auch die Texterkennung (OCR) läuft offline.
- Die einzige Verbindung, die VelluraPDF selbst aufbaut, ist die Versionsabfrage beim Start: Sie fragt bei GitHub nach der neuesten Version und lässt sich in den Einstellungen abschalten. Weblinks in einem Dokument öffnen sich nur, wenn Sie sie anklicken, im Browser.
- Einstellungen, zuletzt geöffnete Dateien und gespeicherte Unterschriften bleiben auf dem eigenen Rechner: unter Windows in `%LOCALAPPDATA%\VelluraPDF` (Unterschriften verschlüsselt), unter Linux in `~/.config/VelluraPDF` und unter macOS in `~/Library/Application Support/VelluraPDF`.

Einzelheiten: [Datenschutzerklärung](PRIVACY.de.md).

## Installation

Fertige Pakete gibt es unter [Releases](https://github.com/Geisterwerk/VelluraPDF/releases) – ohne .NET-Installation lauffähig:

| System | Paket | Hinweis |
|---|---|---|
| Windows 10/11 (x64) | `…-win-x64-setup.exe` oder `…-win-x64.zip` | Installer braucht keine Administratorrechte; registriert VelluraPDF optional als PDF-Programm und öffnet am Ende auf Wunsch die Windows-Einstellungen, um es als Standard festzulegen. Da nicht signiert, warnt SmartScreen beim ersten Start („Weitere Informationen“ → „Trotzdem ausführen“). Ist unter Windows 11 Smart App Control eingeschaltet, wird VelluraPDF ganz blockiert; Ausnahmen für einzelne Programme sieht Windows dort nicht vor. |
| Linux (x64) | `…-linux-x64.tar.gz` | Entpacken, `./install.sh` (installiert nach `~/.local`, mit Menüeintrag) oder direkt `app/VelluraPDF` starten. |
| macOS (Apple Silicon / Intel) | `…-osx-arm64.zip` / `…-osx-x64.zip` | `VelluraPDF.app` in „Programme“ ziehen. Nicht notarisiert, daher blockiert macOS den ersten Start: unter Systemeinstellungen → „Datenschutz & Sicherheit“ → „Dennoch öffnen“ freigeben oder `xattr -cr /Applications/VelluraPDF.app` ausführen. Meldet macOS die App als beschädigt (bis Version 1.11.0), hilft nur der Befehl. |

Die Prüfsummen stehen in `SHA256SUMS.txt`.

## Richtlinie zur Code-Signierung (Code signing policy)

Die Windows-Pakete sind **noch nicht signiert**. Wir beantragen bei der SignPath Foundation die kostenlose Code-Signierung für Open-Source-Projekte. Wird der Antrag angenommen, gilt:

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **Entwicklung und Prüfung (Committers and reviewers):** [Geisterwerk](https://github.com/Geisterwerk). Pull Requests anderer werden vor der Übernahme geprüft.
- **Freigabe (Approvers):** [Geisterwerk](https://github.com/Geisterwerk). Jede Version wird vor dem Signieren von Hand freigegeben.
- **Build:** Signiert werden nur Pakete, die der öffentliche [Release-Workflow](.github/workflows/release.yml) auf GitHub aus diesem Repository baut.
- **Datenschutz:** siehe [Datenschutzerklärung](PRIVACY.de.md).

## Aus dem Quellcode starten

Voraussetzung: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/Geisterwerk/VelluraPDF.git
cd VelluraPDF
dotnet run --project src/VelluraPdf.App -- [datei.pdf]
```

Optionen: `--dark` / `--light` erzwingen ein Theme, `--lang=de` / `--lang=en` die Sprache der Oberfläche.

Eigenständige Anwendung bauen (Beispiel Windows x64):

```powershell
dotnet publish src/VelluraPdf.App -c Release -r win-x64 --self-contained -o publish/win-x64
```

Tests: `dotnet test` (Engine-, Core- und Headless-UI-Tests).

Wie man ein Release erstellt und den Windows-Installer baut, steht in [CONTRIBUTING.md](CONTRIBUTING.md) (Englisch).

## Tastenkürzel

<details>
<summary>Alle Tastenkürzel anzeigen</summary>

Auf dem Mac gilt ⌘ statt Strg; nur der Tab-Wechsel bleibt bei Ctrl+Tab.

| Aktion | Kürzel |
|---|---|
| Öffnen / Speichern / Speichern unter | Strg+O / Strg+S / Strg+Umschalt+S |
| Neuer Tab / Tab schließen | Strg+T / Strg+W (Strg+F4) |
| Nächster / vorheriger Tab | Strg+Tab / Strg+Umschalt+Tab |
| Tab nach links / rechts verschieben | Strg+Umschalt+Bild↑ / Strg+Umschalt+Bild↓ |
| Drucken | Strg+P |
| Rückgängig / Wiederholen | Strg+Z / Strg+Y (Strg+Umschalt+Z) |
| Nächste / vorherige Seite | Strg+Bild↓ / Strg+Bild↑ |
| Zurück zur vorherigen Stelle / wieder vor (nach Links, Lesezeichen …) | Alt+← / Alt+→, Maus-Seitentasten |
| Erste / letzte Seite | Strg+Pos1 / Strg+Ende |
| Vergrößern / Verkleinern / 100 % | Strg++ / Strg+− / Strg+0 |
| Seitenbreite / ganze Seite | Strg+1 / Strg+2 |
| Seite drehen rechts / links | Strg+R / Strg+Umschalt+R |
| Seiten löschen | Entf (in der Miniaturleiste) |
| Seiten extrahieren / PDF teilen | Strg+E |
| Dokumenteigenschaften | Strg+D |
| PDF am Ende anhängen | Strg+Umschalt+I |
| Suchen / nächster / vorheriger Treffer | Strg+F / F3 / Umschalt+F3 |
| Ausgewählten Text kopieren / Text der Seite auswählen | Strg+C / Strg+A |
| Seitenleiste ein/aus | F9 |
| Vorlesen starten / anhalten | Strg+Umschalt+Y |
| Präsentation im Vollbild | F5 / Strg+L (Esc beendet) |
| Werkzeuge: Auswählen / Markieren / Unterstreichen / Durchstreichen | V / H / U / S |
| Werkzeuge: Rechteck / Ellipse / Freihand / Notiz / Freitext | R / E / P / N / T |
| Werkzeuge: Bild / Text einfügen (fester Seiteninhalt) | B / F |
| Werkzeuge: Link / Formularfeld / Schwärzen | L / D / X |
| PDF-Vergleich: nächste / vorherige Änderung | F3 / Umschalt+F3 |
| Anmerkung löschen / Werkzeug verlassen bzw. Textauswahl aufheben | Entf / Esc |
| Formularfeld: nächstes Feld / Eingabe beenden | Tab / Esc |

</details>

## Architektur

Strikte Trennung in Engine (PDFium), Core (Sitzung, Undo/Redo, Hintergrund-Worker, Render-Cache) und UI (Avalonia).
Details: [ARCHITECTURE.md](ARCHITECTURE.md).

## Meilensteine

Was bisher dazugekommen ist – die Änderungen jeder Version stehen unter [Releases](https://github.com/Geisterwerk/VelluraPDF/releases). Ideen und Wünsche gern als [Issue](https://github.com/Geisterwerk/VelluraPDF/issues).

- [x] PDFs zusammenführen und teilen
- [x] Annotationen: Markieren, Formen, Kommentare, Freitext
- [x] Bilder und Textfelder einfügen
- [x] Neue Seiten aus Bildern (Scans, Handyfotos)
- [x] Kachel-Rendering für sehr hohe Zoomstufen
- [x] Zuletzt geöffnete Dateien (mit „weiterlesen, wo man aufgehört hat“)
- [x] Installer und Releases (Windows-Installer, Linux-Paket, macOS-App) per GitHub Actions
- [x] Update auf Avalonia 12
- [x] Formulare (AcroForm) ausfüllen
- [x] Drucken
- [x] Mehrere Dokumente in Tabs
- [x] Stempel (Entwurf, Geprüft + Datum …)
- [x] Einstellungsdialog
- [x] Lesezeichen anlegen und bearbeiten
- [x] PDF komprimieren
- [x] Hinweis auf neue Versionen
- [x] Texterkennung (OCR) für gescannte Seiten (Windows)
- [x] Englische Oberfläche
- [x] Klickbare Links mit Zurück/Vor
- [x] Dokumenteigenschaften bearbeiten und Metadaten entfernen
- [x] Leere Seiten einfügen, Seiten als Bild oder Text exportieren
- [x] Seiten zuschneiden
- [x] Wasserzeichen, Kopf- und Fußzeilen mit Seitenzahlen
- [x] Eingebettete Bilder exportieren
- [x] Lesezeichen aus Überschriften erstellen
- [x] Mehrere Seiten pro Blatt und Broschüre
- [x] Mit Passwort schützen und versteckte Daten entfernen
- [x] Links und Formularfelder anlegen
- [x] Inhaltsverzeichnis-Seite und Kommentar-Zusammenfassung
- [x] Dateianhänge
- [x] Stapelverarbeitung und offene Tabs zusammenführen
- [x] Eigene Seitennummern
- [x] Vorlesen
- [x] Menüleiste mit Kategorien
- [x] Linien und Pfeile, Suchoptionen (Groß-/Kleinschreibung, ganze Wörter)
- [x] Anmerkungen und Formulare reduzieren, Ebenen ein- und ausblenden
- [x] Digitale Signaturen prüfen

## Mitmachen

Fehlermeldungen, Ideen und Pull Requests sind willkommen – auf Deutsch oder Englisch. [CONTRIBUTING.md](CONTRIBUTING.md) (Englisch) erklärt Bauen, Testen, Übersetzungen und Releases. Die Architektur ist in [ARCHITECTURE.md](ARCHITECTURE.md) beschrieben.

## Lizenz

[MIT](LICENSE). Verwendete Drittkomponenten und deren Lizenzen: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md), die vollständigen Lizenztexte stehen in [licenses](licenses). Alle drei liegen auch jedem Download bei.
