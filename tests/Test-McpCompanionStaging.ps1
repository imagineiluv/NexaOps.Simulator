# A synthetic, offline test of the build staging task. No application is launched.
[CmdletBinding()]
param([Parameter(Mandatory)][string]$MSBuild)
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path ([IO.Path]::GetTempPath()) ('nexa-mcp-stage-' + [Guid]::NewGuid().ToString('N'))))
$target = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\tools\NexaMcpCompanions.targets'))
[void][IO.Directory]::CreateDirectory($root)
$passed = 0
function Folder($name) { $p=Join-Path $root $name; [void][IO.Directory]::CreateDirectory($p); $p }
function Write-File($folder,$name,$value) { [IO.File]::WriteAllText((Join-Path $folder $name),$value) }
function Assert-Content($folder,$name,$value) {
    if ([IO.File]::ReadAllText((Join-Path $folder $name)) -cne $value) { throw "Unexpected file: $name" }
}
function Escape($s) { [Security.SecurityElement]::Escape($s) }
function Test-Stage($kind,$source,$dest,$manifest,$shouldPass,$protected='') {
    $proj=Join-Path $root 'fixture.proj'
    $items=($source | ForEach-Object { '<Host Include="' + (Escape $_) + '" />' }) -join ''
    $refs=if ($protected) { '<DesktopRef Include="' + (Escape $protected) + '" />' } else { '' }
    @"
<Project>
  <Import Project="$(Escape $target)" />
  <ItemGroup>$items$refs</ItemGroup>
  <Target Name="Test">
    <NexaStageMcpCompanions Outputs="@(Host)" Destination="$(Escape $dest)" Kind="$kind" Manifest="$(Escape $manifest)" DesktopReferences="@(DesktopRef)" />
  </Target>
</Project>
"@ | Set-Content -LiteralPath $proj -Encoding UTF8
    $log = & $MSBuild $proj /t:Test /nologo /verbosity:minimal /m:1 /nr:false 2>&1
    $ok = $LASTEXITCODE -eq 0
    if ($ok -ne $shouldPass) { $log | Out-Host; throw "Unexpected staging result: $kind" }
    $script:passed++
}
try {
    $plc=Folder 'plc'; $secs=Folder 'secs'; $desktop=Folder 'desktop'; $obj=Folder 'obj'
    $manifest=Join-Path $obj 'legacy.txt'
    foreach ($pair in @(@($plc,'NexaEmulator.Console'),@($secs,'NexaSimulator.Console'))) {
        Write-File $pair[0] ($pair[1]+'.exe') $pair[1]
        Write-File $pair[0] ($pair[1]+'.exe.config') 'config'
        Write-File $pair[0] 'Shared.dll' 'v1'
    }
    $sources=@((Join-Path $plc 'NexaEmulator.Console.exe'),(Join-Path $secs 'NexaSimulator.Console.exe'))
    Test-Stage Legacy $sources $desktop $manifest $true
    Assert-Content $desktop 'NexaEmulator.Console.exe' 'NexaEmulator.Console'
    Assert-Content $desktop 'NexaSimulator.Console.exe.config' 'config'
    Write-File $desktop 'customer.yaml' 'preserve'
    Write-File $plc 'Shared.dll' 'v2'; Write-File $secs 'Shared.dll' 'v2'
    Test-Stage Legacy $sources $desktop $manifest $true
    Assert-Content $desktop 'Shared.dll' 'v2'
    Write-File $secs 'Shared.dll' 'conflict'
    Test-Stage Legacy $sources $desktop $manifest $false
    Assert-Content $desktop 'Shared.dll' 'v2'
    Write-File $secs 'Shared.dll' 'v2'
    Write-File $desktop 'Shared.dll' 'manual edit'
    Test-Stage Legacy $sources $desktop $manifest $false
    Assert-Content $desktop 'Shared.dll' 'manual edit'
    Assert-Content $desktop 'customer.yaml' 'preserve'
    # A desktop dependency already present in its own output cannot be replaced by another host.
    $desktop2=Folder 'desktop2'
    Write-File $desktop2 'Shared.dll' 'desktop version'
    Test-Stage Legacy $sources $desktop2 (Join-Path $obj 'legacy2.txt') $false (Join-Path $desktop2 'Shared.dll')
    Assert-Content $desktop2 'Shared.dll' 'desktop version'
    $tb=Folder 'cli'; $tbDesktop=Folder 'tbdesktop'; $tbManifest=Join-Path $obj 'tb.txt'
    foreach ($f in @('NexaTestBench.Cli.exe','NexaTestBench.Cli.dll','NexaTestBench.Cli.deps.json','NexaTestBench.Cli.runtimeconfig.json','NexaTestBench.Mcp.v1')) { Write-File $tb $f $f }
    Test-Stage TestBench @((Join-Path $tb 'NexaTestBench.Cli.dll')) $tbDesktop $tbManifest $true
    Assert-Content $tbDesktop 'NexaTestBench.Mcp.v1' 'NexaTestBench.Mcp.v1'
    Write-File $tb 'NexaTestBench.Mcp.v1' 'not a marker'
    Test-Stage TestBench @((Join-Path $tb 'NexaTestBench.Cli.dll')) $tbDesktop $tbManifest $false
    Assert-Content $tbDesktop 'NexaTestBench.Mcp.v1' 'NexaTestBench.Mcp.v1'
    "MCP companion staging: $passed checks passed."
} finally {
    # Delete only this test's unique temporary path, never a configured output.
    $item=Get-Item -LiteralPath $root -ErrorAction Stop
    if ($item.FullName -eq $root -and $item.Name -like 'nexa-mcp-stage-*' -and -not ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        Remove-Item -LiteralPath $item.FullName -Recurse -Force
    }
}
