$ErrorActionPreference='Stop'
$runner=Join-Path (Split-Path -Parent $PSScriptRoot) 'tools/Run-TestBenchSoak.ps1'
if (!(Test-Path -LiteralPath $runner)) {throw 'RED: loopback soak runner missing.'}
$run=& $runner -DurationSeconds 90 -MaxIterations 3 -FaultEvery 2 -SegmentBytes 512 -RetentionSegments 1
$summary=Get-Content (Join-Path $run.OutputDirectory 'summary.json') -Raw | ConvertFrom-Json
if (!$summary.success -or $summary.normalPassed -ne 1 -or $summary.expectedFaults -ne 1 -or $summary.recoveryPassed -ne 1 -or $summary.failures -ne 0 -or $summary.actualHsMessages -lt 4 -or $summary.plcEvents -lt 4 -or $summary.hsRoundTrip.count -lt 2) {throw "Missing real normal/fault/recovery evidence: $($summary|ConvertTo-Json -Depth 8 -Compress)"}
if (!$summary.resourceStart -or !$summary.resourceEnd -or !$summary.scenarioLatency.p95Ms) {throw 'Missing resource trend or p95 evidence'}
$logs=@(Get-ChildItem -LiteralPath $run.OutputDirectory -Filter events-*.jsonl -File)
if ($logs.Count -gt 1 -or ($logs | Where-Object Length -gt 512)) {throw 'Evidence retention exceeded limit'}
if ($summary.evidenceRowsRotatedOut -lt 1 -or $summary.evidenceRowsRetained -ge $summary.evidenceRows -or $summary.evidenceLogDropped -ne 0) {throw 'Expected bounded journal rotation without losing aggregate statistics.'}
$summary | ConvertTo-Json -Depth 10
# Run a short explicit stop using the already built harness; no full soak and no live endpoints.
$repo=Split-Path -Parent $PSScriptRoot
$exe=Join-Path $repo 'tools/NexaTestBench.Soak/bin/Release/net10.0/NexaTestBench.Soak.exe'
$stopOutput=Join-Path $repo ('build/testbench/artifacts/soak-stop-'+[Guid]::NewGuid().ToString('N'))
$info=[Diagnostics.ProcessStartInfo]::new($exe)
$info.Arguments='"'+$stopOutput+'" 90 0 0 512 1'
$info.UseShellExecute=$false;$info.CreateNoWindow=$true
$info.RedirectStandardOutput=$true;$info.RedirectStandardError=$true
$process=[Diagnostics.Process]::Start($info)
try {
    $out=$process.StandardOutput.ReadToEndAsync();$err=$process.StandardError.ReadToEndAsync()
    $clock=[Diagnostics.Stopwatch]::StartNew()
    while (!(Test-Path -LiteralPath $stopOutput) -and !$process.HasExited -and $clock.Elapsed.TotalSeconds -lt 10) {Start-Sleep -Milliseconds 100}
    if (!(Test-Path -LiteralPath $stopOutput)) {throw 'Stop test never created output directory.'}
    [IO.File]::WriteAllText((Join-Path $stopOutput 'stop.request'),'stop')
    if (!$process.WaitForExit(45000)) { $process.Kill();throw 'Soak stop timed out.' }
    $stopped=Get-Content (Join-Path $stopOutput 'summary.json') -Raw | ConvertFrom-Json
    if($process.ExitCode -ne 3 -or !$stopped.cancelled -or $stopped.success -or $stopped.failures -ne 0){ throw "Expected explicit non-success stop: $($stopped|ConvertTo-Json -Depth 6 -Compress)" }
    "Explicit stop verified in $([math]::Round($clock.Elapsed.TotalSeconds,2))s; exit 3, no success claim."
} finally {$process.Dispose()}
