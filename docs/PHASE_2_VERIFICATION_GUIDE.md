# Phase 2 verification guide

Status: **not verified**. No build or test result exists for this code.

## What to use
| Item | Value |
|---|---|
| Solution | `Meridian.sln` (repository root): Core, Data, Desktop (WPF), Tests |
| SDK | .NET **8** SDK, 8.0.100 or later 8.0.x (`global.json`, roll-forward `latestFeature`) |
| OS | Windows (Desktop targets `net8.0-windows`) |
| Network | NuGet restore needs access to nuget.org |

## Commands (from the repository root)
```powershell
dotnet --version
dotnet restore Meridian.sln
dotnet build Meridian.sln -c Release --no-restore
dotnet test tests/Meridian.Tests/Meridian.Tests.csproj -c Release --no-build --logger "trx;LogFileName=test-results.trx"
```
`scripts\build.ps1` runs the same steps, but it can print its "finished" line even after a failure, so read the output.

## GitHub Actions
Use **Build and test** (`.github/workflows/build-and-test.yml`). It runs on `windows-latest`, installs .NET 8.0.x,
restores, builds Release, tests, publishes a win-x64 self-contained app and uploads logs. No secrets are needed.

Requirements:
- `Meridian.sln`, `global.json`, `scripts/` and `.github/` must be at the **repository root**.
- Actions must be enabled for the repository. Private repositories use your Actions minutes.
- Upload with `git` if you can. Browser drag-and-drop can leave out hidden folders such as `.github`.

```bash
unzip Meridian-ID-Studio-Phase-2-FINAL.zip -d meridian
cd meridian
git init -b main
git add -A
git commit -m "Phase 2 verification"
git remote add origin https://github.com/<you>/<repo>.git   # an empty repository
git push -u origin main
```
The push starts the run. To start it by hand: Actions → Build and test → Run workflow.

A push to `main` also starts two other workflows: **Core and data tests (no WPF)**, which helps separate Core
failures from WPF failures, and **Meridian Windows Release**. A successful release artifact does not replace the check below.

## Pass criteria (all required)
1. The whole **Build and test** job is green, including the publish step.
2. The summary shows restore, build and unit tests as `success`.
3. Tests: total above 0, failed 0. Note any "not executed" count.

The summary's "VERIFIED" line does not cover the publish step, so check the job status too.

## If it fails
Send back the run's `SUMMARY.md`, or the whole `build-logs-and-test-results` artifact. Its `logs/build-errors.log`
and `test-results/*.trx` are the useful files.

## What a pass does not prove
The tests cover Core and Data only. The designer canvas, `TextPainter`, view models and XAML are compiled by the
build but not exercised. Runtime checks and known limitations are listed in `PHASE_2_FINAL_AUDIT.md`.

## After a pass
Record the date, commit and test counts in `TEST_REPORT.md`, then tick the build item in `PHASE_2_CHECKLIST.md`.
