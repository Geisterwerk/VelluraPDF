# Privacy policy

**English** · [Deutsch](PRIVACY.de.md)

VelluraPDF works locally. There is no account, no telemetry and no advertising, and your documents are never uploaded.

## Connections to the internet

VelluraPDF makes one connection on its own: the **update check**. It runs on startup and when you start it yourself in
the settings.

- It asks `api.github.com` for the latest release of VelluraPDF.
- As with every web request, GitHub receives your IP address. The request also contains the program name and the
  installed version. It contains nothing about you or your documents.
- The project does not receive this data. GitHub processes it under the
  [GitHub Privacy Statement](https://docs.github.com/en/site-policy/privacy-policies/github-general-privacy-statement).
- The check is on by default. You can turn it off in the settings; VelluraPDF then makes no connection on its own.

Web and email links open in your browser or mail app only when you click them. File attachments open in the program
your system uses for them. The privacy policies of those programs and websites apply there.

## Data on your computer

VelluraPDF stores the following only on your computer:

- settings and your own colors
- paths of recently opened files with the last page read, and the tabs open when you last closed the program
- saved signatures (encrypted for your user account on Windows, readable only by your user account on Linux and macOS)
- certificates you chose to trust
- an error log, which can contain file names and paths; it is never sent automatically

| System | Folder |
|---|---|
| Windows | `%LOCALAPPDATA%\VelluraPDF` |
| Linux | `~/.config/VelluraPDF` |
| macOS | `~/Library/Application Support/VelluraPDF` |

Uninstalling the program does not remove this folder. You can delete it yourself at any time.

While you work, VelluraPDF may create temporary files, for example when saving or when you open a file attachment.

## Questions

Please open an [issue on GitHub](https://github.com/Geisterwerk/VelluraPDF/issues). Issues are public, so do not include
personal data or confidential documents.
