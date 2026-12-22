# Contributing to VelluraPDF

Thanks for your interest! Bug reports, ideas and pull requests are welcome – in English or German.

## Reporting bugs and ideas

Please use the [issue templates](https://github.com/Geisterwerk/VelluraPDF/issues/new/choose). For bugs, the version and
operating system (“About VelluraPDF…” copies both for you) and the steps to reproduce help the most. If a bug only happens with a certain
PDF, attaching it helps a lot – but please never attach confidential or personal documents.

## Development setup

Requirement: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/Geisterwerk/VelluraPDF.git
cd VelluraPDF
dotnet build VelluraPdf.sln -c Release
dotnet test VelluraPdf.sln --no-build -c Release
dotnet run --project src/VelluraPdf.App -- [file.pdf]
```

The tests cover the engine, the core and the UI (headless). CI runs the same build and tests on Windows and Linux for
every push and pull request.

The structure of the code – Engine (PDFium), Core (session, undo/redo, background worker, render cache) and UI
(Avalonia) – is described in [ARCHITECTURE.md](ARCHITECTURE.md) (currently in German only).

## Pull requests

- Keep a pull request focused on one change; for larger features, please open an issue first so we can talk about it.
- Make sure `dotnet test` passes.
- New interface texts need a German and an English version (see below).
- When updating PDFium, SkiaSharp or the .NET runtime, also update the license texts in [licenses](licenses) and
  [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Translations

All interface texts live in `Localization/Strings.resx` (German) and `Strings.en.resx` (English) in each project
(App, Core, Engine). A test checks that every German text has an English translation with the same placeholders.
See [ARCHITECTURE.md](ARCHITECTURE.md) for details.

## Creating a release (maintainers)

Push a tag `vX.Y.Z` – the workflow [release.yml](.github/workflows/release.yml) tests, builds for Windows, Linux and
macOS and creates the GitHub release with all packages.

To build the Windows installer locally, run `ISCC.exe /DAppVersion=X.Y.Z build\installer.iss`
([Inno Setup 6](https://jrsoftware.org/isinfo.php)) after a `dotnet publish … -o publish/win-x64`. The app icon is
generated with `python build/make-icon.py`.

## Screenshots

The screenshots in `docs/` show a demo document: a small hiking guide with invented places and drawn landscapes. Create it with
`python build/make-demo-pdf.py en` (`Mountain-Days.pdf`) or `python build/make-demo-pdf.py de` (`Bergzeit.pdf`);
the files are written to `artifacts/`, which is not under version control.
They are taken at a window size of 1280 × 920 (tall enough for the single-column toolbar) with the “Pages” sidebar
open on page 3.
