# Reproducible cross-application PLC parity: exact native legacy .NET48/VS2019
# compiled core and modern TestBench. No real device, no live endpoints.
param([switch]$LegacyAlreadyBuilt)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild=& $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if(!$msbuild){throw 'Native MSBuild not installed.'}
$legacy=Join-Path $repo 'tools/NexaEmulator.PlcParityPeer/bin/Release/NexaEmulator.PlcParityPeer.exe'
if(!$LegacyAlreadyBuilt){
    $project=Join-Path $repo 'tools/NexaEmulator.PlcParityPeer/NexaEmulator.PlcParityPeer.csproj'
    & $msbuild $project -t:Restore -p:Configuration=Release -p:Vs2019Compiler=true -m:1 -nologo -v:minimal
    if($LASTEXITCODE){throw 'Legacy restore failed.'}
    & $msbuild $project -t:Rebuild -p:Configuration=Release -p:Vs2019Compiler=true -m:1 -nologo -v:minimal
    if($LASTEXITCODE){throw 'Legacy VS2019 compile failed.'}
}
$build=Join-Path $repo 'build/testbench'
Push-Location -LiteralPath $build
try{
    $dotnet=@("$env:USERPROFILE\.dotnet\dotnet.exe",'dotnet')|Where-Object {(Get-Command $_ -ErrorAction SilentlyContinue) -and ((& $_ --list-sdks) -match '^10\.')}|Select-Object -First 1
    if(!$dotnet){throw '.NET 10 SDK required.'}
    $project=Join-Path $repo 'tools/NexaTestBench.PlcParity/NexaTestBench.PlcParity.csproj'
    & $dotnet build $project -c Release -m:1 "-p:RestoreConfigFile=$(Join-Path $build 'nuget.config')"
    if($LASTEXITCODE){throw 'Modern parity fixture build failed.'}
    & $dotnet (Join-Path $repo 'tools/NexaTestBench.PlcParity/bin/Release/net10.0/NexaTestBench.PlcParity.dll') $legacy (Join-Path $repo 'samples/EQ01_PLC_MAP.xml') (Join-Path $repo 'samples/IOConfig.json')
    if($LASTEXITCODE){throw 'Cross-application PLC parity failed.'}
}finally{Pop-Location}
