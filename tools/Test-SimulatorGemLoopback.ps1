param(
    [Parameter(Mandatory = $true)][ValidateRange(1024,65535)][int]$Port,
    [Parameter(Mandatory = $true)][switch]$SyntheticFixture,
    [ValidatePattern("^[0-9a-fA-F]{7,40}$")][string]$ExpectedRevision = "f1b837b",
    [string]$SimulatorExe = (Join-Path $PSScriptRoot '..\src\NexaSimulator.Console\bin\Release\NexaSimulator.Console.exe')
)
$ErrorActionPreference = 'Stop'
if (!$SyntheticFixture) { throw 'Only a dedicated synthetic fixture on 127.0.0.1 is allowed.' }
$exe = (Resolve-Path -LiteralPath $SimulatorExe).Path
$run = Join-Path ([IO.Path]::GetTempPath()) ('NexaSimulator-GemLoopback-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $run | Out-Null
@"
secs:
  - name: SYNTHETIC_HOST
    role: host
    mode: active
    address: 127.0.0.1
    port: $Port
    deviceId: 0
    t3: 5
    t5: 1
    sendS1F13: false
    autoReply: off
    smdFile: fixture.smd
logs:
  enabled: true
  folder: logs
  keepDays: 0
remote:
  enabled: false
"@ | Set-Content -LiteralPath (Join-Path $run 'host.yaml') -Encoding utf8
@"
<?xml version="1.0" encoding="utf-8"?>
<SECSMessage>
  <Establish><Header><MessageName>Establish</MessageName><Stream>1</Stream><Function>13</Function><Direction>H-&gt;E</Direction><Wait>True</Wait><AutoReply>False</AutoReply><NoLogging>False</NoLogging></Header><DataItem><L ItemName="" Count="0" Fixed="True"/></DataItem></Establish>
  <EstablishAck><Header><MessageName>EstablishAck</MessageName><Stream>1</Stream><Function>14</Function><Direction>H&lt;-E</Direction><Wait>False</Wait><AutoReply>False</AutoReply><NoLogging>False</NoLogging></Header><DataItem><L ItemName="" Count="2" Fixed="True"><B ItemName="COMMACK" Count="1" Fixed="True">0x00</B><L ItemName="" Count="2" Fixed="True"><A ItemName="MDLN" Count="13" Fixed="True">SYNTHETIC-EQP</A><A ItemName="SOFTREV" Count="$($ExpectedRevision.Length)" Fixed="True">$ExpectedRevision</A></L></L></DataItem></EstablishAck>
  <AlarmSet><Header><MessageName>AlarmSet</MessageName><Stream>5</Stream><Function>1</Function><Direction>H&lt;-E</Direction><Wait>True</Wait><AutoReply>False</AutoReply><NoLogging>False</NoLogging></Header><DataItem><L ItemName="" Count="3" Fixed="True"><B ItemName="ALCD" Count="1" Fixed="True">0x80</B><U4 ItemName="ALID" Count="1" Fixed="True">1001</U4><A ItemName="ALTX" Count="15" Fixed="True">synthetic alarm</A></L></DataItem></AlarmSet>
  <AlarmClear><Header><MessageName>AlarmClear</MessageName><Stream>5</Stream><Function>1</Function><Direction>H&lt;-E</Direction><Wait>True</Wait><AutoReply>False</AutoReply><NoLogging>False</NoLogging></Header><DataItem><L ItemName="" Count="3" Fixed="True"><B ItemName="ALCD" Count="1" Fixed="True">0x00</B><U4 ItemName="ALID" Count="1" Fixed="True">1001</U4><A ItemName="ALTX" Count="15" Fixed="True">synthetic alarm</A></L></DataItem></AlarmClear>
  <AlarmAck><Header><MessageName>AlarmAck</MessageName><Stream>5</Stream><Function>2</Function><Direction>H-&gt;E</Direction><Wait>False</Wait><AutoReply>False</AutoReply><NoLogging>False</NoLogging></Header><DataItem><B ItemName="ACKC5" Count="1" Fixed="True">0x00</B></DataItem></AlarmAck>
</SECSMessage>
"@ | Set-Content -LiteralPath (Join-Path $run 'fixture.smd') -Encoding utf8
@"
name: synthetic GEM ordered alarms via actual Simulator host
timeout: 30s
secs:
  - wait: connected
    within: 10s
  - send: Establish
    reply: EstablishAck
    values: true
    ackCode: 0
  - receive: AlarmSet
    values: true
    answer: AlarmAck
    within: 10s
  - receive: AlarmClear
    values: true
    answer: AlarmAck
    within: 10s
"@ | Set-Content -LiteralPath (Join-Path $run 'host.expect.yaml') -Encoding utf8
Write-Host "Synthetic fixture loopback only: 127.0.0.1:$Port"
& $exe (Join-Path $run 'host.yaml') --check --strict
if ($LASTEXITCODE -ne 0) { throw "Simulator configuration check failed: $LASTEXITCODE" }
& $exe (Join-Path $run 'host.yaml') --expect (Join-Path $run 'host.expect.yaml') --report (Join-Path $run 'report.xml')
$code = $LASTEXITCODE
Write-Host "Report and synthetic frame log: $run"
if ($code -ne 0) { throw "Simulator expectation failed: $code" }
