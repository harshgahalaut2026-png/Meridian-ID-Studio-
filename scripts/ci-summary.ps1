# Writes a human-readable result to the GitHub job summary and to artifacts/SUMMARY.md.
# Nothing is reported as verified unless the corresponding step really succeeded on the runner.
param(
    [string]$RestoreOutcome = 'unknown',
    [string]$BuildOutcome = 'unknown',
    [string]$TestOutcome = 'unknown'
)
$ErrorActionPreference = 'Continue'
$out = New-Object System.Collections.Generic.List[string]
$out.Add('## Meridian CI result')
$out.Add('')
$out.Add('| Step | Outcome |')
$out.Add('|---|---|')
$out.Add("| Restore NuGet packages | $RestoreOutcome |")
$out.Add("| Build solution (Release) | $BuildOutcome |")
$out.Add("| Unit tests | $TestOutcome |")
$out.Add('')

if ($RestoreOutcome -eq 'success' -and $BuildOutcome -eq 'success' -and $TestOutcome -eq 'success') {
    $out.Add('**VERIFIED by this Windows runner:** restore, build and all unit tests succeeded.')
} else {
    $out.Add('**NOT VERIFIED:** at least one step did not succeed. Details below.')
}
$out.Add('')

# Build errors (deduplicated; MSBuild repeats lines per project/target)
$errFile = 'artifacts/logs/build-errors.log'
if ((Test-Path $errFile) -and ((Get-Item $errFile).Length -gt 0)) {
    $errs = Get-Content $errFile | Where-Object { $_ -match 'error' } | ForEach-Object { $_.Trim() } | Select-Object -Unique | Select-Object -First 80
    if ($errs) {
        $out.Add('### Build errors (first 80 unique)')
        $out.Add('```')
        $errs | ForEach-Object { $out.Add($_) }
        $out.Add('```')
        $out.Add('')
    }
}

# Restore problems
if ($RestoreOutcome -ne 'success' -and (Test-Path 'artifacts/logs/restore.log')) {
    $r = Get-Content 'artifacts/logs/restore.log' | Where-Object { $_ -match 'error|NU\d{4}' } | ForEach-Object { $_.Trim() } | Select-Object -Unique | Select-Object -First 40
    if ($r) {
        $out.Add('### Restore errors')
        $out.Add('```')
        $r | ForEach-Object { $out.Add($_) }
        $out.Add('```')
        $out.Add('')
    }
}

# Test results from the TRX file
$trx = Get-ChildItem 'artifacts/test-results' -Filter '*.trx' -Recurse -ErrorAction SilentlyContinue | Select-Object -First 1
if ($trx) {
    try {
        [xml]$x = Get-Content $trx.FullName
        $c = $x.TestRun.ResultSummary.Counters
        $out.Add('### Test results')
        $out.Add("Total: $($c.total) | Passed: $($c.passed) | Failed: $($c.failed) | Not executed: $($c.notExecuted)")
        $out.Add('')
        $failed = @($x.TestRun.Results.UnitTestResult | Where-Object { $_.outcome -eq 'Failed' })
        if ($failed.Count -gt 0) {
            $out.Add('#### Failed tests')
            foreach ($f in $failed) {
                $out.Add("- **$($f.testName)**")
                $msg = $f.Output.ErrorInfo.Message
                if ($msg) {
                    $short = ($msg -split "`n" | Select-Object -First 6) -join "`n"
                    $out.Add('```')
                    $out.Add($short)
                    $out.Add('```')
                }
            }
        }
    } catch {
        $out.Add("Could not parse the TRX file: $($_.Exception.Message)")
    }
} elseif ($TestOutcome -ne 'skipped') {
    $out.Add('No TRX test result file was produced.')
} else {
    $out.Add('Tests were skipped because an earlier step failed.')
}

$text = $out -join "`n"
Set-Content -Path 'artifacts/SUMMARY.md' -Value $text -Encoding utf8
if ($env:GITHUB_STEP_SUMMARY) { Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value $text -Encoding utf8 }
Write-Host $text
