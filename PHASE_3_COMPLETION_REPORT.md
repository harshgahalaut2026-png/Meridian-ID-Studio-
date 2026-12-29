# Phase 3 completion report (cardholders, data, binding, quality control)

**Build: not verified. Tests: written, none executed.** "Implemented" means the code exists, not that it works.

| Gap | Status | Notes |
|---|---|---|
| A Spreadsheet import into cardholders | Implemented, test written | .xlsx, .csv, .xls; sheet choice; suggested and manual mapping; preview; per-record validation; duplicates skip/update/add |
| B Photo column matching | Implemented, test written | Photo folder, safe paths, status per record, manual choice; originals only read |
| C Portability | Implemented, test written | `.meridiancards` backup: fields, people, photo copies, framing, remembered column mapping |
| D Rename, reorder, add, remove fields | Implemented, test written | Removal hides the field; same name and type restores values (database v3) |
| E EXIF orientation | Implemented; parser tested in code only | Drawing needs Windows to verify |
| F Unsaved changes | Implemented, not testable here | Save / Discard / Cancel on switch, New, import, backup, restore, close, sign out |
| G Quality control | Implemented, test written | Adds size limits, decode failures, encoder failures, incomplete placeholders, clipped text and codes |

## Judgement calls
- Outside the card: clipped **text, QR and barcodes are errors**; images and shapes stay warnings, because bleed past the edge is normal.
- Resolution under 150 dpi stays a warning: it does not stop export.
- Changing page does not prompt: the cardholder form is kept in memory across pages.
- Full local paths in a spreadsheet are accepted; relative names may not leave the photo folder; network and web paths are refused.

## Known limitations
- Dates must be yyyy-MM-dd (real Excel date cells are converted; CSV text such as 03/04/2008 is rejected, not guessed).
- Fields cannot change type.
- Renaming a field updates only the open design (on request), not other projects or templates.
- A restore stops partway only on an unexpected database or disk error; records already added stay. Running it again skips
  people matched by ID Number; people without one would be added twice.
- Restore identifies people by "ID Number" only. Import runs on the UI thread apart from reading and preview.
- Pictures missing when a backup is made are listed and left out.
- The designer's "Show record" preview uses spreadsheet datasets, not cardholders.
