param([switch]$IncludeLegacyWinForms)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$build = Join-Path $repo 'build/testbench'
Set-Location -LiteralPath $build
$dotnet = @('dotnet', "$env:USERPROFILE\.dotnet\dotnet.exe") | Where-Object { (Get-Command $_ -ErrorAction SilentlyContinue) -and ((& $_ --list-sdks) -match '^10\.') } | Select-Object -First 1
if (-not $dotnet) { throw '.NET 10 SDK is required for TestBench.' }
$package='private/packages/NexaGEM.Aggregate.0.1.0-local.20261215.nupkg'
if (-not (Test-Path -LiteralPath $package)) { throw 'Authorized private package input required. See build/testbench/README.md.' }
if ((Get-FileHash -LiteralPath $package -Algorithm SHA256).Hash -ne 'FDD523F473736B9641AE7A2F710E9BB66CBFE69D6073C8A9C821389E81CCE7DD') { throw 'Unexpected GEM package hash.' }
$commit=git rev-parse --short HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify TestBench source revision.' }
if (git status --porcelain --untracked-files=no) { $commit += '.modified' }
$version=([xml](Get-Content Directory.Build.props -Encoding UTF8)).SelectSingleNode('//Version').InnerText
$artifactRoot=Join-Path $build 'artifacts'
New-Item -ItemType Directory -Force -Path $artifactRoot | Out-Null
$root=(Resolve-Path -LiteralPath $artifactRoot).Path
$name="NexaTestBench-$version-$commit-$(Get-Date -Format yyyyMMddHHmmss)-$([Guid]::NewGuid().ToString('N').Substring(0,8))"
$folder=Join-Path $root $name; $zip=Join-Path $root "$name.zip"
if ((Test-Path -LiteralPath $folder) -or (Test-Path -LiteralPath $zip)) { throw 'Package target already exists.' }
New-Item -ItemType Directory -Path $folder | Out-Null
$projects=@('Wpf','Cli'); if($IncludeLegacyWinForms){$projects+='WinForms'}
foreach ($project in $projects) {
    & $dotnet publish (Join-Path $repo "src/NexaTestBench.$project") -c Release -r win-x64 --self-contained true -o $folder -m:1 "-p:RestoreConfigFile=$(Join-Path $build 'nuget.config')" -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=none -p:DebugSymbols=false -p:NuGetLockFilePath=obj\publish.lock.json "-p:InformationalVersion=$version+$commit"
    if ($LASTEXITCODE -ne 0) { throw "Publish failed: $project" }
}
foreach ($file in @('NexaTestBench.Wpf.exe','NexaTestBench.Cli.exe','NexaTestBench.Mcp.v1')) { if (-not (Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)) { throw "Package missing $file" } }
if ([IO.File]::ReadAllText((Join-Path $folder 'NexaTestBench.Mcp.v1')).Trim() -ne 'NexaTestBench.Mcp.v1') { throw 'Invalid MCP marker.' }
Copy-Item -LiteralPath (Join-Path $repo 'docs/testbench/OFFLINE-QUICKSTART.md') -Destination (Join-Path $folder 'README.md')
$guideDir=Join-Path $folder 'docs/testbench'
New-Item -ItemType Directory -Force -Path $guideDir | Out-Null
Get-ChildItem -LiteralPath (Join-Path $repo 'docs/testbench') -File -Filter '*.md' | ForEach-Object {
    Copy-Item -LiteralPath $_.FullName -Destination $guideDir
}
Copy-Item -LiteralPath (Join-Path $repo 'docs/testbench/OPERATIONS.md') -Destination $folder
if (!(Test-Path -LiteralPath (Join-Path $folder 'profiles/client-plc-tc-demo.json') -PathType Leaf)) { throw 'Package missing client demo profile.' }
Copy-Item -LiteralPath (Join-Path $repo 'samples/testbench/client-plc-tc-demo.md') -Destination (Join-Path $folder 'profiles')
if (!(Test-Path -LiteralPath (Join-Path $folder 'profiles/client-plc-tc-extended-demo.json') -PathType Leaf)) { throw 'Package missing extended client demo profile.' }
Copy-Item -LiteralPath (Join-Path $repo 'samples/testbench/client-plc-tc-extended-demo.md') -Destination (Join-Path $folder 'profiles')
$inventory=Get-ChildItem -LiteralPath $folder -File -Recurse | Sort-Object FullName | ForEach-Object { [pscustomobject]@{ path=$_.FullName.Substring($folder.Length+1).Replace('\','/'); bytes=$_.Length; sha256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash } }
$inventory | ConvertTo-Json -Depth 3 | Set-Content -LiteralPath (Join-Path $folder 'testbench-manifest.json') -Encoding UTF8
$verified = & (Join-Path $PSScriptRoot 'Verify-TestBenchInstallation.ps1') -PackageFolder $folder
"Manifest SHA256 $($verified.manifestSha256) (share via authorized independent channel)"
Compress-Archive -LiteralPath $folder -DestinationPath $zip
"Local TestBench package: $zip"
"SHA256 $((Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash)"
'Contains licensed runtime components; distribute only under the applicable authorization.'
