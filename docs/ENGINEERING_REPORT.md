# Meridian ID Studio - engineering report

## Verification status
**Nothing in this change set has been compiled or run.** The work environment had no .NET SDK, no Windows and no package network.

### Baseline
| Item | Result |
|---|---|
| Commit named by the evidence | 222b9a0923160e797c8762b0c3fdada37aa50933 (commit file, CI metadata and CI log agree) |
| Source ZIP is that commit | **Not provable**: the ZIP has no .git data or commit comment. Consistent with it (the one xUnit warning is at the logged file and line) |
| CI result | "Core and data tests (no WPF)": success, 511 of 511 tests passed, 0 errors, 1 warning |
| WPF application | **Not compiled by that run.** No evidence that it builds, publishes or starts |
| Latest main | Unknown. This baseline may be older |

### Patch ZIP (v0.1.7.1): not applied
It targets 0.1.7, while the source is 1.2.0. Applying it would replace `CardDataViewModel.cs` with an older one (losing JPEG/SVG/PDF
export, printing, licensing checks and saved output settings) and truncate the changelog. Its actual fixes (the `Meridian.Core.Models`
using and the two global usings) are already in the source.

### Commands to run on Windows
```powershell
dotnet restore Meridian.sln
dotnet build Meridian.sln -c Debug
dotnet build Meridian.sln -c Release
dotnet test tests/Meridian.Tests/Meridian.Tests.csproj -c Release
dotnet publish src/Meridian.Desktop/Meridian.Desktop.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish
dotnet format Meridian.sln --verify-no-changes
```
Or push to a branch and run the **Build and test** workflow (it builds the WPF project; "Core and data tests" does not).

Manual checks, since there are no UI tests: open a project; place a large photo; "Check all records"; generate front and back twice with
overwrite on; print preview; save sheets as PDF.

## Architecture
- `Meridian.Core` (net8.0): design model and editor, projects (.meridian ZIP), records/binding, rendering sinks, PDF, SVG, sheet layout,
  image reconstruction, licensing, auth, spreadsheet import.
- `Meridian.Data` (net8.0): SQLite migrations and repositories.
- `Meridian.Desktop` (net8.0-windows, WPF, MVVM): views, view models, WPF renderers.
- `Meridian.Tests` (xUnit): Core and Data only.

## Findings
### Fixed here
| Finding | Severity | Test added |
|---|---|---|
| Failed back-side export deleted the already overwritten front | data loss | yes |
| Resume journal ignored output settings | missing output | yes |
| Combined PDF + resume lost or omitted pages | data loss | partly (`SupportsResume`) |
| Unbounded PBKDF2 iterations / key length from the database | hang | yes |
| First-admin check and insert were separate | race | yes |
| Parallel logins could pass the lockout check | low | no |
| CSV and spreadsheet import without size, column or cell limits | memory | yes |
| Generated duplicate header could hide a column | wrong data on cards | yes |
| Non-UTF-8 CSV garbled accented letters | wrong data on cards | yes |
| No aggregate limit on embedded project images | memory / disk | yes |
| Images decoded without a pixel limit | memory | Core rule only; WPF loading untested |

### Open
- License: setting the clock back to the trial start restores the full 30 days (an existing test expects this). Enforcement is off by default;
  a local check is bypassable by design (see LICENSING.md).
- A crash can repeat up to 25 cards on resume (journal flush interval). Resume does not check that earlier files still exist or that
  photo contents are unchanged.
- Extracted image cache is reused when name and length match; content is not re-hashed.
- Symbolic links inside the chosen image folder are followed.
- Sheet PDF rendering still allows 150 megapixels per sheet (about 600 MB of pixels) and renders on the UI thread.
- `windows-release.yml` hard-codes version 0.1.3 although the product is 1.2.0.

## Features
"Present" means the code exists and, for Core logic, is covered by the baseline tests. UI behaviour is unverified throughout.

| Area | State |
|---|---|
| Projects: create, save, reopen, autosave, templates, front/back, physical units | present |
| Import an existing card image as a starting point | present (offline geometry; text recognition needs the optional cloud mode) |
| XLSX/XLS/CSV import, sheet choice, grid, mapping | present; header-row selection and pre-accept preview **missing** |
| Designer: text, image, shape, barcode/QR, rotate, align, distribute, duplicate | present |
| Record preview, export (PNG/JPEG/SVG/PDF), print, sheet layout | present |
| Record filtering and hand-picked selection | **missing** (range only) |
| Dashboard with recent projects, job history | **incomplete / missing** |

| Advanced capability | Maturity | Changed here | Remaining |
|---|---|---|---|
| 1 Layers | grouping, locking, visibility, ordering, canvas multi-select present | - | multi-select in the layer list not confirmed |
| 2 Undo/redo | present with shortcuts | - | - |
| 3 Smart mapping | auto-match by name, manual correction | - | confidence indicator, fuzzy match |
| 4 Formula / combined fields | {{First}} {{Last}} combining | safe filters | conditions, arithmetic |
| 5 Photo matching | by file name in a column | case/separator/extension variations, ambiguity | match patterns, visual review, manual reassignment |
| 6 Validation and filtering | per-record problems, skip invalid | Check all records | filtering, user rules |
| 7 Front/back calibration | duplex flip modes | - | **offsets and calibration missing** |
| 8 Print layout | margins, spacing, bleed, crop/registration marks, pagination | - | - |
| 9 Batch queue and resume | single run with journal | resume correctness | queue, restart recovery screen |
| 10 Quality control | missing values/photos, invalid codes | ambiguous photos, repeated names | text overflow, low-resolution, output conflicts |
| 11 OCR analysis | region detection with review list | - | offline OCR not included |
| 12 Smart alignment | rulers, grid, snapping | - | user-placed guides not confirmed |

## UI
No redesign was done. Only one button and the window title changed. A redesign needs a Windows machine to build and look at.

## Recommended next steps
1. Run the full Windows build and fix anything it reports.
2. Photo review screen with manual reassignment (store choices in the project).
3. Front/back offset calibration.
4. Header-row selection and import preview.
5. Record filtering and selection.
6. UI redesign, one page at a time.
