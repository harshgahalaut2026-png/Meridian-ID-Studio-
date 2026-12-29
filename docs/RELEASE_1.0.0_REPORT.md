# Meridian 1.0.0 - implementation report

**Status: written, NOT built, NOT tested here.** The sandbox had no .NET SDK or network. Push to GitHub and read the windows-latest Actions result before trusting any item.

## Checklist (implemented in source, unverified)
Export PNG/JPEG/SVG/PDF, dpi, transparency, batch, progress/cancel - Print window with sheets, marks, bleed, duplex - rich text, opacity, units, rulers, templates -
UPC-E and barcode colours - project output settings - licensing architecture - settings persistence.

## Not done / limits
- Images touching the card edge are not extended into bleed.
- SVG: estimated text wrapping, no crop, rich text flattened to plain.
- PDF pages are raster images, not vector.
- Resuming a combined-PDF batch writes an extra numbered PDF.
- First-launch wizard, relink-missing-image UI and dependency checks were NOT implemented (`FirstRunCompleted` setting exists but is unused).
- PDF417/DataMatrix decode round-trip tests may fail on CI; report if so.
- Local licence is bypassable; needs a backend.

## Build
`dotnet build Meridian.sln -c Release` then `dotnet test`; installer: `installer/Meridian.iss` (Inno Setup). Copy `license-public-key.pem` next to the exe if licensing is used.

## Manual Windows tests
1. Designer: set size 3.375 x 2.125 in; toggle Rulers; save and apply a template.
2. Card data: export one card as PNG, JPEG, SVG, PDF (both sides); open the PDF and measure page size = card size.
3. Print window: pick a printer, A4, 3x3 cards, crop marks; print a sheet and measure a card with a ruler; try duplex on a duplex printer; save sheets as PDF.
4. Bulk: generate 50 records, cancel midway, confirm no half-written files.
5. About: enter an invalid key (expect a clear error); trial days shown.
