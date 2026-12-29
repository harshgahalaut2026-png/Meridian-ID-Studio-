# Part 1 completion report: PARTLY COMPLETE

Phase 1 is not declared complete: most source files have had automated checks only, not a manual review.

## Implemented and verified
No application behaviour is verified. Static checks only: XAML, csproj and props files parse; the ZIP passes its integrity test.

## Implemented but not compiled
- Links and junctions below the image folder are refused (test).
- Unreadable settings fall back to defaults (no test).
- Repeat sign-in lockouts double, to 16 minutes (test). Held in memory only.
- Dashboard buttons "Design a card" and "Generate cards".
- Release workflow version 1.2.0.
- Direct PhotoMatcher test.
- Earlier in the work: prefix/suffix/if filters and print calibration offsets (with tests).
- Removed obsolete report and patch notes.

## Not implemented
- Password change and recovery, idle timeout. Treated as outside the current application's scope.
- Encryption of the database or project files. **The login screen does not protect files on disk.** Anyone who can
  read them can open or copy them. Use Windows account permissions and disk encryption (BitLocker).
- Manual review of the remaining source, and splitting the large view models.

## Not verifiable here
Compilation, unit tests, WPF bindings at run time, printing, PDF export and UI behaviour (no .NET SDK or Windows).
