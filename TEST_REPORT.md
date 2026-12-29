# TEST_REPORT

## Current status (Phase 1-3 closure)
**No build and no test was run.** `Phase3ClosureTests.cs` is new and unexecuted. One assertion in `CardholderTests.cs` changed
(clipped text is now an error). Static checks only: XML parsing and bracket balance.

## Current status (Phase 3)
**No build and no test was run** (no .NET SDK in the authoring environment). `tests/Meridian.Tests/CardholderTests.cs` is written, not executed.

## Current status (Phase 2)
The latest Phase 2 code has **no build or test result**. See docs/PHASE_2_VERIFICATION_GUIDE.md.
The sections below are older history.

## Status at v0.1.1 (CI setup)
Still **no result from a real build**. A Windows CI workflow now exists; its first run decides what is verified.
Do not treat anything below as passing until the workflow summary says **VERIFIED by this Windows runner**.
CI run history (fill in from the Actions summary; paste real numbers only):

| Date | Commit | Restore | Build | Tests (passed/total) | Notes |
|---|---|---|---|---|---|
| - | - | not run | not run | not run | first run pending |

## Status at checkpoint 1
**No compilation and no test execution has happened.** The authoring environment has no .NET SDK and no network, so NuGet restore was impossible.

## Checks actually performed
| Check | Result |
|---|---|
| All `.xaml`, `.csproj`, `.props` parse as well-formed XML | Pass |
| Brace/paren/bracket balance in every `.cs` file | Pass |
| XAML `{Binding}` names cross-checked against view-model members | Pass (only false positives from record members) |
| ZIP integrity (`unzip -t`) | See handoff message |

## Tests written, not yet run (tests/Meridian.Tests)
- Security: PBKDF2 hash/verify/malformed/rehash; password and username policy; AuthService setup, login, lockout (fake clock).
- Core: ImageMath sizing and rotation; barcode round trips (QR unicode, Code128, EAN-13), invalid input; blank image decodes to null.
- Spreadsheet: header normalisation; CSV parser; CSV import with quotes/blank rows/ragged lines, leading zeros, semicolons, BOM, embedded newlines; xlsx export->import round trip; CSV export escaping and formula guard; unsupported/empty files.
- Data: migrator idempotence; users; datasets round trip + cascade delete; audit ordering.
- Infrastructure: settings save/reload and corrupt-file fallback; ApiClient URL building, bearer token, host restriction, retry policy.

## Untested (no automated tests exist)
All WPF code: views, view models, navigation, theme switching, dialogs, DPAPI, WPF image service, startup/login flow, installer.

## Expected first failures (see PROJECT_STATE.md "Known risks")
Compile errors in XAML/C#; ClosedXML formula-text assumption; ZXing API details; package versions.
