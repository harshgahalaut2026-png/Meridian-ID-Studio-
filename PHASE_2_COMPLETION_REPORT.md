# Phase 2 completion report (card designer)

**Build: not verified. Tests: not executed.** Earlier detail: docs/PHASE_2_FINAL_AUDIT.md.

| Feature | Where it is implemented |
|---|---|
| Front/back; text, image, shapes, QR, barcodes | CardModel, DesignEditor, DesignCanvas, WpfCardRenderer |
| Layers, grouping, locking, selection | DesignEditor, DesignerViewModel, DesignCanvas |
| Undo/redo, alignment | DesignEditor |
| Snapping, guides, rulers, zoom | Geometry, DesignCanvas, DesignerViewModel |
| Save/load, autosave, recovery | ProjectSerializer, ProjectFile, ProjectSession |
| Text auto-fit, overflow, shared text drawing | TextFit, TextPainter (canvas and raster output) |
| Keyboard shortcuts | DesignCanvas |

These were located in code. The Phase 2 audit reviewed them; this pass did not repeat that review.

Changes that touch the designer:
- Photos with EXIF rotation are drawn upright (shared loader), and new image and background objects are sized from the upright picture.
- `DesignEditor.ReplaceDesign` adds one undoable step (used when a field is renamed).
- The designer's own window-closing handler was replaced by `ConfirmLeave`, called by the main window.
- The project file format is unchanged.

Limitations: those in docs/PHASE_2_FINAL_AUDIT.md still apply, except photo rotation, now handled for canvas, preview, PNG, PDF and print.
SVG viewers may differ; SVG export warns. A design saved earlier with a rotated photo as a background may need its box adjusted.
