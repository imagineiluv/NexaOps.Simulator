# Reproducible cross-application PLC parity: the emulator core and TestBench as
# separate .NET Framework 4.8 processes. No real device, no live endpoints.
param([switch]$AlreadyBuilt)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
if(!$AlreadyBuilt){
    & (Join-Path $PSScriptRoot 'Build-TestBench.ps1') -Vs2019Check -Project 'tools/NexaEmulator.PlcParityPeer/NexaEmulator.PlcParityPeer.csproj','tools/NexaTestBench.PlcParity/NexaTestBench.PlcParity.csproj'
}
$peer=Join-Path $repo 'tools/NexaEmulator.PlcParityPeer/bin/Release/NexaEmulator.PlcParityPeer.exe'
& (Join-Path $repo 'tools/NexaTestBench.PlcParity/bin/Release/NexaTestBench.PlcParity.exe') $peer (Join-Path $repo 'samples/EQ01_PLC_MAP.xml') (Join-Path $repo 'samples/IOConfig.json')
if($LASTEXITCODE){throw 'Cross-application PLC parity failed.'}
