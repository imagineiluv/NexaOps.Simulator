$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $repo
$commit=git rev-parse --short HEAD
if ($LASTEXITCODE -ne 0) { throw 'Cannot identify TestBench source revision.' }
if (git status --porcelain --untracked-files=no) { $commit += '.modified' }
$version=([xml](Get-Content Directory.Build.props -Encoding UTF8)).SelectSingleNode('//NexaVersion').InnerText
$artifactRoot=Join-Path $repo 'build/testbench/artifacts'
New-Item -ItemType Directory -Force -Path $artifactRoot | Out-Null
$root=(Resolve-Path -LiteralPath $artifactRoot).Path
$name="NexaTestBench-$version-$commit-$(Get-Date -Format yyyyMMddHHmmss)-$([Guid]::NewGuid().ToString('N').Substring(0,8))"
$folder=Join-Path $root $name; $zip=Join-Path $root "$name.zip"
if ((Test-Path -LiteralPath $folder) -or (Test-Path -LiteralPath $zip)) { throw 'Package target already exists.' }
New-Item -ItemType Directory -Path $folder | Out-Null
& (Join-Path $PSScriptRoot 'Build-TestBench.ps1')
foreach ($project in @('Desktop','Console')) {
    $output=Join-Path $repo "src/NexaTestBench.$project/bin/Release"
    foreach ($file in Get-ChildItem -LiteralPath $output -File | Where-Object { $_.Extension -in @('.exe','.dll','.config','.v1') }) {
        $target=Join-Path $folder $file.Name
        # The window and the command line share one folder, so a DLL of the same name must be the same file.
        if ((Test-Path -LiteralPath $target) -and (Get-FileHash -LiteralPath $target).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { throw "$($file.Name) differs between NexaTestBench.Desktop and NexaTestBench.Console." }
        Copy-Item -LiteralPath $file.FullName -Destination $target -Force
    }
}
Copy-Item -LiteralPath (Join-Path $repo 'src/NexaTestBench.Desktop/bin/Release/profiles') -Destination $folder -Recurse
foreach ($file in @('NexaTestBench.exe','NexaTestBench.Console.exe','NexaTestBench.Mcp.v1')) { if (-not (Test-Path -LiteralPath (Join-Path $folder $file) -PathType Leaf)) { throw "Package missing $file" } }
if ([IO.File]::ReadAllText((Join-Path $folder 'NexaTestBench.Mcp.v1')).Trim() -ne 'NexaTestBench.Mcp.v1') { throw 'Invalid MCP marker.' }
Copy-Item -LiteralPath (Join-Path $repo 'src/NexaTestBench.Runs/PDFsharp-LICENSE.txt') -Destination $folder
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
'Contains licensed components; distribute only under the applicable authorization.'
