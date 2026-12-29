# Screenshot and workflow intake (for the owner)

Send screenshots from your own licensed, running IDXPRESS 2026. Blur private data. For each screen please give:
1. Screenshot of the window as it opens, plus every tab, menu, dialog and right-click menu.
2. What you do there, step by step ("I import a spreadsheet, choose columns, press X, a file is produced").
3. Example input and output files you are allowed to share (anonymised).
4. Rules you know about (required fields, number formats, validation messages).
5. Priority: must-have, nice-to-have, never used.

How the next Claude uses them: write `docs/specs/<screen>.md` (fields, actions, rules, open questions), implement as a new page
following the "add a page" steps in PROJECT_STATE.md, add tests for rules, update docs/PHASE4_STAGE1_REPORT.md.
Do not guess features that are not shown; mark them "unknown" in the spec.
