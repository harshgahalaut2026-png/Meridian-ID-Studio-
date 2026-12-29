# Part 1 audit

Scope: targeted reading of print, binding, photo matching, settings and release files, keyword scans and the
earlier ENGINEERING_REPORT.md. **Not a line-by-line audit.**

Architecture: Core (logic), Data (SQLite), Desktop (WPF, MVVM), Tests (Core and Data only).

Open findings
- License trial can be restored by setting the clock back (enforcement is off by default).
- Crash during a batch can repeat up to 25 cards on resume; earlier outputs are not re-checked.
- Extracted image cache is matched by name and length, not content.
- Sheet PDF renders up to 150 megapixels per sheet on the UI thread.
- Large files to split when next changed: DesignerViewModel, DesignCanvas, CardDataViewModel.

Not reviewed this phase: authentication flow, archive reading, dependency injection, navigation, unused code and packages.

## Second pass
Read: AuthService, PasswordPolicy, LoginViewModel, MainViewModel, DashboardViewModel, startup code.
UserRepository was only searched.
- Lockout never escalated: fixed. It is still held in memory, so restarting the app resets it.
- No password change or recovery, and no idle timeout. Open.
- One account can exist (first administrator), so there are no per-role permissions to enforce.
- Sign-in protects the app's screens only; it does not encrypt the database or project files.
- Packages ExcelDataReader, ClosedXML, ZXing, Sqlite, Serilog, Toolkit, Hosting, Http and ProtectedData
  have references in source; none removed. DI registrations and dead code were not reviewed.

## Whole-tree static checks (text search, not a compiler)
- References: Core has none; Data uses Core; Desktop and Tests use Core and Data. No System.Windows usings in Core/Data.
- DI: no missing direct registration found in matched constructors (IServiceProvider is built in). Factory
  registrations, multiple constructors and lifetimes were not checked.
- XAML: event handlers found in code-behind; bound commands exist (Designer "Add" commands are assigned by hand).
- No type without a second mention, apart from three DI extension classes used through their methods.
  This does not find unused methods.
- No TODO or NotImplementedException. Empty catches found are cancellation or temp-file cleanup.
- Packages: those listed in the second pass have references; no package removed.
- No new defect confirmed by these checks.

## Test coverage gaps
Desktop has no tests (the test project references Core and Data only). Core/Data classes not named in any test
include AtomicFileSet, ProjectMigrator, HttpLicenseServer, TableBuilder and CardImageFormats; some may be
covered indirectly.
