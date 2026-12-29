# Phase 2 final audit

## Verification status
**Nothing was compiled and no test was run.** The environment had no .NET SDK, no Windows and no network.
Checks performed: source review, XAML well-formedness (DesignerView.xaml), brace/bracket balance on changed C# files.
Phase 2 is therefore **code-complete for review, not verified**.

Step-by-step instructions and pass criteria: `PHASE_2_VERIFICATION_GUIDE.md`.

To verify: push to GitHub and run the "Build and test" workflow (`.github/workflows/build-and-test.yml`,
Windows runner, .NET 8), or on Windows run `dotnet build Meridian.sln -c Release` then `dotnet test`.
Treat compile errors or test failures as open Phase 2 defects.

## Audit scope
Read in full: CardModel, DesignEditor, Geometry, Transforms, TextFit, RichTextMarkup, DesignerViewModel,
DesignerView (XAML and code-behind), DesignCanvas (except a few lines around handle drawing already seen),
WpfCardRenderer, SvgCardWriter, ProjectSerializer, ProjectValidator, ProjectSession.
Read in part: ProjectFile, TemplateStore, ExportCardSink, BarcodeColors. Not re-read: SheetRenderer,
PrintViewModel, CardDataViewModel (only their use of the shared renderer was searched).

## Defects found and fixed
1. A locked full-card background blocked box selection and in-card guide dragging.
2. A click with slight mouse movement could move or snap an object.
3. NaN/Infinity typed into a number box entered the design and would make saving fail.
4. Canvas always downscaled large images, so "original size" images differed from export.
5. Shortcuts worked only while the canvas had focus; Ctrl+S could miss the value being typed.
6. A transparent barcode background with black bars was drawn white in PNG/PDF.
7. SVG: control characters made invalid files; unreadable barcode colours passed strict export;
   skipped barcodes gave no warning; image border transparency was lost.
8. Opposite crop values could add up to more than the whole image.
9. "Shrink text to fit" checkbox could be clipped off the inspector.
10. Blank box fill/border was stored as an empty string.

## Improvements
- One `TextPainter` now draws text for both the canvas and PNG/JPEG/PDF/print (replaces two copies and SpacedText).
- Letter spacing keeps rich text styles, underline and justification; joined scripts are drawn normally without spacing.
- Overflow warning in the designer is measured with the real font instead of estimated.
- SVG applies rich text formatting and image crop.
- Resize handles snap (unrotated objects; not while Shift keeps proportions).
- Layer list marks grouped objects and dims hidden ones.

## Tests
Added `tests/Meridian.Tests/Phase2CompletionTests.cs` (layout, script detection, image header sizes,
non-number rejection, resize snapping, barcode transparency, SVG character safety, full project file round trip).
Updated two SVG tests because crop and rich text are now applied. **None has been run.**
The test project references only Core and Data: canvas, TextPainter, view model and XAML changes have no automated tests.

## Limitations
- Groups can be moved, but not resized or rotated as one object.
- Resize snapping does not apply to rotated objects.
- Letter spacing: none for Hebrew, Arabic, Indic or South-East Asian scripts; no kerning while it is on.
- SVG: wrapping and shrink-to-fit are estimated, justified text is left-aligned, "original size" images use "Fit",
  crop is not applied to TIFF or other types whose size is not read; photo EXIF rotation is not handled.
- Layer list selects one object at a time and has no drag reordering (use the arrange buttons).
- After a toolbar button disables itself (for example Undo), click the canvas if shortcuts stop responding.

## Runtime checks to include in final Windows testing
Box-select over a background; click without moving; Ctrl+S while typing; Delete after a toolbar click;
letter-spaced rich text on canvas versus PNG/PDF; cropped image in SVG; print one two-sided card.
