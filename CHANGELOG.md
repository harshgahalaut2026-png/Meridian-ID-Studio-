# CHANGELOG

## Unreleased - Phase 4 Stage 1 (not compiled or tested)
Reliability pass: completion boundary, on-disk job journal, abandoned temp cleanup, partial sheet PDFs on failure. Tests added, not run.
Correctness work: job-scoped output manifest, partial sheet PDFs on cancel, background photo scan, step validation. Tests added, not run.
12-step bulk workflow, photo matching with thumbnails and subfolders, results screen, double-counted failures fixed, cancelled combined PDF marked incomplete, shared tab style. See docs/PHASE4_STAGE1_REPORT.md.

## Unreleased - Phase 1-3 closure (not compiled or tested)
Spreadsheet import into cardholders with photo matching; cardholder backup/restore; field rename and reorder; EXIF rotation;
unsaved-change handling on close and sign out; stricter quality check; database v3. See FINAL_PHASE_1_TO_3_AUDIT.md.

## Unreleased - Phase 3: individual cardholders (not compiled or tested)
- New Cardholders page: configurable fields, create/edit/duplicate/delete, validation, photo zoom and position, preview,
  quality checks, PNG/PDF export and printing of one card.
- Designer: fallback text, "keep image when field is empty", cardholder fields offered for binding.
- Database schema v2 (cardholder fields and records).
See PHASE_3_COMPLETION_REPORT.md.

## Unreleased - Phase 2 completion (not compiled or tested)
Designer audit fixes, shared text drawing, better letter spacing and SVG output, resize snapping, new tests.
See docs/PHASE_2_FINAL_AUDIT.md.

## Unreleased - hardening and workflow fixes (written without a compiler; NOT built or tested yet)
- Export: front/back are replaced together or not at all; overwriting can no longer destroy an earlier good front when the back fails.
- Resume: the journal now depends on output folder, format, resolution, sides, quality and file names. A combined PDF is never resumed
  (earlier versions could mark cards done that were in no PDF, or replace the earlier PDF with only the remaining pages).
  Journals written by earlier builds are ignored.
- A cancelled combined PDF no longer replaces an existing complete one; it is saved as "... (incomplete).pdf".
- Sign-in: bounded password-hash parameters; atomic creation of the first administrator; login attempts are serialised.
- Import: limits on file size, unpacked XLSX size, rows, columns and cells; duplicate headers can no longer collide; non-UTF-8 CSV is
  read as Windows-1252.
- Projects: 500 MB limit for all embedded images, on save and open.
- Images: size checked from the header before decoding (100 megapixel limit); very large photos are decoded smaller.
- Photos: a single file differing only by case, separators or a missing extension is matched; several matches are reported, never guessed.
- Fields: {{Name|upper}}, lower, title, trim, default:x, date:format, number:format, pad:n.
- Card data page: "Check all records" button. Window title is now "Meridian ID Studio".

## 1.2.0 - AI image-to-editable design, first stage (written WITHOUT a compiler; unverified until CI is green)
- New page **Image to design**: import PNG/JPEG/BMP/TIFF, find background, rectangles, outlines, ellipses, lines, photos, logos, QR/barcodes, and rebuild them as separate editable objects in a normal Meridian design. Report, review list, original/reconstruction comparison with overlay, measured pixel similarity.
- Processing modes: Offline, Cloud (optional, OpenAI-compatible vision endpoint, consent before every upload, key in DPAPI storage, timeout/retry/cancel/size limits) and Automatic (local first, never silent upload).
- Offline text recognition is NOT included yet (placeholder reports "not installed"); text is read only via Cloud AI in this stage.
- Designs: optional per-object `source` provenance (method, confidence, source region, needs-review). Older projects and templates load unchanged.
- Settings: `AiMode`, `CloudAi`. Version 1.2.0.

## 1.0.0 - functionally complete release (written WITHOUT a compiler or .NET SDK; unverified until CI is green)
- Export: PNG, JPEG (quality), SVG (vector, 1 unit = 1 mm), multi-page PDF (front/back, physical MediaBox), 150/300/600 dpi, transparent PNG/SVG background,
  custom file names, batch export via `ExportCardSink` (atomic `.part` writes, progress/cancel, warnings in the report).
- Printing: new Print / sheets window - printer, paper (A3-Tabloid, custom), orientation, margins, spacing, bleed, scale, auto/manual grid, crop and registration marks,
  front/back and duplex, record range, preview with paging, print via PrintDialog, or save the sheets as PDF.
