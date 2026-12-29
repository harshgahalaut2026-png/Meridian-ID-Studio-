# Implementation roadmap (status changes only from real CI results)

| Phase | Scope | Status |
|---|---|---|
| 1 | Inspection and audit documents | Done (this file, FINAL_PROJECT_AUDIT.md) |
| 2 | Design engine + WPF canvas | Code written (0.1.2 engine, 0.1.3 UI), **awaiting first CI run and manual smoke test** |
| 3 | Native `.meridian` project: new/open/save/save as, autosave, recovery, recent, validation, version compatibility | Code complete (0.1.5, awaiting CI): Core format + `ProjectSession`, toolbar commands, unsaved-changes prompts, 2-minute autosave, recovery prompt. **Needs CI + manual test.** |
| 4 | Data: worksheets, column mapping, validation, duplicates, record preview, binding, bulk generation, export | Core logic written (0.1.6, awaiting CI): sheet picker, mapping, binder, barcode value checks, duplicates, data check, bulk generator with resume journal. **0.1.7 adds the Card data page, mapping, preview, designer binding, WPF renderer, PNG export, bulk dialog and project persistence (written, awaiting CI + manual test). PDF export not started.** |
| 5 | Print preview, page setup, margins, cards per sheet, printer selection, PDF and image export | Not started |
| 6 | Professional UI pass (dashboard, menus, dialogs, accessibility, resizable panels) | Not started |
| 7 | Security and stability review | Not started |
| 8 | Build/test hardening, UI tests where possible | Ongoing (CI exists) |
| 9 | Release: version stamping, publish artifact, icon, installer, upgrade/uninstall checks | Not started |

## Exact next tasks
1. Apply patch 0.1.3, push, run the workflow, fix compile errors/failing tests from the CI summary (no new features until green).
2. Owner smoke test of the designer on Windows (add each object type, move/resize/rotate, front/back, undo/redo, zoom) and report problems.
3. Manual test of Phase 3 on Windows: New / Save As / close and reopen, edit then close (prompt), kill the app from Task Manager and reopen the designer (recovery prompt),
   open a damaged file, open a project whose images were moved.
4. Phase 4 (next to implement): worksheet selection, column mapping, bound fields, record preview, validation/duplicates, bulk generation, export.
