![VelluraPDF – fast, modern PDF viewer & editor](docs/social-preview.png)

[![CI](https://github.com/Geisterwerk/VelluraPDF/actions/workflows/ci.yml/badge.svg)](https://github.com/Geisterwerk/VelluraPDF/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/Geisterwerk/VelluraPDF)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![Windows](https://img.shields.io/badge/Windows-x64-0078D4)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![Linux](https://img.shields.io/badge/Linux-x64-FCC624)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![macOS](https://img.shields.io/badge/macOS-x64%20%7C%20ARM64-555555)](https://github.com/Geisterwerk/VelluraPDF/releases/latest)
[![License: MIT](https://img.shields.io/github/license/Geisterwerk/VelluraPDF)](LICENSE)
[![.NET 10](https://img.shields.io/badge/.NET-10-512BD4)](https://dotnet.microsoft.com/)

**English** · [Deutsch](README.de.md)

A fast, modern PDF viewer and editor for the desktop. Everything runs locally – no cloud, no account, no watermarks.
The interface is available in English and German.

**[⬇ Download for Windows, Linux and macOS](https://github.com/Geisterwerk/VelluraPDF/releases/latest)** – ready to run, no .NET installation needed ([details](#installation)).

![VelluraPDF – light theme](docs/screenshot-light-en.png)

<details>
<summary>Dark theme</summary>

![VelluraPDF – dark theme](docs/screenshot-dark-en.png)
</details>

## Features

- **Read comfortably:** tabs, search across all open documents, bookmarks, book view and full-screen presentation
- **Annotate & fill in:** highlights, shapes, notes, form filling, handwritten signature and stamps
- **Organize pages:** merge, split, rotate, reorder and delete pages – or create PDFs from photos and scans
- **Powerful tools:** text recognition (OCR, Windows), compare two PDFs, real redaction, compression
- **Print** with preview, several pages per sheet and two-sided printing
- **Private:** everything runs locally – the only connection is an update check you can turn off
- **Cross-platform:** Windows, Linux and macOS, light and dark theme, English and German

<details>
<summary><b>All features in detail</b></summary>

### Viewing & navigation

- **Viewing & navigation:** smooth scrolling even with thousands of pages, zoom up to 1600% (Ctrl+mouse wheel anchored at the cursor, fit width, fit page; razor-sharp at high zoom thanks to tiled rendering), thumbnails, outline/bookmarks, full-text search with highlighting (optionally “Match case” and “Whole words only”) – optionally (“Search in all open tabs”) across all open documents, with results grouped by document; clicking a result in another document switches to its tab and jumps to the match
- **Tabs:** open several documents at once, each in its own tab with its own view and undo history; if a file is already open, VelluraPDF just switches to its tab. Close with the ✕, the middle mouse button or Ctrl+W; on exit you are asked about every modified document. Reorder tabs with the mouse (or Ctrl+Shift+PgUp/PgDn). On the next start the last open tabs come back in the same order, each at the spot you were reading – can be turned off in the settings; password-protected files are not reopened automatically
- **Bookmarks:** in the “Contents” tab, “Bookmark” (Ctrl+B) remembers the spot visible at the top; rename (F2), move, indent and outdent (Alt+arrow keys), delete (Del) or point a bookmark to a new spot – including the document’s existing bookmarks. They are saved as a normal PDF outline that Acrobat, Edge, Chrome, Firefox and other PDF apps show; deleted bookmarks do not linger invisibly in the file. “Create from headings” (magic-wand button) builds a complete outline automatically: headings are recognized by font size and bold type, each font becomes one level – smaller bold titles such as “Exercise 1.2:” included –, paragraphs set in bold or larger type, recurring headers, footers and page numbers are skipped; preview with page numbers, 1–4 levels, replace or append to existing bookmarks, undoable in one step. Not available for encrypted PDFs
- **Table of contents page** (button in the “Contents” tab): builds a page listing all chapters from the bookmarks (1–4 levels, main chapters in bold, dot leaders to the page number) – at the beginning or after a cover page, spread over several pages for long outlines. Every entry is a link and the page numbers include the new table of contents; undoable in one step
- **Summarize comments** (“Notes” tab or Comment menu): saves all annotations ordered by page – kind, author, date, the marked text and the comment – as a PDF or text file
- **File attachments** (paperclip tab, shown for PDFs with attachments; “Attach file …” in the Tools menu): list, open and save embedded files – such as the XML data of an e-invoice (ZUGFeRD/Factur-X) – attach files and remove them (undoable). Programs and scripts are never opened directly, only saved
- **Layers** (layers tab, shown for PDFs with layers – e.g. plans, maps or print templates): show and hide layers with a check box, grouped and indented as in the document; locked layers stay as they are. This only changes the view – printing and image export show what is visible, saving keeps the document’s original visibility and does not count as a change. Not available for encrypted PDFs
- **Book view:** two pages side by side – optionally with a separate cover page like a printed book (book button in the zoom bar); paging then moves a whole spread, “Fit page” shows the entire spread
- **Presentation:** F5 / Ctrl+L or the button next to search shows the document full screen on black, starting at the current page; arrow keys, space, PgUp/PgDn, mouse wheel or click to page, Home/End jump to start/end, Esc ends – the view then stays on the last page shown
- **Copy text:** with the select tool, drag over the text (the text cursor shows where text is), then Ctrl+C or right-click → “Copy”; Ctrl+A selects the text of the current page. Scanned pages contain only an image and no selectable text
- **Links:** links in the document can be clicked with the select tool – jumps to another spot in the document as well as web and email addresses, also ones that only appear as text (“https://…”, “www.…”). Hovering shows the target. Web addresses open in your browser, email addresses in your mail app; other kinds of links (other files, programs, scripts) are deliberately not followed. Dragging across a link still selects its text
- **Add links** (“Link” tool, key L): drag an area and link it to a page in the document or to a web or email address. While the tool is active, all links are shown as frames; clicking a link changes its target or removes it (existing links too). Undoable; the links are invisible and work in every PDF program
- **Back & forward:** after jumping via a link, bookmark, the notes list, the page number or first/last page, Alt+← (or the mouse’s back button, or ← in the navigation bar) returns to the spot you came from, Alt+→ goes forward again – like in a browser
- **Recent files:** list on the start screen and in the title bar; each file reopens at the page you last read

### Annotating & editing

- **Annotations:** highlight, underline and strike out text; rectangles, ellipses, lines and arrows (Shift snaps to 15° steps), freehand lines; notes (comments) and free text – select, move, recolor, delete, all with undo. 18 palette colors (bold, muted, highlighter tones) and “More colors…” with a free color picker and hex input; custom colors are kept under “Custom colors”. Rectangles and ellipses can be filled, opacity 25–100% – also afterwards for a selected annotation. Overview of all annotations in the “Notes” sidebar tab. Saved as standard PDF annotations, visible in any PDF app
- **Fill in forms:** use text fields, checkboxes, radio buttons, combo boxes and list boxes right in the document (Tab jumps to the next field, Ctrl+A/C/X/V and undo inside a field); fillable fields are subtly highlighted, values are saved normally
- **Create form fields** (“Form field” tool, key D): drag a frame and create a text field (single or multi-line), check box or dropdown list – with name, default value, options, required flag and font size. While the tool is active, all fields are shown as frames; clicking a field changes or removes it (fields of existing forms too). Undoable; the fields can then be filled in with any PDF program. Not available for encrypted PDFs
- **Signing:** draw your signature once with mouse, pen or finger (black or blue); it is stored locally only (encrypted on Windows, not in the roaming profile) and can then be placed with a click – at standard size or fitted into a frame you drag. Inserted as a freehand annotation: movable, deletable, undoable. This is a visible signature, not a digital (certificate-based) one
- **Check digital signatures:** if a PDF carries a certificate-based signature (PAdES or the common older format), a bar shows right after opening whether the document has been changed since it was signed and whose certificate was used; “Details” lists issuer, stated time, timestamp, reason and fingerprint. If something was added later, the signed version can be saved as a file of its own. You can mark certificates as trusted after comparing the fingerprint. Works offline on all platforms – revocation is not checked, and which issuers are known depends on your system. Saving an unchanged signed file under another name keeps the signature; saving changes removes it (after asking). Creating digital signatures is not supported
- **Stamps:** ready-made stamps such as “DRAFT”, “REVIEWED”, “APPROVED” or “CONFIDENTIAL” (stamp button in the toolbar), optionally with today’s date as a second line, or your own text. Place with a click or by dragging a frame; inserted as a real PDF stamp annotation that other PDF apps show too – movable, recolorable, text editable by double-click
- **Flatten annotations and forms** (Comment menu): annotations, notes and filled-in form fields become a fixed part of the pages – they look the same but can no longer be edited, moved or filled in, in other PDF apps either (e.g. before sending a signed or filled-in form). For all pages or just the current or selected ones; links are kept, fields that are gone are removed from the form. Undoable until you close the document. Not available for encrypted PDFs
- **Insert images & text:** place PNG, JPEG, BMP, GIF or WebP with a click at original size or into a dragged area; text in a standard font as permanent page content – upright even on rotated pages, with undo
- **Edit pages:** rotate, delete, reorder by drag and drop in the thumbnail bar, insert blank pages (before or after the current page, in the size of the neighboring page) – all with undo/redo
- **Crop pages** (Pages menu or thumbnail context menu): cut off margins in mm, drag the area in the preview, or let “Detect white margins” find the content – for the current, selected or all pages. The cut-off part is only hidden and stays in the file (use redaction to really remove content); “Remove crop” shows the full page again
- **Watermark, header and footer** (Edit menu, each with its own dialog): a watermark such as “DRAFT” – diagonal or horizontal, in three sizes, gray, red, blue or black, with adjustable opacity – or a header or footer in one of six positions, with the placeholders `{page}`, `{pages}`, `{date}` and `{file}` (e.g. “Page 3 of 12”), font size, distance from the edge and first page number. For the current selection or all pages, with a preview; written into the page content in one undoable step each. Uses the PDF standard font (Latin letters incl. umlauts and accents)

### Pages & files

- **Merge:** opening several PDFs at once or dropping them on the start page creates a new document (files dropped on an open document open in their own tabs); insert more PDFs at the end, at the beginning, after the current page or anywhere in the thumbnail bar by drag and drop (password-protected sources too); combine tabs that are already open via “Merge tabs …” in the Pages menu into a new document, or append them to the current one via Insert → “From open tabs …” – in any order, including the tabs’ unsaved changes
- **Split & extract:** selected pages as a new file, by ranges (`1-3, 5, 8-`), every N pages or each page separately – with a live preview of the resulting files
- **Export as image or text:** “Export as image or text…” in the Tools menu or the thumbnail bar saves pages as PNG (lossless) or JPEG at 96, 150 or 300 dpi – one file per page, annotations and filled-in form fields included – or the text of the chosen pages as one .txt file, or the embedded images (photos, graphics) at original resolution – JPEGs exactly as stored in the PDF, everything else as PNG; an image used on several pages is saved only once. Preview of the file names and pixel size; existing files are only replaced after asking
- **Pages from images:** opening images (JPEG, PNG, BMP, GIF, WebP) or dropping them on the start page creates a new PDF with one page per image – e.g. for scans and phone photos. With “Insert PDF or images” or by dragging into the thumbnail bar, images become new pages in an open document (one undo step). Each page is as large as possible within A4, portrait or landscape like the image, without margins. Photos are rotated upright based on the camera data (EXIF); JPEG files are taken over unchanged, so the PDF is barely larger than the photos
- **Compress PDF:** “Compress PDF…” in the Tools menu downsamples images to a target resolution (Small 100 dpi, Medium 150 dpi, High 220 dpi – measured at their actual size on the page), re-saves photos as JPEG, compresses uncompressed content and removes unused data. VelluraPDF shows the size before and after first; the result is always a new file (“Save as”) and opens in a new tab, the original stays unchanged. Graphics and screenshots with few colors stay lossless, transparency masks and special formats (e.g. CMYK) are left untouched. Not available for encrypted PDFs
- **Read aloud:** the speaker button at the top right, “Read aloud” in the View menu or Ctrl+Shift+Y reads from the current page to the end with the system’s speech output – the view follows along, words hyphenated at line ends are joined – or just the selected text (right-click → “Read aloud”). “Stop” in the status bar, clicking the button again or Ctrl+Shift+Y again stops. Windows uses the configured Windows voice, macOS `say`, Linux `spd-say` or `espeak-ng`; nothing is sent over the network
- **Custom page numbers:** “Page numbers …” in the Pages menu defines ranges with their own format – e.g. “i, ii, iii” for the preface, then “1, 2, 3”, or “Appendix A, B” (format, prefix, start number; preview in the dialog). The numbers appear in the page box (with the physical page in brackets), below the thumbnails, next to bookmarks and in the table of contents; you can also type them into the page box (“iv”). They are saved as standard page labels that other PDF applications show too, move along when pages are deleted or inserted, and are undoable
- **Batch processing:** “Batch processing …” in the Tools menu processes several PDFs in one go – text recognition, watermark, compression and password protection, alone or combined (in this order). The results go to the chosen folder with a name suffix (e.g. “ (processed)”); originals and existing files are never touched, password-protected PDFs are skipped. Progress and Cancel in the status bar, a summary with “Open folder” at the end
- **Pages per sheet & booklet:** “Pages per sheet…” in the Pages menu creates a new PDF with 2, 4, 6, 9 or 16 pages scaled down onto each sheet (A4, A3, Letter or the original size; the sheet is turned automatically so the pages appear as large as possible) – or a booklet: pages arranged so that the sheets, printed double-sided and folded in the middle, make a stapled booklet; blank pages are added at the end as needed. Order by rows or columns, margin and optional frames; preview of the first sheets. Pages are embedded as vector graphics, so text stays sharp and searchable; annotations and filled-in form fields are included. The result opens in a new tab, the original stays unchanged. Not available for encrypted PDFs
- **Protect with password** (Tools menu): AES-256 encryption (as in Acrobat) with a password to open and/or restrictions on printing, copying and editing with their own permissions password; the file is saved right away. For a protected document the protection can be changed or removed – if restrictions are set, only with the permissions password
- **Remove hidden data** (Tools menu): shows what the file contains without being visible on the pages – metadata (title, author, XMP, thumbnails), comments, file attachments and scripts/actions – and saves a cleaned copy without the chosen data; old revisions and orphaned objects are always dropped. The original stays unchanged
- **Document properties** (Tools menu or Ctrl+D): title, author, subject and keywords can be changed; also shows the creating program, PDF producer, creation and modification date, folder, file size, page count and size, PDF version and encryption. “Remove metadata…” deletes all of these details from the file – including hidden XMP metadata and program data from Office or Adobe apps – e.g. before passing a document on. Changes take effect when saving and can be undone until then; when editing, the document’s XMP metadata is dropped so other PDF apps don’t keep showing the old details. Encrypted PDFs: display only
- **Print:** custom print dialog with page preview – printer, pages, copies, portrait/landscape, color or black & white; under “More settings” paper size, pages per sheet (up to 16), scaling (default, fit to paper, percent) and two-sided printing. On Windows also the printer driver’s settings. The preview shows the sheet as it comes out of the printer. On Windows pages are sent to the printer as vectors, on Linux and macOS via CUPS (`lp`). Pages that don’t match the paper orientation are rotated, oversized ones scaled down to fit; filled-in form fields and annotations are printed too
- **Saving:** atomic via a temporary file; if writing fails, the original stays unchanged and your changes remain in the app. Encryption is preserved.
- **Robust:** damaged PDFs are repaired, password-protected documents opened via a dialog, clear error messages

### Tools

- **Text recognition (OCR, Windows):** “Recognize text (OCR)…” in the Tools menu makes text searchable that only exists as an image or graphics – scanned pages, text in images and text converted to outlines (e.g. from InDesign). All pages are read with the text recognition built into Windows 10/11 (offline, in the user account’s language); whatever is not already text is laid invisibly over the page – search, selection and copying work, the appearance stays the same, existing text is not duplicated. For long documents the recognition can be cancelled in the status bar. Undo with Ctrl+Z; the text is saved like any other text, so other PDF apps find it too. If the recognition language is missing, VelluraPDF explains where to add it in Windows. Not available on Linux and macOS
- **Compare two PDFs:** “Compare with another PDF…” in the Tools menu compares the open document with a second file: pages are matched by their text (inserted or deleted pages don’t shift the rest), then compared word by word – removed text in red on the left, new text in green on the right. Pages without text (scans) are compared as images. List of all page pairs; F3 / Shift+F3 jump to the next or previous change
- **Redaction:** “Redact” tool (X): drag areas, mark selected text via right-click, or mark a term (e.g. a name) throughout the document; “Apply redaction” removes the content underneath completely. The affected pages become images (300 dpi, their text is no longer selectable), annotations and form values on those pages are removed as well, and no old remnants stay in the file when saving. Tag structure (accessibility), XFA form data and thumbnails of the whole document are removed too, because they can contain the pages’ text a second time. Undoable until you save. Please check the result yourself before sharing – the file name, bookmarks, document properties, embedded files, and form field names and choice lists are not redacted. Document properties and hidden metadata can be removed with “Remove metadata…” in the document properties

### App

- **Menu bar:** the title bar shows View, Comment, Edit, Pages and Tools – a classic menu bar: while a menu is open, hovering opens the next one, arrow keys move between menus, and Alt+letter opens one directly (e.g. Alt+P for “Pages”). “View” gathers zoom, page layout, navigation and read aloud; the other menus hold all tools and features of its category, including shortcuts, stamps and saved signatures. The annotation tools are still in the vertical toolbar left of the document
- **Settings** (⋮ menu at the top right or Ctrl+,): theme (system, light or dark – remembered, also when using the light/dark button), zoom for newly opened documents (page width, whole page, 100%), sidebar tab on opening (“Contents” for PDFs with bookmarks, or always “Pages”), language (system, German or English – applies after a restart), reopen last tabs on startup, default PDF app (Windows), stamps with date. You can also clear the “Recent files” list and delete saved signatures. Changes apply immediately
- **Default PDF app (Windows):** “Set VelluraPDF as the default PDF app” on the start page registers VelluraPDF for your user account and opens the Windows settings where you select it (Windows doesn’t let apps do that themselves). Double-clicking a PDF then opens it as a new tab in the already running window
- **Update notice:** on startup VelluraPDF asks GitHub whether a newer version exists and shows it at the bottom right of the status bar; a click opens the release page in the browser. Nothing is downloaded or installed automatically and nothing but the version number is transferred. The ✕ hides the notice for that version. Can be turned off in the settings, which also offer “Check now”. This is the only internet connection VelluraPDF makes on its own
- **Modern:** Fluent design, light and dark theme (follows the system), custom title bar, drag and drop of files

</details>

## Privacy

- Documents are opened, edited and saved only on your computer – nothing is uploaded, there is no account and no telemetry. Text recognition (OCR) also runs offline.
- The only connection VelluraPDF makes on its own is the update check on startup, which asks GitHub for the latest version. It can be turned off in the settings. Web links in a document open in your browser only when you click them.
- Settings, recent files and saved signatures stay on your computer: in `%LOCALAPPDATA%\VelluraPDF` on Windows (signatures encrypted), `~/.config/VelluraPDF` on Linux and `~/Library/Application Support/VelluraPDF` on macOS.

Details: [Privacy policy](PRIVACY.md).

## Installation

Ready-made packages are available under [Releases](https://github.com/Geisterwerk/VelluraPDF/releases) – they run without installing .NET:

| System | Package | Notes |
|---|---|---|
| Windows 10/11 (x64) | `…-win-x64-setup.exe` or `…-win-x64.zip` | The installer needs no administrator rights; it optionally registers VelluraPDF as a PDF app and at the end can open the Windows settings to make it the default. Since it is not signed, SmartScreen warns on first launch (“More info” → “Run anyway”). If Smart App Control is turned on in Windows 11, VelluraPDF is blocked entirely; Windows offers no exceptions for individual apps there. |
| Linux (x64) | `…-linux-x64.tar.gz` | Extract, then run `./install.sh` (installs to `~/.local`, with a menu entry) or start `app/VelluraPDF` directly. |
| macOS (Apple Silicon / Intel) | `…-osx-arm64.zip` / `…-osx-x64.zip` | Drag `VelluraPDF.app` into “Applications”. Not notarized, so macOS blocks the first launch: allow it under System Settings → “Privacy & Security” → “Open Anyway”, or run `xattr -cr /Applications/VelluraPDF.app`. If macOS says the app is damaged (up to version 1.11.0), only the command helps. |

Checksums are in `SHA256SUMS.txt`.

## Code signing policy

The Windows packages are **not signed yet**. We are applying to the SignPath Foundation for free code signing for open source projects. If the application is accepted, this will apply:

> Free code signing provided by [SignPath.io](https://signpath.io), certificate by [SignPath Foundation](https://signpath.org).

- **Committers and reviewers:** [Geisterwerk](https://github.com/Geisterwerk). Pull requests from others are reviewed before they are merged.
- **Approvers:** [Geisterwerk](https://github.com/Geisterwerk). Every release is approved manually before it is signed.
- **Build:** only packages built from this repository by the public [release workflow](.github/workflows/release.yml) on GitHub are signed.
- **Privacy:** see the [privacy policy](PRIVACY.md).

## Running from source

Requirement: [.NET 10 SDK](https://dotnet.microsoft.com/download).

```powershell
git clone https://github.com/Geisterwerk/VelluraPDF.git
cd VelluraPDF
dotnet run --project src/VelluraPdf.App -- [file.pdf]
```

Options: `--dark` / `--light` force a theme, `--lang=en` / `--lang=de` force the interface language.

Build a self-contained app (example Windows x64):

```powershell
dotnet publish src/VelluraPdf.App -c Release -r win-x64 --self-contained -o publish/win-x64
```

Tests: `dotnet test` (engine, core and headless UI tests).

How to create a release and build the Windows installer is described in [CONTRIBUTING.md](CONTRIBUTING.md).

## Keyboard shortcuts

<details>
<summary>Show all keyboard shortcuts</summary>

On macOS use ⌘ instead of Ctrl; only switching tabs stays Ctrl+Tab.

| Action | Shortcut |
|---|---|
| Open / Save / Save as | Ctrl+O / Ctrl+S / Ctrl+Shift+S |
| New tab / Close tab | Ctrl+T / Ctrl+W (Ctrl+F4) |
| Next / previous tab | Ctrl+Tab / Ctrl+Shift+Tab |
| Move tab left / right | Ctrl+Shift+PgUp / Ctrl+Shift+PgDn |
| Print | Ctrl+P |
| Undo / Redo | Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z) |
| Next / previous page | Ctrl+PgDn / Ctrl+PgUp |
| Back to the previous spot / forward again (after links, bookmarks …) | Alt+← / Alt+→, mouse side buttons |
| First / last page | Ctrl+Home / Ctrl+End |
| Zoom in / Zoom out / 100% | Ctrl++ / Ctrl+− / Ctrl+0 |
| Fit width / fit page | Ctrl+1 / Ctrl+2 |
| Rotate page right / left | Ctrl+R / Ctrl+Shift+R |
| Delete pages | Del (in the thumbnail bar) |
| Extract pages / split PDF | Ctrl+E |
| Document properties | Ctrl+D |
| Append PDF at the end | Ctrl+Shift+I |
| Search / next / previous match | Ctrl+F / F3 / Shift+F3 |
| Copy selected text / select text of the page | Ctrl+C / Ctrl+A |
| Toggle sidebar | F9 |
| Start / stop reading aloud | Ctrl+Shift+Y |
| Full-screen presentation | F5 / Ctrl+L (Esc ends) |
| Tools: Select / Highlight / Underline / Strikeout | V / H / U / S |
| Tools: Rectangle / Ellipse / Freehand / Note / Free text | R / E / P / N / T |
| Tools: Insert image / text (permanent page content) | B / F |
| Tools: Link / Form field / Redact | L / D / X |
| PDF comparison: next / previous change | F3 / Shift+F3 |
| Delete annotation / leave tool or clear text selection | Del / Esc |
| Form field: next field / finish input | Tab / Esc |

</details>

## Architecture

Strict separation into Engine (PDFium), Core (session, undo/redo, background worker, render cache) and UI (Avalonia).
Details (in German): [ARCHITECTURE.md](ARCHITECTURE.md).

## Milestones

What has been added so far – what changed in each version is listed under [Releases](https://github.com/Geisterwerk/VelluraPDF/releases). Ideas and wishes are welcome as [issues](https://github.com/Geisterwerk/VelluraPDF/issues).

- [x] Merge and split PDFs
- [x] Annotations: highlight, shapes, comments, free text
- [x] Insert images and text
- [x] New pages from images (scans, phone photos)
- [x] Tiled rendering for very high zoom levels
- [x] Recent files (with “continue where you left off”)
- [x] Installer and releases (Windows installer, Linux package, macOS app) via GitHub Actions
- [x] Update to Avalonia 12
- [x] Fill in forms (AcroForm)
- [x] Printing
- [x] Multiple documents in tabs
- [x] Stamps (draft, reviewed + date …)
- [x] Settings dialog
- [x] Create and edit bookmarks
- [x] Compress PDF
- [x] Notice about new versions
- [x] Text recognition (OCR) for scanned pages (Windows)
- [x] English user interface
- [x] Clickable links with back/forward
- [x] Edit document properties and remove metadata
- [x] Insert blank pages, export pages as image or text
- [x] Crop pages
- [x] Watermark, header and footer with page numbers
- [x] Export embedded images
- [x] Create bookmarks from headings
- [x] Multiple pages per sheet and booklet
- [x] Password protection and removing hidden data
- [x] Create links and form fields
- [x] Table of contents page and comment summary
- [x] File attachments
- [x] Batch processing and merging open tabs
- [x] Custom page numbers
- [x] Read aloud
- [x] Menu bar with categories
- [x] Lines and arrows, search options (match case, whole words)
- [x] Flatten annotations and forms, show and hide layers
- [x] Check digital signatures

## Contributing

Bug reports, ideas and pull requests are welcome – in English or German. [CONTRIBUTING.md](CONTRIBUTING.md) explains how to build, test, add translations and create a release. The architecture documentation ([ARCHITECTURE.md](ARCHITECTURE.md)) is currently only available in German.

## License

[MIT](LICENSE). Third-party components and their licenses: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); the full license texts are in [licenses](licenses). All three are also included in every download.
