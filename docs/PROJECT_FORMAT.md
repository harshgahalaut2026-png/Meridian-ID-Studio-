# Meridian project format (`.meridian`), format version 1

A `.meridian` file is a ZIP archive:

| Entry | Content |
|---|---|
| `project.json` | UTF-8 JSON description of the project (required) |
| `assets/<hash16><ext>` | Embedded images, named by the first 16 hex characters of the file's SHA-256 (identical images are stored once) |

## project.json
```
{
  "formatVersion": 1,
  "name": "Sample ID",
  "createdUtc": "...", "modifiedUtc": "...", "createdWith": null,
  "design": {
    "size": { "widthMm": 85.6, "heightMm": 53.98 },
    "front": { "backgroundColorHex": "#FFFFFF", "elements": [ ... ] },
    "back":  { "backgroundColorHex": "#FFFFFF", "elements": [ ... ] }
  }
}
```
- All lengths are millimetres; rotation is clockwise degrees around the object centre; element order is back-to-front.
- Every element has `kind` (first property), `id`, `name`, `x`, `y`, `width`, `height`, `rotationDeg`, `locked`, `visible`, `groupId`.
  Kinds: `text`, `image`, `shape`, `barcode` (QR is `barcode` with `symbology: "qr"`).
- Enums are written as camelCase strings. Colours are `#RRGGBB` or `#AARRGGBB`.
- Images reference embedded files as `asset:assets/<name>`; a reference without that prefix is an external file path that could not be embedded
  (kept so the user can relink it).

## Data source (added in 0.1.7, optional)
```json
"dataSource": {
  "filePath": "C:\\data\\staff.xlsx",
  "relativePath": "..\\data\\staff.xlsx",
  "sheetIndex": 1,
  "sheetName": "Staff",
  "mapping": { "Name": "Full name", "ID": "Employee ID" },
  "imageFolder": "C:\\data\\photos"
}
```
- Only a reference is stored, never the records. They are re-read from the file when the project is opened.
- `filePath` is tried first, then `relativePath` (relative to the project file), so a project folder can be moved together with its data file.
  If neither exists the project still opens; the reference and mappings are kept and saved again unchanged.
- `sheetName` wins over `sheetIndex` when the sheet still exists. `mapping` holds only choices made by the user; automatic matches are recomputed.
- `imageFolder` empty means "the spreadsheet's folder". Bound image names can never leave this folder.
- Projects without `dataSource` (all earlier files) load as before; `formatVersion` stays 1 because the property is additive and optional.

## Versioning
- `formatVersion` is checked first. A file with a **newer** version is rejected with a message asking the user to update Meridian.
  An older version is passed through `ProjectMigrator` (nothing to migrate yet; add a step per future version).
- Additive changes (new optional properties with defaults) do not need a new version; incompatible changes do.

## Safety rules implemented by the loader
- Atomic save: a temporary file is written next to the target and moved over it only on success.
- Asset references must be `assets/<file>` with no sub-folders, `..`, `\` or `:`; extraction uses the file name only.
- Limits: 2000 entries, 20 MB `project.json`, 50 MB per embedded image. Violations are rejected or skipped with a warning.
- Unknown element kinds, invalid JSON and non-archives raise `ProjectFormatException` with a user-readable message.
- `ProjectValidator` reports errors (invalid colours, tiny or non-finite sizes, duplicate ids, bad crops, invalid card size)
  and warnings (missing image files, objects outside the card, single-member groups, empty barcodes).

## Crash recovery and recent projects
- `AutosaveManager` writes `<session>.snapshot.meridian` + `<session>.meta.json` into a recovery folder; a clean close/save deletes them,
  so leftovers at start-up mean the previous session ended abnormally.
- `RecentProjectsStore` keeps up to 10 recent files (JSON), newest first, case-insensitive de-duplication, missing files pruned on read.

This is Meridian's own format. It is not related to, and makes no claim of compatibility with, any other product's file format.

## 1.0.0 addition: `output` (optional)
`output` holds format, dpi, sides, jpegQuality, transparentBackground, combinePdf, outputFolder, nameColumn and `sheet` (print layout). Absent in older files; format version stays 1.

## 1.2.0 addition: object `source` (optional)
Objects rebuilt from an image carry `source`: `method`, `confidence` (detector score, not measured accuracy), `sourceX/Y/Width/Height` (pixels of the imported image), `needsReview`, `note`. It is omitted for hand-made objects; older files load with it absent. Format version stays 1.
