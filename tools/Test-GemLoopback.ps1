<#
.SYNOPSIS
  Independent raw TCP HSMS alarm-recovery acceptance runner for a LOCAL synthetic GEM equipment server.
.DESCRIPTION
  Uses handcrafted network bytes, not NexaGEM, NexaSimulator, or any SECS library.
  Start the agreed synthetic equipment fixture on a dedicated loopback port separately.
  The fixture must generate its own test-only alarm sequence. Plan declares expected alarm
  direction and ACK disposition. RECONNECT closes the synthetic socket, selects again, and
  repeats Establish Communications. This script issues no equipment command or alarm trigger.
.EXAMPLE
  .\tools\Test-GemLoopback.ps1 -FixtureConfirmed -Port 36123 -DeviceId 3 -AlarmId 42 -Plan SET_REJECT,RECONNECT,SET_MALFORMED,RECONNECT,SET_ACK,CLEAR_ACK
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][switch]$FixtureConfirmed,
    [Parameter(Mandatory=$true)][ValidateRange(1024,65535)][int]$Port,
    [Parameter(Mandatory=$true)][ValidateRange(0,32767)][int]$DeviceId,
    [Parameter(Mandatory=$true)][ValidateRange(0,4294967295)][long]$AlarmId,
    [Parameter(Mandatory=$true)]
    [ValidateSet('SET_ACK','SET_REJECT','SET_MALFORMED','CLEAR_ACK','CLEAR_REJECT','CLEAR_MALFORMED','RECONNECT')]
    [string[]]$Plan,
    [ValidateRange(-1,65535)][int]$ControlSessionId = -1,
    [ValidateRange(1,120)][int]$TimeoutSeconds = 15,
    [ValidateRange(0,10)][int]$ReconnectDelaySeconds = 1,
    [string]$AlarmText,
    [string]$ExpectedModel,
    [string]$ExpectedRevision,
    [switch]$ExactAlarmFields,
    [ValidateRange(100,5000)][int]$QuietAfterNegativeMilliseconds = 750
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $FixtureConfirmed) { throw 'Use only a dedicated synthetic fixture; pass -FixtureConfirmed.' }
if ($Plan.Count -eq 0 -or $Plan[0] -eq 'RECONNECT') { throw 'Plan must begin with an expected alarm.' }
if ($ControlSessionId -lt 0) { $ControlSessionId = $DeviceId }
if ($PSBoundParameters.ContainsKey('ExpectedModel') -xor $PSBoundParameters.ContainsKey('ExpectedRevision')) { throw 'Provide both model and revision expectations together.' }
$modelProvided=$PSBoundParameters.ContainsKey('ExpectedModel')
$script:sequence = [uint32]0x24010000
$script:epoch = 0
$observations = [System.Collections.Generic.List[object]]::new()

