# Third-Party Notices

VelluraPDF itself is licensed under the MIT License (see `LICENSE`). It uses the following
third-party components, each under its own license. All of them are compatible with distributing
VelluraPDF under MIT. Binary releases must include this file (the build copies it, together with
`LICENSE`, next to the program).

| Component | Used for | License |
|---|---|---|
| [PDFium](https://pdfium.googlesource.com/pdfium/) | PDF rendering, text search, page editing, saving | BSD-3-Clause (parts Apache-2.0) |
| [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) (NuGet `bblanchon.PDFium.*`) | Prebuilt PDFium libraries | Apache-2.0 (package), PDFium licenses apply to the binaries |
| Libraries compiled into the PDFium binaries, among others [FreeType](https://freetype.org/), [libjpeg-turbo](https://libjpeg-turbo.org/), [OpenJPEG](https://www.openjpeg.org/), [Little CMS](https://www.littlecms.com/), [zlib](https://zlib.net/) | Fonts, image codecs, color management, compression | FreeType License (FTL), IJG/BSD-3-Clause/zlib, BSD-2-Clause, MIT, zlib – the complete list ships with the releases of pdfium-binaries |
| [.NET runtime](https://github.com/dotnet/runtime) (self-contained builds) | Runtime and base class library | MIT (plus the notices in its `THIRD-PARTY-NOTICES.TXT`) |
| [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) (incl. `Avalonia.Controls.ColorPicker`) | Cross-platform desktop UI, color picker | MIT |
| [SkiaSharp](https://github.com/mono/SkiaSharp) | Graphics for Avalonia, image compression | MIT |
| [Skia](https://skia.org/) (native, inside SkiaSharp) | 2D graphics library | BSD-3-Clause |
| [HarfBuzzSharp](https://github.com/mono/SkiaSharp) / [HarfBuzz](https://github.com/harfbuzz/harfbuzz) | Text shaping | MIT / "Old MIT" |
| [MicroCom.Runtime](https://github.com/kekekeks/MicroCom) | COM interop for Avalonia | MIT |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) (Linux) | D-Bus access for Avalonia | MIT |
| [Inter](https://github.com/rsms/inter) (via `Avalonia.Fonts.Inter`) | UI font | SIL Open Font License 1.1 |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM helpers | MIT |
| [Material.Icons.Avalonia](https://github.com/SKProCH/Material.Icons.Avalonia) | Icon control | MIT |
| [Material Design Icons](https://pictogrammers.com/library/mdi/) | Icon glyphs | Apache-2.0 |
| [xUnit.net](https://xunit.net/) (tests only) | Unit tests | Apache-2.0 |

The full license texts are available at the linked project pages and inside the respective NuGet packages.

Portions of this software are copyright © The FreeType Project (https://freetype.org). All rights reserved.

On Windows, text recognition (OCR) uses the recognizer built into Windows; it is part of the operating system
and not distributed with VelluraPDF.
