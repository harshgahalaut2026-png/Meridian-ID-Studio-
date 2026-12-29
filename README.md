# Meridian (temporary identity)

Independent Windows desktop application (C#, .NET 8, WPF, SQLite, MVVM). Original code; no third-party source or assets.
Phase 2 is not yet verified: see docs/PHASE_2_VERIFICATION_GUIDE.md.
Final brand name is undecided. Read `PROJECT_STATE.md` first.

## Build on Windows
1. Install the .NET 8 SDK (https://dotnet.microsoft.com/download/dotnet/8.0).
2. From this folder: `powershell -ExecutionPolicy Bypass -File scripts\build.ps1`
   (or `dotnet restore`, `dotnet build Meridian.sln -c Release`, `dotnet test`).
3. Run: `dotnet run --project src\Meridian.Desktop`. The app opens straight to the Dashboard (no login).
4. Installer: install Inno Setup 6, then `powershell -File scripts\publish.ps1` -> `artifacts\Meridian-Setup-0.1.0.exe`.

User data lives in `%LOCALAPPDATA%\Meridian` (database, settings, logs).

## Build without a Windows PC (GitHub Actions)
`.github/workflows/build-and-test.yml` restores, builds and tests on a GitHub-hosted Windows runner and uploads logs/test results.
Step-by-step instructions for Android + Termux: `docs/CI_GUIDE.md`.

## Layout
- `src/Meridian.Core` - models, interfaces, auth, spreadsheet, barcode/QR, image math, API client (no UI, cross-platform).
- `src/Meridian.Data` - SQLite access, migrations, repositories.
- `src/Meridian.Desktop` - WPF app: shell, themes, views, view models, Windows-only services.
- `tests/Meridian.Tests` - xUnit tests for Core and Data.

## Individual cardholders
Open **Cardholders**, add the standard fields or your own, and bind designer objects to them by field name (design or apply a
template in **Card designer** first). Records and photo copies are stored on this computer, in `%LOCALAPPDATA%\Meridian`
(`meridian.db` and `photos\`), not inside `.meridian` project files. Back up both together.

## Credits

Created by **Harsh Gahalaut**.
