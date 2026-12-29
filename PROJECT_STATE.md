# PROJECT_STATE

## Current state: Phase 4 Stage 1 (2026-12-27)
Reliability pass: completion boundary, on-disk job journal, abandoned temp cleanup, partial sheet PDFs on failure. Tests added, not run.
Correctness work: job-scoped output manifest, partial sheet PDFs on cancel, background photo scan, step validation. Tests added, not run.
Not compiled or tested. Next: Windows build and verification per docs/PHASE4_STAGE1_REPORT.md. Stage 2 not started. Sections below are history.

Version: 0.1.1 (checkpoint 1 + CI setup) - 2026-11-11

## Current state (Phase 1-3 closure)
Not compiled or tested. Next task: run the "Build and test" workflow and fix what it reports (BUILD_AND_VERIFICATION_GUIDE.md).
Architecture additions: Core/Cardholders has CardholderImport, CardholderArchive, ImportMappingStore, DesignFieldRename;
Core/Imaging has ExifOrientation; database schema v3 (card_fields.removed); CardImportWindow; closing and sign-out go through
MainViewModel.ConfirmLeaveAsync. Older sections below are history.

## Objective
Build a complete, independent, premium Windows desktop application that reproduces the legitimate user-facing
functionality of the owner's purchased IDXPRESS 2026 software, with original code, own database/config, secure
authentication, custom branding (name undecided; temporary codename "Meridian"), and a Windows installer.

## Ground rules (do not break)
- The uploaded `IDXPRESS_202026.zip` holds only compiled .NET Framework 4.6.2 WinForms binaries (IdXpress MySea Solutions.exe,
  MySeaSolutions.Core/.Windows/.Image/.Web/.ExcelDataReader, ExcelDataReader, Newtonsoft.Json, zxing, OleDb). No source exists.
- Never execute those binaries, decompile them to copy logic, copy their assets, or touch/bypass licence or authentication.
- Features come only from screenshots/descriptions the owner provides from their authorised running copy. Do not invent workflows.
- Record assumptions in this file. Ask the owner only when a decision genuinely blocks progress.

## Technology
C# 12, .NET 8, WPF, MVVM (CommunityToolkit.Mvvm 8.3.2), Microsoft.Extensions.Hosting DI, Serilog file logging,
SQLite (Microsoft.Data.Sqlite 8.0.10), ZXing.Net 0.16.9, ExcelDataReader 3.7.0 (read xls/xlsx/csv), ClosedXML 0.104.1 (write xlsx),
xUnit tests, Inno Setup 6 installer. Central versions are in each csproj (no central package management).

## Architecture
- `Meridian.Core` (net8.0, UI-free): `Models`, `Abstractions/Interfaces.cs` (all service/repository contracts), `Security` (PBKDF2 hasher, password policy),
  `Services/AuthService` (first-run admin, login, 5-failure/30 s lockout, audit), `Configuration` (AppPaths, JsonSettingsService),
  `Spreadsheet`, `Barcode` (ZXing, platform-neutral `RawImage` BGRA), `Imaging` (request model + `ImageMath`), `Web/ApiClient`
  (base URL + DPAPI token from settings, same-host only, GET retry, timeout).
- `Meridian.Data`: `SqliteDatabase` (connection factory, FK pragma), `DatabaseMigrator` (forward-only scripts, PRAGMA user_version; append new
  migrations, never edit old), repositories for users, datasets (+rows as JSON arrays), audit log.
  Schema v1: users, datasets, dataset_rows, audit_log.
- `Meridian.Desktop` (net8.0-windows): `App.xaml.cs` startup (logging, host, migrate, theme, login dialog, main window, global exception handlers),
  `Services` (navigation, theme, dialogs, DPAPI, WPF image service, DI registration), `ViewModels` (one per page, `ViewModelBase.RunSafeAsync`),
  `Views` (XAML) + `Views/Controls` (StatCard, StatusStrip), `Themes` (Light/Dark brush dictionaries swapped at MergedDictionaries[0],
  `Controls.xaml` styles, `ViewTemplates.xaml` VM->View mapping).
- Navigation: `INavigationService.NavigateTo<TViewModel>()` creates a transient VM, MainWindow's ContentControl shows the matching view via DataTemplate.
  To add a page: ViewModel + View (UserControl) + DataTemplate in ViewTemplates.xaml + DI registration + NavItem in MainViewModel.

