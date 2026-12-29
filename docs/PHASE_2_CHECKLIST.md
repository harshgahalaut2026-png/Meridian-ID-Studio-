# Phase 2 resume checklist (nothing has been compiled or run)

- [x] Letter spacing: model, canvas, renderer (PNG, JPEG, PDF, print), SVG, panel
- [x] Save/reopen: reviewed; ProjectSerializer serializes the design records directly, new fields have defaults.
      Round trip through a real .meridian file is untested.
- [x] PDF/print: reviewed; CardDataViewModel, ExportCardSink and SheetRenderer all render through WpfCardRenderer.
- [x] Draggable guides (uncompiled): drag from a ruler, drag off the card to delete; snaps object moves, not resizes.
- [x] Audit: DesignerViewModel, DesignerView.xaml, canvas and renderers reviewed; defects fixed (PHASE_2_FINAL_AUDIT.md)
- [x] Letter-spacing limits reduced (uncompiled)
- [x] Resize snapping, regression tests written (not run)
- [ ] Build the WPF solution and run tests (needs Windows and .NET 8 SDK)
