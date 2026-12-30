param(
    [ValidateSet('Debug','Release')][string]$Configuration='Release',
    [switch]$SkipTests,
    [switch]$NoRestore,
    [string]$Filter,
    [string]$ResultsDirectory
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$build=Join-Path $repo 'build/testbench'
Push-Location -LiteralPath $build
try {
    $dotnet=@("$env:USERPROFILE\.dotnet\dotnet.exe",'dotnet') | Where-Object {
        (Get-Command $_ -ErrorAction SilentlyContinue) -and ((& $_ --list-sdks) -match '^10\.')
    } | Select-Object -First 1
    if (!$dotnet) { throw '.NET 10 SDK is required for TestBench; legacy Simulator still uses VS2019 separately.' }
    $framework=Join-Path $build 'private/NexaFramework'
    $pin=(Get-Content -LiteralPath (Join-Path $build 'framework.commit') -Raw).Trim()
    if (!(Test-Path -LiteralPath $framework) -or (git -C $framework rev-parse HEAD) -ne $pin) { throw 'Missing approved NexaFramework checkout. See build/testbench/README.md.' }
    $package=Join-Path $build 'private/packages/NexaGEM.Aggregate.0.1.0-local.20261215.nupkg'
    if (!(Test-Path -LiteralPath $package) -or (Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne 'FDD523F473736B9641AE7A2F710E9BB66CBFE69D6073C8A9C821389E81CCE7DD') { throw 'Missing or incorrect authorized GEM package.' }
    foreach ($name in 'Core','Analysis') {
        if (!(Test-Path -LiteralPath (Join-Path $build "private/src/NexaOps.Logs.$name/NexaOps.Logs.$name.csproj"))) { throw 'Missing authorized Logs source dependency.' }
    }
    $solution=Join-Path $repo 'NexaTestBench.slnx'
    $config=Join-Path $build 'nuget.config'
    if (!$NoRestore) {
        & $dotnet restore $solution --configfile $config -m:1
        if ($LASTEXITCODE) {throw 'TestBench restore failed.'}
    }
    & $dotnet build $solution -c $Configuration --no-restore -m:1
    if ($LASTEXITCODE) {throw 'TestBench build failed.'}
    if (!$SkipTests) {
        $options=@()
        if ($Filter) { $options+=@('--filter',$Filter) }
        if ($ResultsDirectory) { $options+=@('--logger','trx','--results-directory',$ResultsDirectory,'--blame-hang-timeout','5m') }
        & $dotnet test $solution -c $Configuration --no-build -m:1 @options -- RunConfiguration.MaxCpuCount=1 xUnit.MaxParallelThreads=1 xUnit.ParallelizeTestCollections=false
        if ($LASTEXITCODE) {throw 'TestBench tests failed.'}
    }
} finally {Pop-Location}
