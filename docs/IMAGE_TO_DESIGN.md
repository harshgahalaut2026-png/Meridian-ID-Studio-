# Image to editable design (Meridian 1.2.0, first stage)

Page **Image to design** (left navigation). Import a PNG, JPEG, BMP or TIFF of a card, badge or other design, press **Scan image**, check the list, press **Accept reconstruction**. The result is a normal Meridian design in the Card designer: it saves as a normal `.meridian` project, can be saved as a template, and works with Card data (CSV merge) and export/print.

## What is implemented in this stage
| Capability | Status |
|---|---|
| Import with validation (type, size <= 100 MB, <= 64 megapixels), drag-and-drop, rotate 90 degrees, dpi detection | written |
| Background colour, filled/outlined rectangles, circles/ellipses, horizontal/vertical lines | written (colour segmentation in plain C#, no model) |
| Photographs and logos/decorations as separate cropped image objects | written |
| QR / Code 128 / Code 39 / EAN / UPC / ITF / DataMatrix / PDF417 / Aztec detection via ZXing, regeneration with Meridian's barcode service, verified by decoding the regenerated code | written |
| Undecodable code-like areas kept as images and flagged | written |
| Text-like areas located, marked "Unread text", kept as images (never invented) | written |
| Text reading | **cloud only in this stage** (below); offline OCR is the next stage |
| Reconstruction report, per-element confidence and review flags, original/reconstruction side by side, overlay, measured pixel similarity | written |

## Not in this stage (stated plainly)
- **Offline OCR / ONNX models.** The offline text engine is a placeholder (`UnavailableOcrEngine`) that reports "not installed". The next stage adds `Microsoft.ML.OnnxRuntime` with PaddleOCR ONNX models downloaded separately with checksum verification and a status screen. Until then offline mode finds shapes, images and codes but does not read text.
- No trained segmentation/object-detection model: logos vs. decorations are not distinguished; both are "Graphic" images.
- Not recovered as shapes: diagonal lines, hollow ellipses, gradients, rounded-corner radii, shadows. They end up as image crops.
- No automatic deskew, perspective correction, noise reduction or thresholding yet. Rotate by 90 degrees only. Photographs of cards taken at an angle will give poor results.
- Font family and weight are not identified: text uses the default font, with size derived from the box height; bold/colour only when the cloud model reports them.
- Cloud provider usage is "requests and tokens reported by the provider" for the last scan; there is no running usage ledger.

## Offline mode
Offline mode runs only local code. It makes no network request (covered by an automated test with an HTTP handler that fails if called). The unmodified original is kept in memory; cropped regions are written to `%LOCALAPPDATA%\Meridian\reconstructions\<timestamp>\` and travel inside the project when it is saved.

## Cloud mode (optional)
Settings on the page: endpoint (the full URL of an OpenAI-compatible chat-completions API that accepts images), model name, timeout, retries, maximum image side and upload size, API key.
- Meridian does not ship or prefer any provider and makes no claim that any cloud service is free. Check the provider's current terms, quotas and licence yourself. A server on this PC (for example a local model server on `http://localhost`) is allowed over http; everything else must be https.
- **Every upload asks first.** A dialog names the host, model, pixel size and approximate size, and says the image leaves the PC. No answer, "No" or a closed dialog sends nothing.
- Automatic mode: local text recognition is used when available; otherwise cloud is used only if configured **and** you confirm. It never uploads silently, and the result page says which mode was used.
- Failures (bad key, timeout, server error) are shown as warnings; the local results are kept.
- The API key is stored with Windows DPAPI for the current account in `cloud-credentials.dat`, never in `settings.json`, never logged. **Remove stored key** deletes it.
- Only a reduced PNG copy of the image is sent: the longest side is capped (default 1600 px) and the size limit (default 4 MB) is enforced.

## Privacy and acceptable use
No analytics, no telemetry. The original file is read, never written. Image contents are not logged. Use this for your own cards, staff/event/membership badges and marketing material. It is not meant for copying government-issued identity documents.

## Third-party components
- ZXing.Net 0.16.9 (Apache-2.0): already used by Meridian.
- Planned for the offline stage (licences NOT yet verified here because this build environment had no network access; verify before shipping): ONNX Runtime (MIT), PaddleOCR models (Apache-2.0), OpenCV only if needed (Apache-2.0).

## Honest verification status
Written without a .NET SDK. Nothing in this stage has been compiled, unit-tested, run on Windows, run against a real cloud provider, or run with an offline model. See `docs/RELEASE_1.2.0_REPORT.md`.
