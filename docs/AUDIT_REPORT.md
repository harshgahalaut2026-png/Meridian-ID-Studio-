# Audit log, 2026-12-27

## Fixed in this pass (not yet built)
1. Data page: choosing another dataset while one was loading was ignored, so the grid and Export could use the wrong dataset's rows. (DataViewModel.cs)
2. Exit: the async exit handler could let the process close before the host and log finished shutting down. (App.xaml.cs)

## Checked
- Every XAML resource key used by the views resolves (script check).
- Pages holding unsaved work or running jobs are registered as singletons.
- Settings are saved through a temporary file; an unreadable file is copied to .bad.

## Not reviewed (no claim of being bug-free)
Designer, design canvas, Card data, Bulk production, Cardholders, Print, image reconstruction, licensing, database, rendering and PDF code. No security review. Nothing was run here.

## Open items
Visual check of all screens; 150% scaling; sidebar text "Temporary project identity".