function Assert-True([bool]$Condition, [string]$Message) {
    if (-not $Condition) { throw $Message }
}
function Next-SystemBytes {
    $script:sequence = [uint32]($script:sequence + 1)
    return $script:sequence
}
function Read-U32([byte[]]$Bytes, [int]$Offset) {
    return [uint32](([uint64]$Bytes[$Offset]*16777216) + ([uint64]$Bytes[$Offset+1]*65536) +
        ([uint64]$Bytes[$Offset+2]*256) + $Bytes[$Offset+3])
}
function Write-U32([byte[]]$Bytes, [int]$Offset, [uint32]$Value) {
    $Bytes[$Offset] = [byte](($Value -shr 24) -band 255)
    $Bytes[$Offset+1] = [byte](($Value -shr 16) -band 255)
    $Bytes[$Offset+2] = [byte](($Value -shr 8) -band 255)
    $Bytes[$Offset+3] = [byte]($Value -band 255)
}
function Read-Exact([System.Net.Sockets.NetworkStream]$Stream, [int]$Count, [datetime]$Deadline) {
    $bytes = New-Object byte[] $Count
    $offset = 0
    while ($offset -lt $Count) {
        $remaining = ($Deadline - [DateTime]::UtcNow).TotalMilliseconds
        if ($remaining -le 0) { throw 'Timed out waiting for a complete HSMS frame.' }
        $Stream.ReadTimeout = [Math]::Max(1,[int][Math]::Ceiling($remaining))
        $got = $Stream.Read($bytes,$offset,$Count-$offset)
        if ($got -eq 0) { throw 'Fixture disconnected during frame read.' }
        $offset += $got
    }
    return ,$bytes
}
function Read-Hsms([System.Net.Sockets.NetworkStream]$Stream, [datetime]$Deadline) {
    [byte[]]$prefix = Read-Exact $Stream 4 $Deadline
    $size = Read-U32 $prefix 0
    Assert-True ($size -ge 10 -and $size -le 65536) "Invalid HSMS frame length: $size"
    [byte[]]$header = Read-Exact $Stream 10 $Deadline
    [byte[]]$body = Read-Exact $Stream ([int]$size - 10) $Deadline
    return [pscustomobject]@{
        SessionId = [int]$header[0]*256+$header[1]; B2 = $header[2]; B3 = $header[3]
        Stream = [int]($header[2] -band 0x7f); Function = [int]$header[3]
        W = (($header[2] -band 0x80) -ne 0); PType = $header[4]; SType = $header[5]
        SB = (Read-U32 $header 6); Body = $body
    }
}
function Write-Hsms([System.Net.Sockets.NetworkStream]$Stream,[int]$SessionId,
    [byte]$B2,[byte]$B3,[byte]$SType,[uint32]$SB,[byte[]]$Body) {
    $size = 10 + $Body.Length
    $bytes = New-Object byte[] (4+$size)
    Write-U32 $bytes 0 ([uint32]$size)
    $bytes[4] = [byte](($SessionId -shr 8) -band 255); $bytes[5] = [byte]($SessionId -band 255)
    $bytes[6] = $B2; $bytes[7] = $B3; $bytes[8] = 0; $bytes[9] = $SType
    Write-U32 $bytes 10 $SB
    [Array]::Copy($Body,0,$bytes,14,$Body.Length)
    $Stream.WriteTimeout = $TimeoutSeconds * 1000
    $Stream.Write($bytes,0,$bytes.Length)
    $Stream.Flush()
}
function Read-Data([System.Net.Sockets.NetworkStream]$Stream) {
    $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    while ($true) {
        $frame = Read-Hsms $Stream $deadline
        Assert-True ($frame.PType -eq 0) 'Invalid PType.'
        if ($frame.SType -eq 0) {
            Assert-True ($frame.SessionId -eq $DeviceId) 'Unexpected data DeviceId.'
            return $frame
        }
        if ($frame.SType -eq 5) {
            Assert-True ($frame.Body.Length -eq 0 -and $frame.B2 -eq 0 -and $frame.B3 -eq 0 -and
                $frame.SessionId -eq $ControlSessionId) 'Malformed Linktest.req.'
            Write-Hsms $Stream $frame.SessionId 0 0 6 $frame.SB ([byte[]]@())
            continue
        }
        throw "Unexpected HSMS control SType=$($frame.SType)."
    }
}
# Minimal independent SECS-II reader: L, B, A, U1/U2/U4/U8 only.
function Read-Item([byte[]]$Body,[ref]$Cursor,[int]$Depth=0) {
    Assert-True ($Depth -le 6 -and $Cursor.Value -lt $Body.Length) 'Invalid SECS-II item.'
    $header = $Body[$Cursor.Value]; $Cursor.Value++
    $lengthBytes = $header -band 3
    Assert-True ($lengthBytes -ge 1 -and $lengthBytes -le 3 -and
        $Cursor.Value + $lengthBytes -le $Body.Length) 'Invalid/truncated SECS-II length.'
    $length = 0
    for ($i=0; $i -lt $lengthBytes; $i++) {
        $length = ($length -shl 8) -bor $Body[$Cursor.Value]; $Cursor.Value++
    }
    $format = $header -band 0xfc
    if ($format -eq 0) {
        Assert-True ($length -le 100) 'Unexpected oversized list.'
        $children = [System.Collections.Generic.List[object]]::new()
        for ($i=0; $i -lt $length; $i++) { $children.Add((Read-Item $Body $Cursor ($Depth+1))) }
        return [pscustomobject]@{ Format=$format; Children=$children.ToArray(); Data=[byte[]]@() }
    }
    Assert-True ($format -in @(0x20,0x40,0xA4,0xA8,0xB0,0xA0)) "Unsupported fixture item format: $format"
    Assert-True ($Cursor.Value+$length -le $Body.Length) 'Truncated item data.'
    $data = New-Object byte[] $length
    [Array]::Copy($Body,$Cursor.Value,$data,0,$length); $Cursor.Value += $length
    return [pscustomobject]@{ Format=$format; Children=@(); Data=$data }
}
function Parse-Root([byte[]]$Body) {
    $cursor=0
    $item=Read-Item $Body ([ref]$cursor)
    Assert-True ($cursor -eq $Body.Length) 'Unexpected trailing SECS-II bytes.'
    return $item
}
function Parse-Unsigned($Item) {
    $widths=@{164=1;168=2;176=4;160=8}
    Assert-True ($widths.ContainsKey([int]$Item.Format)) 'ALID is not unsigned integral.'
    Assert-True ($Item.Data.Length -eq $widths[[int]$Item.Format]) 'ALID must contain one value.'
    [uint64]$value=0
    foreach($byte in $Item.Data) { $value=($value -shl 8) -bor [uint64]$byte }
    return $value
}
function Connect-Loopback {
    $deadline=[DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
    $last=$null
    do {
        $c=[System.Net.Sockets.TcpClient]::new([System.Net.Sockets.AddressFamily]::InterNetwork)
        try {
            # Address cannot be changed or redirected by DNS.
            $connecting=$c.BeginConnect([System.Net.IPAddress]::Loopback,$Port,$null,$null)
            $handle=$connecting.AsyncWaitHandle
            try {
                $remaining=[Math]::Max(1,[int][Math]::Ceiling(($deadline-[DateTime]::UtcNow).TotalMilliseconds))
                if(-not $handle.WaitOne($remaining)){throw 'Loopback connect timed out.'}
                $c.EndConnect($connecting)
            } finally { $handle.Close() }
            $c.NoDelay=$true
            return $c
        } catch {
            $last=$_
            $c.Dispose()
            Start-Sleep -Milliseconds 100
        }
    } while([DateTime]::UtcNow -lt $deadline)
    throw "Synthetic loopback fixture did not accept TCP: $last"
}
function Open-Fixture {
    $c=Connect-Loopback
    try {
        $stream=$c.GetStream(); $sb=Next-SystemBytes
        Write-Hsms $stream $ControlSessionId 0 0 1 $sb ([byte[]]@())
        $selected=Read-Hsms $stream ([DateTime]::UtcNow.AddSeconds($TimeoutSeconds))
        Assert-True ($selected.SType -eq 2 -and $selected.PType -eq 0 -and $selected.Body.Length -eq 0 -and
            $selected.SessionId -eq $ControlSessionId -and $selected.B2 -eq 0 -and
            $selected.B3 -eq 0 -and $selected.SB -eq $sb) 'Select response failed exact correlation/status.'
        $script:epoch++
        $sb=Next-SystemBytes
        Write-Hsms $stream $DeviceId 0x81 13 0 $sb ([byte[]]@(0x01,0))
        $established=Read-Data $stream
        Assert-True ($established.Stream -eq 1 -and $established.Function -eq 14 -and
            -not $established.W -and $established.SB -eq $sb) 'Expected exact correlated S1F14.'
        $item=Parse-Root $established.Body
        Assert-True ($item.Format -eq 0 -and $item.Children.Length -eq 2) 'S1F14 must be L[2].'
        $ack=$item.Children[0]; $details=$item.Children[1]
        Assert-True ($ack.Format -eq 0x20 -and $ack.Data.Length -eq 1 -and $ack.Data[0] -eq 0) 'COMMACK is not B[1] zero.'
        Assert-True ($details.Format -eq 0 -and ($details.Children.Length -eq 0 -or
            ($details.Children.Length -eq 2 -and $details.Children[0].Format -eq 0x40 -and $details.Children[1].Format -eq 0x40))) 'Malformed S1F14 model/revision list.'
        if($modelProvided){
            Assert-True ($details.Children.Length -eq 2 -and
                [Text.Encoding]::ASCII.GetString($details.Children[0].Data) -ceq $ExpectedModel -and
                [Text.Encoding]::ASCII.GetString($details.Children[1].Data) -ceq $ExpectedRevision) 'S1F14 model/software revision differs from the fixture.'
        }
        Write-Host "Connection $($script:epoch): Selected, exact S1F14; COMMACK=0"
        return $c
    } catch { $c.Dispose(); throw }
}
$client=$null
try {
    $client=Open-Fixture
    foreach($step in $Plan) {
        if($step -eq 'RECONNECT') {
            $client.Dispose(); $client=$null
            Start-Sleep -Seconds $ReconnectDelaySeconds
            $client=Open-Fixture
            continue
        }
        $stream=$client.GetStream(); $message=Read-Data $stream
        Assert-True ($message.Stream -eq 5 -and $message.Function -eq 1 -and $message.W) "Expected S5F1 W for $step."
        $item=Parse-Root $message.Body
        Assert-True ($item.Format -eq 0 -and $item.Children.Length -eq 3) 'S5F1 must be L[3].'
        $code=$item.Children[0]; $text=$item.Children[2]
        Assert-True ($code.Format -eq 0x20 -and $code.Data.Length -eq 1) 'ALCD must be one B value.'
        Assert-True ($text.Format -eq 0x40) 'ALTX must be ASCII.'
        $actualId=Parse-Unsigned $item.Children[1]
        Assert-True ($actualId -eq [uint64]$AlarmId) "Unexpected ALID: $actualId"
        if($PSBoundParameters.ContainsKey('AlarmText')){
            Assert-True ([Text.Encoding]::ASCII.GetString($text.Data) -ceq $AlarmText) 'ALTX differs from fixture expectation.'
        }
        $direction=if(($code.Data[0] -band 0x80) -ne 0){'SET'}else{'CLEAR'}
        $expected,$disposition=$step.Split('_')
        Assert-True ($direction -eq $expected) "Expected $expected ALID=$AlarmId; got $direction."
        if($ExactAlarmFields){
            $expectedCode=if($expected -eq 'SET'){0x80}else{0}
            Assert-True ($code.Data[0] -eq $expectedCode -and $item.Children[1].Format -eq 0xB0) 'ALCD or ALID wire format differs from the seeded fixture.'
        }
        [byte[]]$replyBody=switch($disposition){
            'ACK' {@(0x21,1,0)}
            'REJECT' {@(0x21,1,1)}
            'MALFORMED' {@(0xA5,1,0)} # U1 zero is not B[1] ACKC5.
        }
        Write-Hsms $stream $DeviceId 5 2 0 $message.SB $replyBody
        $observations.Add([pscustomobject]@{
            Epoch=$script:epoch; DeviceId=$message.SessionId; SystemBytes=('{0:X8}' -f $message.SB);
            AlarmId=$actualId; Direction=$direction; Reply=$disposition
        })
        Write-Host "Connection $($script:epoch): $direction ALID=$actualId, SB=$('{0:X8}' -f $message.SB), S5F2 $disposition"
        if($disposition -ne 'ACK'){
            # Do not confuse rejection with immediate socket loss. Observe a bounded period
            # after the actual negative reply before any scheduled RECONNECT.
            $quietDeadline=[DateTime]::UtcNow.AddMilliseconds($QuietAfterNegativeMilliseconds)
            while([DateTime]::UtcNow -lt $quietDeadline){
                if($client.Client.Poll(0,[System.Net.Sockets.SelectMode]::SelectRead)){
                    Assert-True ($client.Client.Available -gt 0) 'Fixture disconnected after negative ACK before recovery observation.'
                    $unexpected=Read-Hsms $stream $quietDeadline
                    if($unexpected.SType -eq 5 -and $unexpected.PType -eq 0 -and $unexpected.B2 -eq 0 -and
                        $unexpected.B3 -eq 0 -and $unexpected.Body.Length -eq 0 -and $unexpected.SessionId -eq $ControlSessionId){
                        Write-Hsms $stream $unexpected.SessionId 0 0 6 $unexpected.SB ([byte[]]@())
                    } else { throw 'Unexpected frame after negative acknowledgement: replay must stop at the retained head.' }
                }
                Start-Sleep -Milliseconds 20
            }
            Write-Host "Negative ACK: no replay advancement for $QuietAfterNegativeMilliseconds ms."
        }
    }
    Start-Sleep -Milliseconds 500 # let the last ACK arrive before local socket disposal.
    Write-Host "PASS: $($observations.Count) expected alarm frames independently observed; no production commands issued."
    $observations.ToArray() | ConvertTo-Json -Depth 3
} finally { if($null -ne $client){$client.Dispose()} }
