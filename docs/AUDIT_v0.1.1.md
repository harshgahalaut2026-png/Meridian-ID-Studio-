# Meridian audit - Milestone 1 (baseline v0.1.1)

Basis: the v0.1.1 source I produced (the last verified CI run reported 54 passing tests, which matches the 54 test cases in that source).
I could not read the GitHub repository from my environment (fetch was rate-limited), so anything you changed in the repo after v0.1.1 is not reflected here.
"Works" means: compiled and unit-tested on the Windows runner. The WPF screens have never been run or UI-tested by me; treat their behaviour as unverified.

## What already works (CI-verified: build + 54 unit tests, Core/Data only)
- Solution layout Core / Data / Desktop / Tests, DI, Serilog logging, JSON settings, SQLite migrations, repositories (users, datasets, audit).
- Local authentication logic: first-run admin, PBKDF2 hashing, lockout (tested in AuthService tests).
- Spreadsheet import (.xlsx/.xls via ExcelDataReader, .csv via own parser: leading zeros kept) and export (.xlsx/.csv); datasets stored in SQLite.
- Barcode/QR generation and decoding (ZXing): QR, Code128, Code39, EAN-13, EAN-8, UPC-A, ITF, DataMatrix, PDF417, Aztec.
- Image math, API client (host-restricted, retry), settings round trip.

## Exists but unverified at runtime (compiled only)
- All WPF views/view models: login, shell, dashboard, data browser, barcode page, image page, web console, settings, about, themes.
- Windows-only services: DPAPI token protection, WPF image processing, file dialogs, theme switching.
- Installer script and publish script (never run by me).

## Partially implemented
- Spreadsheet import reads only the first worksheet (no sheet selection, no column mapping, no validation report).
- Datasets are generic string tables with no link to card fields.
- Barcode set lacks UPC-E and Codabar; no quiet-zone/size handling in physical units.
- Users: one admin only; no change-password, no user management UI; `NeedsRehash` is never acted on.
- Image tools are stand-alone; not usable inside a card design.

## Missing (none of this exists yet)
Card designer (canvas, elements, properties, snapping, undo - **engine now added in this patch, UI not yet**), front/back editing UI, native project format,
recent projects/autosave/recovery, column mapping, record preview, bulk generation, page layout, printing, PDF export, backup/restore, UI automation tests,
versioned release workflow (publish + release artifact), application icon, final installer.

## Needs fixing / decisions
1. Confirm the current repo state (see "Next" below) so my UI patches match your CI fixes.
2. CI workflow: add self-contained publish + artifact upload + version stamping (Milestone 9, earlier if you want nightly builds).
3. Decide PDF library (proposal: PDFsharp, MIT licence) before Milestone 6; decide project container format (proposal below).
4. Spreadsheet importer must be extended with worksheet listing before Milestone 4.

## Proposed native project format (to be implemented in Milestone 3)
`*.meridian` = ZIP container: `project.json` (formatVersion, card size mm, front/back elements with `kind` discriminator, mapping, settings),
`assets/` (embedded or linked images), optional `data.json` metadata. Versioned with explicit migration functions; unknown versions are rejected with a clear message.

## Recommended order
1. (done in this patch) Design model + editing engine in Core with tests.
2. Designer UI in Desktop: canvas renderer, selection/move/resize/rotate handles, properties panel, toolbar, shortcuts, zoom, grid/rulers/guides.
3. Native project save/load + recent projects + autosave.
4. Worksheet selection, column mapping, field binding, validation.
5. Barcode/QR elements rendered from bindings; bulk generation.
6. Page layout math, preview, printing, PDF.
