# Datenschutzerklärung

[English](PRIVACY.md) · **Deutsch**

VelluraPDF arbeitet lokal. Es gibt kein Konto, keine Telemetrie und keine Werbung, und Ihre Dokumente werden nie hochgeladen.

## Verbindungen ins Internet

VelluraPDF baut von sich aus nur eine Verbindung auf: die **Suche nach Updates**. Sie läuft beim Start und wenn Sie sie
in den Einstellungen selbst auslösen.

- Sie fragt bei `api.github.com` nach der neuesten Version von VelluraPDF.
- Wie bei jeder Webanfrage erhält GitHub dabei Ihre IP-Adresse. Die Anfrage enthält außerdem den Programmnamen und die
  installierte Version, aber keine Angaben zu Ihnen oder Ihren Dokumenten.
- Das Projekt erhält diese Daten nicht. GitHub verarbeitet sie nach der
  [Datenschutzerklärung von GitHub](https://docs.github.com/de/site-policy/privacy-policies/github-general-privacy-statement).
- Die Suche ist ab Werk eingeschaltet. Sie lässt sich in den Einstellungen abschalten; danach baut VelluraPDF von sich
  aus keine Verbindung mehr auf.

Web- und E-Mail-Links öffnen sich nur, wenn Sie sie anklicken, im Browser oder E-Mail-Programm. Dateianhänge öffnen sich
in dem Programm, das Ihr System dafür vorsieht. Dort gelten die Datenschutzbestimmungen dieser Programme und Webseiten.

## Daten auf Ihrem Rechner

VelluraPDF speichert Folgendes nur auf Ihrem Rechner:

- Einstellungen und eigene Farben
- Pfade zuletzt geöffneter Dateien mit der zuletzt gelesenen Seite und die beim letzten Beenden offenen Tabs
- gespeicherte Unterschriften (unter Windows für Ihr Benutzerkonto verschlüsselt, unter Linux und macOS nur für Ihr
  Benutzerkonto lesbar)
- Zertifikate, denen Sie vertrauen
- ein Fehlerprotokoll, das Dateinamen und Pfade enthalten kann; es wird nie automatisch versendet

| System | Ordner |
|---|---|
| Windows | `%LOCALAPPDATA%\VelluraPDF` |
| Linux | `~/.config/VelluraPDF` |
| macOS | `~/Library/Application Support/VelluraPDF` |

Beim Deinstallieren bleibt dieser Ordner erhalten. Sie können ihn jederzeit selbst löschen.

Während der Arbeit kann VelluraPDF temporäre Dateien anlegen, zum Beispiel beim Speichern oder beim Öffnen eines Dateianhangs.

## Fragen

Bitte ein [Issue auf GitHub](https://github.com/Geisterwerk/VelluraPDF/issues) anlegen. Issues sind öffentlich: Bitte keine
personenbezogenen Daten oder vertraulichen Dokumente angeben.
