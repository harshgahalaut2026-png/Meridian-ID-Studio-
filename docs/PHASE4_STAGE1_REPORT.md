# Phase 4 Stage 1: guide, status and limitations

**Not compiled, not run, no test executed** (no .NET SDK or Windows in the authoring environment). Nothing below is "Tested".

## Usage
Bulk Generation has 12 steps on the left: template, data import, field mapping, field configuration, photo matching,
validation, record preview, output configuration, print layout, confirmation, generation, results.
Photo matching: choose identifier and photo columns, optionally include subfolders, choose a folder (file name equals
identifier), review the list with thumbnails, then Apply. Ambiguous matches are never assigned.

## Feature checklist
| Feature | Status |
|---|---|
| 12-step workflow using existing import, mapping and batch services | Implemented, Unverified |
| Job-scoped output manifest; Results derived from it | Implemented, Unverified (tests written, not run) |
| Cancellation reporting; finished sheet pages kept as "(incomplete)" PDF | Implemented, Unverified (tests written, not run) |
| Background photo scan with progress, cancel, unreadable file/folder reporting | Implemented, Unverified (only scan cancellation has a test) |
| Step-by-step validation before generation | Implemented, Unverified (test written, not run) |
| PNG, JPG, PDF, combined PDF, 6/8/10/12-up and custom sheets | Implemented (existing engine), Unverified |
| Completion boundary: cancel after the last save reports Complete | Implemented, Unverified (test written, not run) |
| Job journal on disk, latest job shown in Results after restart | Implemented, Unverified (test written, not run) |
| Startup detection and confirmed deletion of abandoned .part files | Implemented, Unverified (test written, not run) |
| Completed sheet pages kept when a later page fails | Implemented, Unverified (tests written, not run) |
| Reference screenshot design; redesign of other screens | Not implemented |

## Job records and recovery
Each job appends to `<app data>/jobs/<time>-<id>.jsonl`. A job with no end line that is not locked is "Interrupted".
At startup, temporary files recorded by such jobs are listed and deleted only if you confirm. Unfinished files are not
repaired: they are not usable outputs. Other .part files are never touched.

## Known limitations
- A crash between renaming a finished file and writing its journal line leaves a valid file that the job record omits.
- A crash loses the unfinished PDF (combined or sheet), including its rendered pages. The journal does not count them.
- A combined card PDF keeps no partial copy if closing it fails; its pages are listed as Failed.
- If a card fails partway through adding its front and back to the combined PDF, a page of it can remain in that PDF.
- Temporary files from builds before this one are not in any journal and are not detected.
- A temp changed more than 10 minutes after the job's last journal line is left in place (a very slow final page can cause this).
- Job files are never pruned. Only the latest job is shown in the app; older ones stay on disk.
- A journal write failure does not stop generation; the run reports that it cannot be recovered.
- A forced close leaves no CSV report for that job.
- A network photo call that never returns is abandoned in the background after Cancel.
- Reference screenshot design and other screens were not done. No full audit of the solution.

## Changed in Stage 1 correctness work
Core/Batch: OutputManifest, PhotoScanner, WorkflowCheck (new); BatchRunner, BatchModels, PhotoMatcher.
Desktop: BulkGeneration view model and view, PhotoRow. Tests: JobTrackingTests (new), BatchTests (partial).
Docs: this report, changelog, project state, manifest, roadmap and screenshot intake references.

Reliability pass: added JobJournal, JobRecoveryPrompt, RecoveryTests; changed BatchRunner, BatchModels, PdfStreamWriter,
AtomicFileSet, ExportCardSink, App.xaml.cs and the bulk view model.

## Windows verification (PowerShell, from the source root, .NET 8 SDK)
    dotnet --info
    dotnet restore Meridian.sln
    dotnet build Meridian.sln -c Release
    dotnet test Meridian.sln -c Release --logger "console;verbosity=normal"
    dotnet run --project src/Meridian.Desktop -c Release
Then: match photos with missing, repeated and subfolder files; generate every format; cancel once during cards and once during sheets;
compare Results with the folder; check light and dark themes at 100%, 125% and 150% scaling.