- Designer: opacity, rich text (`<b> <i> <u> <color=#..> <size=NN>`), card size in mm / in / px, rulers, reusable templates, barcode foreground/background colours with contrast check.
- Barcodes: UPC-E added; coloured barcodes; scan warnings.
- Project: optional `output` entry (format, dpi, sides, sheet settings). Old projects load unchanged.
- Licensing architecture: 30-day trial, RSA-signed token verified with a public key, activation server interface; NOT enforced by default. See docs/LICENSING.md.
- Settings: export format/dpi/quality, last folder, sheet settings, licence server URL, first-run flag.
- New tests: PDF/PNG/export sink, SVG, sheet planner, barcode round-trip, rich text, licensing, project output, length units, templates (none executed in the authoring sandbox).

## 0.1.7.1 - CI compile fix (not compiled here; unverified until CI is green)
- `CardDataViewModel.cs`: added `using Meridian.Core.Models;` so `TabularData` (the existing Core type returned by `DataSourceLoader` / held by `CardDataSession`) resolves.
- `Meridian.Desktop.csproj`: restored the `System.IO` and `System.Net.Http` global usings that the WPF SDK removes (fixes `Path` in `App.xaml.cs` and `HttpMethod` in `WebServicesViewModel.cs`, and any other file using them).
- New `DesktopSourceHygieneTests` (Core test project) guard against these errors returning.

## 0.1.7 - data-to-card workflow (written without a compiler; unverified until CI is green)
- New page **Card data**: choose XLSX/XLS/CSV, pick a worksheet, refresh or replace the data, records in a grid, field mapping, record preview
  (previous/next/go to), PNG export of one card, bulk generation with range, progress, cancel and a success/failure/skipped report.
- Core: `DataSourceLoader` (friendly errors), `MappingPlanner` (auto-match, manual, stale/missing detection, placeholder checks),
  `RecordPreviewBuilder` (real values + missing/empty/invalid state per field), `CardDataSession` (spreadsheet state tied to the open project),
  `OutputNamer` (safe, unique file names), `PngCardSink` (`ICardSink` writing PNG files, all-or-nothing per card), `CardRenderMath`.
- Renderer: `WpfCardRenderer` draws the design from its millimetre model at a chosen dpi (150/300/600) into a PNG (true DPI metadata). Not a screenshot.
  Export is strict: a missing image or unencodable barcode fails that card instead of printing an error marker.
- Designer: bind text / barcode / QR / image objects to a data field, insert `{{Field}}` from a drop-down, "Show record" preview with previous/next.
  The design is never modified by previewing.
- Projects: the project now stores the data-file reference (absolute and relative path), sheet, image folder and manual mappings in an optional
  `dataSource` entry. Old projects load unchanged (format version stays 1). Missing data files do not block opening and are not forgotten on save.
- `IDialogService.PickFolder` added. ~80 new test cases (Core only).
- Not done: PDF export, printing, back/front duplex layouts, storing output settings in the project, using stored (SQLite) datasets as card data.

## 0.1.1 - CI setup (2026-11-11)
- Added GitHub Actions workflow `.github/workflows/build-and-test.yml` (windows-latest, .NET 8): restore, Release build, unit tests,
  result summary (`scripts/ci-summary.ps1`), upload of binlogs, text logs and TRX results as artifact `build-logs-and-test-results`.
- Added `docs/CI_GUIDE.md` (Android/Termux instructions), `scripts/termux-fetch-results.sh`, `.gitattributes`.
- Static-review fixes made WITHOUT a compiler (all still unverified until the runner is green):
  - CSV import now uses an own parser (`CsvParser`: delimiter detection, quotes, embedded newlines, BOM) so values such as "007" stay exact;
    ExcelDataReader is used only for .xls/.xlsx. Whole-number Excel doubles are formatted without exponent.
  - Barcode generation enforces scanner-friendly quiet zones (QR >= 4 modules, other codes >= 10); default margin is 4.
  - `ApiClient` tolerates duplicate response header names; `AuthService` tuple typing made explicit.
  - Tests: corrected expected header-dedupe casing ("name (2)"), added CSV parser/leading-zero/semicolon/BOM tests, TempDir cleanup also tolerates access errors.
- No new features were added.

## 0.1.0 - checkpoint 1 (2026-11-11)
- Inspected IDXPRESS_202026.zip statically (listing, config, file types): compiled .NET Framework 4.6.2 WinForms app, no source. Nothing executed or decompiled.
- Created solution `Meridian` with projects Core, Data, Desktop (WPF) and Tests.
- Added DI/hosting, Serilog logging, JSON settings, SQLite migrations and repositories.
- Added local authentication with first-run setup, PBKDF2 hashing, lockout and audit log.
- Added shell UI: sidebar, header/user area, dashboard cards, themes (light/dark/system), settings, about.
- Added modules: spreadsheet import/export, dataset browser with search, barcode/QR generate and scan-from-file, image editing, web-service console.
- Added ~60 xUnit tests, build/publish scripts, Inno Setup installer script.
- Added handoff documents.
