# Final audit, Phases 1 to 3

## Verification levels
| Level | What |
|---|---|
| Executed and passed | XML parse of XAML/project files; bracket balance of C# files; ZIP integrity |
| Written, not executed | All xUnit tests, including Phase3ClosureTests |
| Read in this pass | Cardholder code, database, spreadsheet loading, mapping, photo matching, export sink, raster renderer, image loading, navigation and close handling |
| Not re-read | Auth, licensing, reconstruction, web client, print sheet and card-data screens, most of the designer canvas and editor |
| Needs Windows | Restore, compile, tests, XAML bindings and layout, image decoding, dialogs, export, print |

No Git history was in the archive.

## Findings and fixes
1. Spreadsheet import fed datasets only, never cardholders. Added.
2. Cardholders could not be moved between computers. Added backup and restore.
3. Fields could not be renamed or reordered; removal orphaned values. Fixed.
4. EXIF rotation ignored. Fixed in the shared loader.
5. Sign out bypassed unsaved-change checks. Fixed.
6. Quality check missed renderer failures (size limits, undecodable pictures, encoder errors). Fixed.

## Overlap between phases
Two data paths exist on purpose: spreadsheet **datasets** (Data and Card data pages) and **cardholders** (one person per record).
Import now bridges them. The old tracker numbers import and photo matching as "phase 3" and the roadmap uses other numbers;
this audit follows the current brief.

## Phase boundary
The uploaded archive already contained batch generation, several cards per sheet and related code (BulkGenerator, SheetLayout,
Card data and Print screens). It was left untouched and unaudited. Nothing for Phase 4 or 5 was added.
