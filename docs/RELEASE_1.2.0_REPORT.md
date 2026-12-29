# Meridian 1.2.0 - report for the first stage (image to editable design)

## Verification status (be precise)
| Level | Done? |
|---|---|
| Static source inspection against the supplied baseline af3b41c | yes, by reading |
| Unit tests written | yes (see below) |
| Unit tests **executed** | **no** - no .NET SDK in the authoring sandbox |
| Windows compilation | **no** |
| Integration / manual WPF UI testing | **no** |
| Offline model inference | not implemented yet, so not tested |
| Real cloud provider call | **no** (tested only against a fake HTTP handler) |

## What changed
Core (`src/Meridian.Core/Reconstruction/`): models, `ImageOps`, `GeometryAnalyzer`, `DesignReconstructor`, `ImageAnalysisService`, `ElementMerger`, cloud client/parser/credential store, OCR and consent contracts.
Model: `DesignElement.Source` (`ReconstructionInfo`: method, confidence, source region, needs-review, note) - optional, omitted from JSON when null, so existing projects/templates load and save unchanged (project format version stays 1).
Settings: `AiMode`, `CloudAi` (older settings files load with defaults).
Desktop: page **Image to design**, `ImageImport`, `UploadConsentService`, DI registration, navigation entry.
Version 1.2.0 in `Directory.Build.props` and the installer script.

## Tests added (`tests/Meridian.Tests/ReconstructionTests.cs`, `UnitsAndTemplateTests.cs` is from 1.0.0)
Geometry (rectangles, outlines, circles, lines, exact coordinates, coloured background, large-image scaling, blank, cancellation, input limits), codes (QR, Code 128, EAN-13, Code 39 decode; undecodable code flagged without inventing data), reconstruction (shapes native, layer order, mm dimensions, text editable, images separate, save and reopen with provenance, card-size clamping, empty result), cloud parsing and client (consent-independent client behaviour: success, no key header, 401 no retry, retry limits, network failure, cancellation, invalid settings), architecture (offline never calls the network, cloud asks consent, declined = nothing sent, unconfigured cloud = clear error, automatic prefers local, provider failure does not crash, cancellation), credential store, settings and project compatibility, pixel similarity. The OCR tests in the specification (small/rotated/Unicode text) need the offline OCR engine and are **not** written yet; Unicode is only tested through the cloud-response parser.

## How to validate on Windows (GitHub Actions)
1. Apply the patch to `main`, commit, push.
2. Actions -> "Build and Test" (windows-latest). Open the run, check Build then Test steps; download artifact `build-logs-and-test-results` for the TRX and binlogs.
3. Send the compile errors / failing tests back; expect some, nothing has been compiled yet.

## Manual Windows test procedure
1. Start Meridian -> **Image to design**. Import a PNG of a simple card (coloured background, one rectangle, a logo, a QR code). Check dimensions and the dpi note.
2. Choose Offline AI, Scan. Expect: rectangle and QR as native objects, logo as image, text lines listed as "Unread text (image)" and a warning that offline text recognition is not installed. Confirm no network traffic (e.g. Resource Monitor).
3. Toggle "Overlay original", untick an element, Update preview, Accept. In the Card designer move/resize/rotate/delete/duplicate/group objects, Undo/Redo, save as project, reopen, save as template.
4. Cloud: enter a provider endpoint/model/key, Store key, choose Cloud AI, Scan. Expect the consent dialog naming the host. Choose No: nothing is sent. Choose Yes: text objects appear. Press Remove stored key and confirm `cloud-credentials.dat` is gone.
5. Drop a .txt renamed to .png, a 0-byte file, a corrupt image: expect clear errors, no crash.
6. Existing features: open a 1.0.0 project, template, CSV bulk export, print preview.

## Known limitations
See `docs/IMAGE_TO_DESIGN.md` ("Not in this stage"). Notably: no offline OCR yet, heuristic geometry only, no deskew/perspective, scan accuracy on real photographs is unknown until tried.

## Next stage
Offline ONNX OCR with model download/verification and status UI; deskew/perspective/denoise; OCR tests; segmentation model evaluation; font matching.
