# Master feature tracker

Status comes from the earlier engineering report and scans. No UI behaviour is verified.

| Requirement | Phase | Status |
|---|---|---|
| A Designer: import, size/units, front/back, elements, typography, data binding, overflow fit, layers, group, lock, undo, shortcuts, snapping, rulers, guides, zoom | 2 | Implemented and reviewed; NOT compiled or tested (see PHASE_2_FINAL_AUDIT.md) |
| J QR and barcode: create, types, binding, preview, validation, export | 2 | Present |
| I OCR analysis: regions, fields, review, manual fallback, confidence, offline | 2 | Partial; no offline OCR |
| B Import: XLSX/XLS/CSV, sheet, header row, preview, detection, mapping, suggestions, headers, missing values, encoding, errors, reusable maps | 3 | Partial; header row and preview missing |
| C Formulas: case, dates, combine, conditional, prefix/suffix, full name, calculated | 3 | Partial; arithmetic missing |
| D Photo matching: ID, filename, rules, duplicate, missing, ambiguous, no guessing, review/reassign, confirm, per record | 3 | Partial; rules and review missing |
| E Records: preview, search, filter, sort, select, validate, warnings, correction, batch inclusion | 3 | Partial; filter, sort, select missing |
| F Calibration: front/back offsets, preview, save, printer profiles | 4 | Offsets added; profiles missing |
| G Print layout: per page, paper, custom, margins, bleed, marks, DPI, preview, duplex, printer, scaling, print-ready | 4 | Present |
| H Batch queue: jobs, progress, pause/resume, cancel, failures, retry, history, restart recovery, safe output | 4 | Partial; queue and history missing |
| K Export: batch, front/back, PNG/JPEG/SVG/PDF, quality, filenames, folder, reports, safe overwrite | 4 | Partial; reports not confirmed |
| 2/3 Audit, cleanup, refactoring, dependencies | 1 | Partial: static checks done, manual review open |
| 6 Security: auth, validation, paths, links, archives, limits, memory, temp files, atomic ops, recovery, logging, sensitive data | 1 | Partial: lockout, links fixed; password change, idle timeout open |
| 5 UI redesign: dashboard, navigation, consistency, empty/loading states, errors, confirmations, keyboard, responsive, no dead buttons or fake data | 5 | Not started |
| 7 Tests and engineering checks | 5 | Ongoing every phase |
| 8 Documentation: install, build, usage, features, mapping, photos, designer, print, batch, limits, verification | 5 | Partial |
| 1/9/10 Rules, final review, single ZIP, completion report | 5 | Not started |

## Phase 3: individual cardholders (brief of 2026-12-27)

This brief defines Phase 3 differently from the "Phase" column above (which lists import, formulas, photo matching and record
tools as phase 3). The rows above are unchanged. Nothing below has been compiled or run.

| Requirement | Status | Where |
|---|---|---|
| A Individual records, configurable fields, types, validation, preview | Implemented; Test Written (Core); Not Verified | Core/Cardholders, Cardholders page |
| B Text, image and barcode binding, fallbacks, refresh | Implemented (binder reused); Test Written; Not Verified | RecordBinder, CardholderBinding, designer |
| C Photo import, preview, crop and position, originals untouched | Implemented; Test Written (not the decode or drawing); Not Verified | PhotoStore, PhotoFraming |
| D QR and barcodes | Existing feature reused; Statically Inspected | BarcodeService, designer |
| E Reusable templates | Existing feature reused; missing-field report added; Test Written; Not Verified | TemplateStore, Cardholders page |
| F Quality control | Implemented; Test Written; text overflow measurement Not Verified | QualityCheck, TextPainter.Overflows |
| G Integration | Implemented; Statically Inspected; Not Verified | navigation, DI, print, export |

### Phase 1-3 closure (not compiled or tested)
| Item | Status |
|---|---|
| Spreadsheet to cardholders, photo matching | Implemented; Test Written |
| Cardholder backup/restore | Implemented; Test Written |
| Rename/reorder/restore fields | Implemented; Test Written |
| EXIF orientation | Implemented; parser Test Written |
| Unsaved changes; quality/export consistency | Implemented; partly Test Written |
