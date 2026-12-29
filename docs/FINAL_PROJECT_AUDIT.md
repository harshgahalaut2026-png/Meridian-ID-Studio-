# Final project audit (updated for patch 0.1.3)

Baseline: v0.1.1 source + Milestone 2A + Milestone 2B (this patch). The earlier audit is kept in `AUDIT_v0.1.1.md`.

## How the work is verified
The AI assistant that produced this code works without a .NET SDK and without access to the Git repository. All compilation and
test runs happen in GitHub Actions (windows-latest). **Nothing in patches 0.1.2 / 0.1.3 is verified until a run is green.**
CI-verified so far: v0.1.1 only (54 tests). UI behaviour has never been exercised by an automated or manual UI test.

## Status by area
| Area | State |
|---|---|
| Foundation (DI, logging, settings, SQLite, auth logic) | Verified by CI (v0.1.1) |
| Spreadsheet import/export, barcode/QR services | Verified by CI (v0.1.1) |
| Design model and editing engine (Core) | Written, awaiting CI (0.1.2/0.1.3) |
| Resize/rotate/handle maths, distribute (Core) | Written, awaiting CI (0.1.3) |
| Designer screen (canvas, toolbar, layers, inspector) | Written, **compiled by nobody yet**, never run |
| Project format core (container, serializer, validator, autosave, recent list) | Written, awaiting CI (0.1.4) |
| Project UI (New/Open/Save, recent, recovery prompt, autosave timer) | Written, awaiting CI + manual test (0.1.5) |
| Worksheet selection, column mapping, validation, duplicates, binding (Core) | Written, awaiting CI (0.1.6) |
| Data manager UI, record preview, card renderer, bulk dialog | Not started |
| Bulk generator (Core, with resume journal) | Written, awaiting CI (0.1.6); renderer/UI not started |
| Print layout, printing, PDF/image export | Not started |
| Backup/restore, user management, change password | Not started |
| Release workflow (publish artifact), icon, installer verification | Not started (installer script exists, never run) |

## Known limitations of the designer (by design in this increment)
- Text `AutoSize` is stored in the model but has no effect yet. No rulers. No snapping while resizing. Pan = middle mouse button or scrollbars.
- Image paths are absolute; relative/embedded assets arrive with the project format.
- The design lives in memory only (it survives page changes, not application exit) until the project format is implemented.
- Barcode quiet zones are enforced by the barcode service (QR >= 4 modules, linear >= 10), so bars appear slightly smaller than the element box.
- Canvas drawing code is not yet shared with print/PDF export; that unification is planned for the printing milestone.

## Risks to check first on the first CI run
1. Compile errors in the new WPF code (never compiled): `DesignCanvas.cs`, `DesignerViewModel.cs`, `DesignerView.xaml`.
2. Name clashes between `Meridian.Core.Design` and WPF types (`Geometry` is qualified in the canvas; watch for others).
3. CommunityToolkit generated command names used by the canvas (`UndoCommand`, `CutSelectedCommand`, ...).
