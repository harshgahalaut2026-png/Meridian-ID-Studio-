# Build, test and output verification report

| Step | Result |
|---|---|
| dotnet restore | NOT RUN |
| dotnet build -c Release | NOT RUN |
| Core tests (tests/Meridian.Tests) | NOT RUN |
| Real-output test (tests/Meridian.Desktop.Tests) | NOT RUN |
| Application launch | NOT RUN |
| Output inspection | NOT DONE: no images or PDFs have been generated |

Reason: the authoring environment is Linux with no .NET SDK and no network. Only XML/YAML parsing and bracket-balance checks were run.

## Verify (Windows 10 1809+, .NET 8 SDK)
    dotnet restore Meridian.sln
    dotnet build Meridian.sln -c Release
    dotnet test tests/Meridian.Tests -c Release
    $env:MERIDIAN_VERIFY_OUT="$PWD\artifacts\verification"
    dotnet test tests/Meridian.Desktop.Tests -c Release
    dotnet run --project src/Meridian.Desktop

The GitHub "Build and test" workflow runs the same checks and uploads the generated cards and sheet PDF in the
`build-logs-and-test-results` artifact (folder `verification`).

## What the real-output test checks
50 records with distinct photos through the real WPF renderer: 50 PNG files, card size, background colour, the right photo
and QR value on every card, a different name area on every card (no OCR, so the wording is not read), 7 sheet pages,
and each record's photo at its sheet position exactly once. Open a few files yourself to confirm text and layout.
