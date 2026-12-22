# Konzept: Digitale Signaturen

Stand: 22.12.2026

Entschieden ist: VelluraPDF **prüft** digitale Signaturen (Version 1.11.0). Signieren und Gegenzeichnen sind
zurückgestellt; was dafür schon geklärt ist, steht unten.

## Prüfen

### Zwei Fragen, zwei Antworten

| Frage | Mögliche Antworten |
|---|---|
| **Ist das Dokument unverändert?** | unverändert · nach der Signatur ergänzt · verändert (ungültig) · nicht prüfbar |
| **Ist belegt, wer signiert hat?** | System kennt den Aussteller · Nutzer vertraut dem Zertifikat · unbekannt · abgelaufen |

Die Leiste über dem Dokument wird nur grün, wenn beides für alle Signaturen stimmt. Wörter wie „rechtsgültig“ oder
„qualifiziert“ kommen in der Oberfläche nicht vor: VelluraPDF beurteilt die Technik, nicht die Rechtswirkung.

### Festlegungen

- **Im Zweifel „nicht prüfbar“, nie „gültig“.** Ungewöhnlicher Aufbau, veraltete Verfahren (MD5, SHA-1, RSA unter 2048 Bit)
  und unbekannte Formate werden nicht schöngeredet.
- **Kein Netzzugriff.** Sperrungen werden nicht abgefragt, das steht im Dialog.
- **Vertrauen gilt für ein einzelnes Zertifikat**, nicht für alles, was ein Aussteller ausgibt. Vorher zeigt eine Rückfrage den Fingerabdruck.
- **Nachträgliche Ergänzungen** werden gemeldet, aber nicht bewertet. Der signierte Stand lässt sich als eigene Datei speichern.
- **Beim Neuschreiben** wird die ungültig gewordene Signatur entfernt, ihr Aussehen auf der Seite bleibt.
- **Unverändert unter anderem Namen gespeichert**, bleibt die Datei Byte für Byte gleich und die Signatur gültig.

### Plattformen

| | Windows | Linux | macOS |
|---|---|---|---|
| Unverändert? Wer? | ja | ja | ja |
| Bekannte Aussteller | Zertifikatspeicher von Windows | je nach Distribution | Schlüsselbund |
| Brainpool-Kurven | ja (mit OpenSSL-Signatur geprüft) | je nach Distribution | nein, Anzeige „nicht prüfbar“ |
| Automatische Tests | ja | ja | nein |

Die Ausstellerlisten der Systeme sind vor allem für Webseiten gedacht. Viele Aussteller von Signaturzertifikaten fehlen
dort, deshalb steht öfter „unbekannt“ als in Acrobat. Abhilfe wären die EU-Vertrauenslisten, deren Format gerade von
Version 5 auf 6 umgestellt wird.

### Geprüft

- 22 Tests: Stichproben über die ganze Datei (jedes geänderte Byte fällt auf), 16 verfälschte Bereichsangaben, Daten im
  reservierten Platz, untergeschobener Inhalt, fremde Signatur, vertauschtes Zertifikat, veraltete Verfahren, Zeitstempel.
- Mit OpenSSL erzeugte Signaturen (RSA, RSA-PSS, ECDSA P-256, Brainpool P-256) werden richtig beurteilt.
- 276 Test-PDFs aus [DSS](https://github.com/esig/dss), der Referenz der EU-Kommission (Stand 22.12.2026, nicht im Repository; LGPL).
  Dabei fielen vier Schwächen auf, die behoben sind: verschachtelte Unterschriftfelder wurden übersehen, unbekannte Verfahren als
  „ungültig“ statt „nicht prüfbar“ gemeldet, mehrere Zeitstempel abgelehnt und ein leerer mitgelieferter Inhalt hingenommen.
- Strenger als DSS: Daten hinter der Signatur im reservierten Platz, mehrere Unterzeichner in einer Struktur, SHA-1 und
  das Format `adbe.pkcs7.sha1` gelten als „nicht prüfbar“. Dasselbe gilt für DSA, SHA-3 und Plain-ECDSA (kommt bei deutschen
  Karten wie TeleSec vor), die .NET nicht unterstützt.
- **Noch offen:** Vergleich mit Acrobat, ein Test unter macOS.

## Zurückgestellt: Signieren

Grundlage wäre ETSI EN 319 142-1 V1.2.1, Stufe B-B, auf Wunsch mit Zeitstempel (B-T):

- `/SubFilter` ist `ETSI.CAdES.detached`; `/ByteRange` umfasst die ganze Datei außer `/Contents`.
- Der Zeitpunkt steht in `/M`; das CMS-Attribut *signing-time* und der Eintrag `/Cert` sind nicht erlaubt.
- Das Zertifikat wird über *signing-certificate-v2* mit abgesichert.

Ein Versuch mit dem Demo-PDF hat funktioniert, OpenSSL hat die RSA-Signaturen bestätigt. Signieren müsste immer der letzte
Schritt beim Speichern sein. **Gegenzeichnen** wäre der aufwendigste Teil: VelluraPDF schreibt Dateien bisher immer ganz neu,
eine zweite Signatur muss aber angehängt werden, und dafür fehlt ein Leser für Dateien mit mehreren Abschnitten.

Die eIDAS-Verordnung stellt nur die *qualifizierte* Signatur der handschriftlichen Unterschrift gleich. Texte dazu müsste vor
einer Veröffentlichung jemand mit juristischer Fachkenntnis prüfen.

## Bibliotheken

| Bibliothek | Lizenz | Bewertung |
|---|---|---|
| **System.Security.Cryptography.Pkcs** 11.0.1 | MIT | verwendet. Mehrere 9.0.x- und 10.0.x-Versionen sind auf NuGet mit einer schweren Lücke markiert, daher aktuell halten |
| BouncyCastle.Cryptography | MIT | Reserve für Brainpool unter macOS |
| Pkcs11Interop | Apache-2.0 | erst fürs Signieren mit Karten |
| iText, PDFsharp | laut NuGet AGPL | scheiden aus, unverträglich mit unserer MIT-Weitergabe |

## Quellen

- [ETSI EN 319 142-1 V1.2.1](https://www.etsi.org/deliver/etsi_en/319100_319199/31914201/01.02.01_60/en_31914201v010201p.pdf)
- [Microsoft: Cross-platform cryptography in .NET](https://learn.microsoft.com/en-us/dotnet/standard/security/cross-platform-cryptography)
- [pdf-insecurity.org: Angriffe auf PDF-Signaturen](https://www.pdf-insecurity.org/signature/signature.html), [Shadow Attacks (NDSS 2021)](https://www.ndss-symposium.org/wp-content/uploads/ndss2021_1B-4_24117_paper.pdf)
- [EU-Kommission: Umstellung der Vertrauenslisten auf TLv6](https://ec.europa.eu/digital-building-blocks/sites/display/DIGITAL/TLv6+is+coming%3A+Upgrade+now+to+avoid+signature+validation+failures)
- [eIDAS-Verordnung 910/2014, konsolidierte Fassung](https://eur-lex.europa.eu/eli/reg/2014/910/2024-10-18/deu/pdf) (hier nur nach Sekundärquellen zusammengefasst)
