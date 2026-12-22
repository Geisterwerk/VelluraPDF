# Third-Party Notices

VelluraPDF itself is licensed under the MIT License (see `LICENSE`). It uses the following
third-party components, each under its own license. The complete license texts and copyright
notices are in the `licenses` folder next to this file. Binary releases must include this file,
`LICENSE` and the `licenses` folder (the build copies all three next to the program).

| Component | Used for | License | Full text in `licenses/` |
|---|---|---|---|
| [PDFium](https://pdfium.googlesource.com/pdfium/) | PDF rendering, text search, page editing, saving | BSD-3-Clause, parts Apache-2.0 | `pdfium/pdfium.txt` |
| Libraries compiled into the PDFium binaries: Abseil, Anti-Grain Geometry 2.3, Dragonbox, fast_float, FreeType, HarfBuzz, Highway, ICU, Little CMS, libjpeg-turbo, OpenJPEG, libpng, LLVM libc, simdutf, zlib | Fonts, image codecs, color management, compression, text handling | Apache-2.0, AGG, Apache-2.0 with LLVM exception / Boost, MIT, FreeType License, Old MIT, Apache-2.0, Unicode License V3, MIT, IJG / BSD-3-Clause / zlib, BSD-2-Clause, PNG Reference Library License v2, Apache-2.0 with LLVM exception, MIT, zlib | `pdfium/*` (one file per library, as shipped with pdfium-binaries) |
| [pdfium-binaries](https://github.com/bblanchon/pdfium-binaries) (NuGet `bblanchon.PDFium.*`) | Prebuilt PDFium libraries | MIT (repository; the NuGet metadata states Apache-2.0) | `pdfium-binaries.txt`, `Apache-2.0.txt` |
| [.NET runtime](https://github.com/dotnet/runtime) (self-contained builds) | Runtime and base class library | MIT, plus third-party notices | `dotnet.txt`, `dotnet-THIRD-PARTY-NOTICES.txt` |
| [System.Security.Cryptography.Pkcs](https://www.nuget.org/packages/System.Security.Cryptography.Pkcs) and [System.Formats.Asn1](https://www.nuget.org/packages/System.Formats.Asn1) (part of the .NET project) | Checking digital signatures | MIT, plus third-party notices | `dotnet.txt`, `dotnet-pkcs-THIRD-PARTY-NOTICES.txt` |
| [Avalonia UI](https://github.com/AvaloniaUI/Avalonia) (incl. `Avalonia.Controls.ColorPicker`, `Avalonia.Fonts.Inter`) | Cross-platform desktop UI, color picker | MIT | `avalonia.md` |
| [SkiaSharp](https://github.com/mono/SkiaSharp) and [HarfBuzzSharp](https://github.com/mono/SkiaSharp) | Graphics and text shaping for Avalonia, image compression | MIT | `skiasharp-harfbuzzsharp.txt` |
| Native SkiaSharp/HarfBuzzSharp libraries: [Skia](https://skia.org/) and the libraries listed in its notices (among others HarfBuzz, libpng, libjpeg-turbo, libwebp, expat, FreeType, zlib, Adobe DNG SDK, piex) | Rendering, image codecs | BSD-3-Clause and others, see file | `skiasharp-native-THIRD-PARTY-NOTICES.txt` |
| [MicroCom.Runtime](https://github.com/kekekeks/MicroCom) | COM interop for Avalonia | MIT | `microcom.txt` |
| [Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus) (Linux) | D-Bus access for Avalonia | MIT | `tmds-dbus.txt` |
| [Inter](https://github.com/rsms/inter) (embedded in `Avalonia.Fonts.Inter`) | UI font | SIL Open Font License 1.1 | `inter-OFL.txt` |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MVVM helpers | MIT, plus third-party notices | `communitytoolkit-mvvm.md`, `communitytoolkit-mvvm-THIRD-PARTY-NOTICES.txt` |
| [Material.Icons](https://github.com/SKProCH/Material.Icons) and [Material.Icons.Avalonia](https://github.com/AvaloniaUtils/Material.Icons.Avalonia) | Icon control | MIT | `material-icons.txt`, `material-icons-avalonia.txt` |
| [Material Design Icons](https://pictogrammers.com/library/mdi/) | Icon glyphs | Pictogrammers Free License (icons Apache-2.0) | `material-design-icons.txt`, `Apache-2.0.txt` |
| [xUnit.net](https://xunit.net/) (tests only, not distributed) | Unit tests | Apache-2.0 | – |

## Required acknowledgments

This software is based in part on the work of the Independent JPEG Group.

Portions of this software are copyright © The FreeType Project (https://freetype.org). All rights reserved.

This product includes DNG technology under license by Adobe Systems Incorporated.

## Notes

The notices of the native SkiaSharp libraries also list libmicrohttpd (LGPL-2.1 / eCos). A check of the
shipped `libSkiaSharp` libraries (Windows, Linux, macOS, version 3.119.4) found no libmicrohttpd code in them.

On Windows, text recognition (OCR) uses the recognizer built into Windows; it is part of the operating system
and not distributed with VelluraPDF.
