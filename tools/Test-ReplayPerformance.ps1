param(
    [Parameter(Mandatory=$true)][switch]$ConfirmSynthetic,
    [ValidateRange(1,100)][int]$Cycles=50,
    [string]$CoreBin=(Join-Path $PSScriptRoot '..\src\NexaSimulator.Core\bin\Release'),
    [string]$ConsoleConfig=(Join-Path $PSScriptRoot '..\src\NexaSimulator.Console\bin\Release\NexaSimulator.Console.exe.config')
)
$ErrorActionPreference='Stop'
if (!$ConfirmSynthetic) { throw 'Only synthetic receipt and log data may be benchmarked.' }
$core=(Resolve-Path -LiteralPath $CoreBin).Path
$config=(Resolve-Path -LiteralPath $ConsoleConfig).Path
$run=Join-Path ([IO.Path]::GetTempPath()) ('NexaSimulator-Bench-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
Get-ChildItem -LiteralPath $core -Filter '*.dll' | Copy-Item -Destination $run
Copy-Item -LiteralPath $config -Destination (Join-Path $run 'Bench.exe.config')
$vs=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$csc=& $vs -latest -products '*' -find 'MSBuild\**\Bin\Roslyn\csc.exe' | Select-Object -First 1
if(!$csc){throw 'Visual Studio Roslyn compiler is required.'}
Push-Location $run
try {
    & $csc /nologo /optimize+ /out:Bench.exe /r:NexaSimulator.Core.dll /r:NexaGEM.Abstractions.dll /r:System.Text.Json.dll /r:System.Memory.dll (Join-Path $PSScriptRoot 'ReplayPerformanceBench.cs')
    if($LASTEXITCODE -ne 0) { throw "Benchmark compilation failed: $LASTEXITCODE" }
    foreach($size in 1000,10000) {
        & .\Bench.exe $size $Cycles
        if($LASTEXITCODE -ne 0){throw "Benchmark failed: $LASTEXITCODE"}
    }
    Write-Host "Synthetic run evidence only: $run"
} finally { Pop-Location }
