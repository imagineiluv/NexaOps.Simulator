# Builds only the given projects with MSBuild. The whole solution and its tests: .\build.ps1
param(
    [string[]]$Project=@('src/NexaTestBench.Desktop/NexaTestBench.Desktop.csproj','src/NexaTestBench.Console/NexaTestBench.Console.csproj'),
    [ValidateSet('Debug','Release')][string]$Configuration='Release',
    # Compile with the Visual Studio 2019 compiler (Roslyn 3.11).
    [switch]$Vs2019Check
)
$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$vswhere=Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
$msbuild=& $vswhere -latest -prerelease -products '*' -requires Microsoft.Component.MSBuild -find 'MSBuild\**\Bin\MSBuild.exe' | Select-Object -First 1
if(!$msbuild){throw 'MSBuild (Visual Studio 2019 16.8 or later) is required.'}
foreach($item in $Project){
    & $msbuild (Join-Path $repo $item) -restore -t:Rebuild "-p:Configuration=$Configuration" "-p:Vs2019Compiler=$([bool]$Vs2019Check)" -m:1 -nologo -v:minimal | Out-Host
    if($LASTEXITCODE){throw "Build failed: $item"}
}
