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
Push-Location -LiteralPath $build
try{
    $dotnet=@("$env:USERPROFILE\.dotnet\dotnet.exe",'dotnet')|Where-Object {(Get-Command $_ -ErrorAction SilentlyContinue) -and ((& $_ --list-sdks) -match '^10\.') }|Select-Object -First 1
    if(!$dotnet){throw '.NET 10 SDK required for synthetic soak.'}
    $framework=Join-Path $build 'private/NexaFramework'
    $pin=(Get-Content -LiteralPath (Join-Path $build 'framework.commit') -Raw).Trim()
    if(!(Test-Path -LiteralPath $framework) -or (git -C $framework rev-parse HEAD) -ne $pin){throw 'Missing exact authorized Framework checkout.'}
    $package=Join-Path $build 'private/packages/NexaGEM.Aggregate.0.1.0-local.20261215.nupkg'
    if(!(Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne 'FDD523F473736B9641AE7A2F710E9BB66CBFE69D6073C8A9C821389E81CCE7DD'){throw 'Missing exact authorized GEM package.'}
    $project=Join-Path $repo 'tools/NexaTestBench.Soak/NexaTestBench.Soak.csproj'
    & $dotnet build $project -c Release -m:1 "-p:RestoreConfigFile=$(Join-Path $build 'nuget.config')" | Out-Host
    if($LASTEXITCODE){throw 'Soak build failed.'}
    $artifactRoot=Join-Path $build 'artifacts'
    [void][IO.Directory]::CreateDirectory($artifactRoot)
    $output=Join-Path $artifactRoot ("soak-"+(Get-Date -Format 'yyyyMMddHHmmss')+"-"+[Guid]::NewGuid().ToString('N').Substring(0,8))
    Write-Host "Output: $output (stop with Ctrl+C or create stop.request in this directory)"
    $exe=Join-Path $repo 'tools/NexaTestBench.Soak/bin/Release/net10.0/NexaTestBench.Soak.dll'
    $revision=(git -C $repo rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $revision -notmatch '^[0-9a-f]{40}$') {throw 'Cannot record source revision.'}
    $dirty=[bool](git -C $repo status --porcelain --untracked-files=normal)
    $metadata=[ordered]@{
        schema='nexa-testbench-soak-provenance/1'; sourceCommit=$revision; sourceModified=$dirty;
        frameworkCommit=$pin; gemPackageSha256=(Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash;
        fixtureSha256=(Get-FileHash -LiteralPath (Join-Path $repo 'samples/testbench/client-plc-tc-demo.json') -Algorithm SHA256).Hash;
        sdk=(& $dotnet --version|Select-Object -First 1); harnessSha256=(Get-FileHash -LiteralPath $exe -Algorithm SHA256).Hash;
        requestedSeconds=$DurationSeconds; maxIterations=$MaxIterations; faultEvery=$FaultEvery; segmentBytes=$SegmentBytes; retentionSegments=$RetentionSegments
    }
    & $dotnet $exe $output $DurationSeconds $MaxIterations $FaultEvery $SegmentBytes $RetentionSegments | Out-Host
    $exit=$LASTEXITCODE
    if (Test-Path -LiteralPath $output -PathType Container) { $metadata['exitCode']=$exit; $metadata | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $output 'provenance.json') -Encoding UTF8 }
    if($exit -ne 0){throw "Soak returned exit $exit; inspect $output/summary.json (3 = operator stop, not success)."}
    [pscustomobject]@{OutputDirectory=$output; ExitCode=$exit}
}finally{Pop-Location}
