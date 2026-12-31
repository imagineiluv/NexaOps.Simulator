[CmdletBinding()]
param(
    [ValidateRange(1,604800)][int]$DurationSeconds=90,
    [ValidateRange(0,2147483647)][int]$MaxIterations=3,
    [ValidateScript({$_ -eq 0 -or $_ -ge 2})][int]$FaultEvery=2,
    [ValidateRange(512,16777216)][int]$SegmentBytes=1048576,
    [ValidateRange(1,64)][int]$RetentionSegments=8
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$build=Join-Path $repo 'build/testbench'
[void][IO.Directory]::CreateDirectory($build)
Push-Location -LiteralPath $build
try{
    & (Join-Path $PSScriptRoot 'Build-TestBench.ps1') -Vs2019Check -Project 'tools/NexaTestBench.Soak/NexaTestBench.Soak.csproj'
    $artifactRoot=Join-Path $build 'artifacts'
    [void][IO.Directory]::CreateDirectory($artifactRoot)
    $output=Join-Path $artifactRoot ("soak-"+(Get-Date -Format 'yyyyMMddHHmmss')+"-"+[Guid]::NewGuid().ToString('N').Substring(0,8))
    Write-Host "Output: $output (stop with Ctrl+C or create stop.request in this directory)"
    $exe=Join-Path $repo 'tools/NexaTestBench.Soak/bin/Release/NexaTestBench.Soak.exe'
    $revision=(git -C $repo rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') {throw 'Cannot record source revision.'}
    $dirty=[bool](git -C $repo status --porcelain --untracked-files=normal)
    $metadata=[ordered]@{
        schema='nexa-testbench-soak-provenance/1'; sourceCommit=$revision; sourceModified=$dirty;
        workflowSha256=(Get-FileHash -LiteralPath (Join-Path $repo 'lib/NexaFramework/NexaFramework.Workflow.dll') -Algorithm SHA256).Hash;
        gemSha256=(Get-FileHash -LiteralPath (Join-Path $repo 'lib/NexaGEM/NexaGEM.SecsCore.dll') -Algorithm SHA256).Hash;
        fixtureSha256=(Get-FileHash -LiteralPath (Join-Path $repo 'samples/testbench/client-plc-tc-demo.json') -Algorithm SHA256).Hash;
        harnessSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash;
        requestedSeconds=$DurationSeconds; maxIterations=$MaxIterations; faultEvery=$FaultEvery; segmentBytes=$SegmentBytes; retentionSegments=$RetentionSegments
    }
    & $exe $output $DurationSeconds $MaxIterations $FaultEvery $SegmentBytes $RetentionSegments | Out-Host
    $exit=$LASTEXITCODE
    if (Test-Path -LiteralPath $output -PathType Container) { $metadata['exitCode']=$exit; $metadata | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'provenance.json') -Encoding UTF8 }
    if($exit -ne 0){throw "Soak returned exit $exit; inspect $output/summary.json (3 = operator stop, not success)."}
    [pscustomobject]@{OutputDirectory=$output; ExitCode=$exit}
}finally{Pop-Location}