## Environment / how work is verified
The owner works on Android + Termux with no Windows machine and no .NET SDK. All compilation and testing happens in GitHub Actions
(`.github/workflows/build-and-test.yml`, windows-latest, .NET 8); see `docs/CI_GUIDE.md`. The workflow summary and artifact
`build-logs-and-test-results` are the only accepted proof of "builds" / "tests pass". **New features are frozen until the first green run.**

## Current stage
Checkpoint 1: full foundation written. **Nothing has been compiled or run** (the authoring sandbox has no .NET SDK and no network).
Static checks done: XML well-formedness of all XAML/csproj, brace balance of all C# files, binding-name cross-check.
First job of the next session/owner: build on Windows, fix compile errors, run tests (see TEST_REPORT.md).

## Completed (written, unverified by compiler)
Solution + projects, DI, logging, settings, SQLite layer + migrations, local authentication (first-run admin, login, lockout, audit),
shell (sidebar, header, user area, light/dark/system theme), dashboard, spreadsheet import (xls/xlsx/csv) / export (xlsx/csv) with persisted datasets and
search, barcode/QR generation + decode-from-image-file, image tools (rotate/resize/grayscale/PNG-JPEG), generic web-service console, settings, about,
unit tests (~60), build/publish scripts, Inno Setup script.

## Partially done / not started
- Camera scanning (webcam barcode/QR): not started (needs a camera library; decide with owner).
- User management UI (add users/roles, change password): data model has roles; no UI yet.
- Rehash-on-login when iterations change: `NeedsRehash` exists, no repository update method yet.
- App icon/branding assets, final brand name: pending owner decision.
- Original-app workflows: **blocked on screenshots/descriptions** (see docs/SCREENSHOT_INTAKE.md).
- Installer never built; CI not set up.

## Known risks / suspected defects to check first
1. Unknown compile errors (XAML and C# never compiled).
2. ClosedXML: assigning a string starting with "=" via `cell.Value` is assumed to stay text (test `Xlsx_export_then_import_round_trips`).
3. ZXing API surface (`BarcodeReaderGeneric.Decode(LuminanceSource)`, `QrCodeEncodingOptions`, `PixelData.Pixels` as BGRA32) assumed from 0.16.9.
4. Custom ComboBox/TextBox templates and Segoe MDL2 glyph codes in `MainViewModel.NavItems` (E80F, E8FD, E8EC, E91B, E774, E713, E946) not visually checked.
5. Package versions in csproj files were chosen from memory; bump if restore fails.
6. Image processing runs synchronously on the UI thread (fine for normal photos).
7. Default scrollbars are not themed (bright in dark mode).

## Decisions
- Temporary identity "Meridian"; assembly name `Meridian`; data in `%LOCALAPPDATA%\Meridian`.
- Local accounts only (PBKDF2-SHA256, 210k iterations); first launch creates the Admin.
- Imported spreadsheets are stored as generic datasets (header + string rows as JSON) because the real data model is unknown.
- API token stored with Windows DPAPI (CurrentUser scope) inside settings.json.
- Installer technology: Inno Setup 6 over a self-contained win-x64 publish.

## Build instructions
See README.md. Tests: `dotnet test tests/Meridian.Tests` (Core/Data tests are cross-platform; the Desktop project is Windows-only).

## Exact next tasks
0. Owner pushes the repo to GitHub and runs the workflow. Fix every compile error / failing test from the CI summary, one CI run at a time,
   without adding features, until restore, build and tests are green. Record real results in TEST_REPORT.md.
1. On Windows: `scripts\build.ps1`; fix every compile error and failing test; update TEST_REPORT.md with real results.
2. Launch the app; walk through login/setup, each page, theme switch; fix visual/runtime defects; add screenshots to docs/ if useful.
3. Process owner screenshots per docs/SCREENSHOT_INTAKE.md; write one module spec per screen under docs/specs/ and implement progressively.
4. Add user management page and password change; add `IUserRepository.UpdatePasswordHashAsync` + rehash on login.
5. Decide brand name, create icon, set `ApplicationIcon`, update names, installer, About page.
6. Run `scripts\publish.ps1`, test the installer on a clean Windows VM.
