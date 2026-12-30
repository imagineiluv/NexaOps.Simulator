<#
.SYNOPSIS
  SECS 시뮬레이터(NexaSimulator) 화면을 정해 둔 상태마다 PNG로 찍는다. 화면 품질 채점용이다.

.DESCRIPTION
  빌드한 NexaSimulator.exe를 이 PowerShell 안에 올려 창을 화면 밖에 띄우고, 창 안쪽을 그림으로 쓴다.
  자료는 레포의 SECS 예제(samples\secs, 지어낸 것)만 쓴다. 상대(호스트)는 콘솔 실행 파일이 쓰는 것과 같은 연결(SecsLink)을
  이 스크립트 안에서 띄워 127.0.0.1의 빈 포트로 붙인다. 창 배치와 기록 파일은 임시 폴더에 두고 끝나면 지운다.

  찍는 상태: 자료 없음(새 SMD), 연결 끊김(상대를 기다림, 붙었다가 끊김), 정상(주고받음), 타이머·통신 이상 칸,
  알람(형식이 다른 메시지, 답이 없어 T3 시간 초과), 조회 실패(읽지 못하는 SMD), 로그 뷰어(자료 없음, 예제 로그, 읽지 못하는 로그).

.EXAMPLE
  .\Capture-Simulator.ps1 -Out ..\round-0
  .\Capture-Simulator.ps1 -Out ..\round-0 -Theme Dark -Width 1920 -Height 1080
  .\Capture-Simulator.ps1 -Out ..\round-0 -Scale 2 -Width 1920 -Height 1080 -Only connected
#>
param(
    [Parameter(Mandatory = $true)][string]$Out,
    [ValidateSet('Light', 'Dark')][string]$Theme = 'Light',
    [int]$Width = 1280,
    [int]$Height = 800,
    # 화면 배율(1, 1.5, 2). 창 크기는 화면 크기 ÷ 배율이 된다.
    [double]$Scale = 1,
    # 이 이름의 상태만 찍는다. 없으면 모두.
    [string[]]$Only,
    # NexaSimulator.exe가 있는 폴더. 없으면 src\NexaSimulator.Desktop\bin\Release.
    [string]$Bin
)

$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..\..')).Path
if (-not $Bin) { $Bin = Join-Path $repo 'src\NexaSimulator.Desktop\bin\Release' }
$Out = (New-Item -ItemType Directory -Force $Out).FullName
. (Join-Path $PSScriptRoot 'Capture-Common.ps1')

$suffix = "{0}x{1}-{2}" -f $Width, $Height, $Theme.ToLowerInvariant()
if ($Scale -ne 1) { $suffix += "-{0}pct" -f [int]($Scale * 100) }
function Shot([string]$Name) {
    if ($Only -and $Only -notcontains $Name) { return }
    Save-Shot $script:w (Join-Path $Out "simulator-$Name-$suffix.png") $Width $Height $Scale
}

$work = Join-Path $env:TEMP ('nexa-quality-' + [guid]::NewGuid().ToString('N'))
$peer = $null
try {
    New-Item -ItemType Directory $work | Out-Null
    $samples = Join-Path $repo 'samples\secs'
    $smdPath = Join-Path $samples 'example.smd'
    $brokenSmd = Join-Path $work 'broken.smd'
    [System.IO.File]::WriteAllText($brokenSmd, '<SECSMessage><Message Name="S1F1"')
    $brokenLog = Join-Path $work 'not-a-secs-log.log'
    [System.IO.File]::WriteAllText($brokenLog, "2026-01-05 09:00:00 service started`r`n2026-01-05 09:00:01 nothing to see here`r`n")

    [void](Start-CaptureApp $Bin 'NexaSimulator.exe' $Theme)
    $layout = New-Object NexaOps.Common.Wpf.LayoutStore
    $w = New-Object NexaSimulator.Desktop.SecsWindow($layout, (Join-Path $work 'logs'), [string[]]@((Join-Path $samples 'log-formats')), $null)
    Set-CaptureWindow $w $Width $Height $Scale
    $w.AskOverride = [Func[string, System.Windows.MessageBoxResult]] { param($m) [System.Windows.MessageBoxResult]::No }
    $w.Show()
    Pump 800
    if (!$Only -or $Only -contains 'edit' -or $Only -contains 'edit-error' -or $Only -contains 'edit-body') {
        $w.FindName('RoleBox').SelectedIndex = 1
        $edit = $w.CreateSendLog($false)
        Set-CaptureWindow $edit $Width $Height $Scale
        $edit.Show()
        if ($Only -contains 'extras') {
            Pump 250
            Save-Shot $edit (Join-Path $Out "simulator-welcome-$suffix.png") $Width $Height $Scale
            $practice = [NexaSimulator.Desktop.SendLogWindow]::CreatePractice($w)
            Set-CaptureWindow $practice $Width $Height $Scale
            $practice.Show()
            $practice.Rows[0].Fields[1].Value = 'LOT010'
            Pump 250
            Save-Shot $practice (Join-Path $Out "simulator-practice-$suffix.png") $Width $Height $Scale
            $plan = $practice.CreatePreview()
            Set-CaptureWindow $plan $Width $Height $Scale
            $plan.Show()
            $plan.FindName('GridRows').SelectedIndex = 2
            Pump 250
            Save-Shot $plan (Join-Path $Out "simulator-offline-$suffix.png") $Width $Height $Scale
            $plan.Close()
            $practice.Close()
        }
        [void]$edit.Input.LoadFile((Join-Path $samples 'example-vendor.log'))
        $edit.FindName('RowGrid').SelectedIndex = 2
        $field = $edit.Rows[2].Fields[1]
        Pump 300
        $grid = $edit.FindName('FieldGrid')
        $grid.SelectedIndex = 1
        $cell = $grid.Columns[3].GetCellContent($field)
        $box = [System.Windows.Media.VisualTreeHelper]::GetChild($cell, 0)
        $box.Text = 'LOT002'
        Pump 400
        if ($field.Value -ne 'LOT002') { throw '보낼 값 편집이 반영되지 않았다.' }
        Save-Shot $edit (Join-Path $Out "simulator-edit-$suffix.png") $Width $Height $Scale
        if ($Only -contains 'extras') {
            $edit.FindName('SourceTabs').SelectedIndex = 1
            $edit.FindName('VariablesBox').Text = 'PREFIX=LOT'
            $field.Value = '{PREFIX}{SEQ:000}'
            $edit.FindName('RepeatBox').Text = '3'
            Pump 300
            Save-Shot $edit (Join-Path $Out "simulator-variables-$suffix.png") $Width $Height $Scale
            $edit.FindName('SourceTabs').SelectedIndex = 0
            $field.Value = 'LOT002'
            $formats = New-Object 'System.Collections.Generic.List[NexaSimulator.Secs.LogFormat]'
            $formats.Add([NexaSimulator.Secs.LogFormat]::Auto)
            $wizard = [NexaSimulator.Desktop.LogFormatWindow]::new([IO.File]::ReadAllText((Join-Path $samples 'example-vendor.log')), $formats)
            Set-CaptureWindow $wizard $Width $Height $Scale
            $wizard.FindName('FormatName').Text = 'Line A'
            $wizard.Show()
            Pump 400
            Save-Shot $wizard (Join-Path $Out "simulator-format-$suffix.png") $Width $Height $Scale
            $wizard.Close()
        }
        $edit.FindName('EditTabs').SelectedIndex = 1
        $edit.FindName('RepeatBox').Text = '3'
        $edit.FindName('DelayBox').Text = '1000'
        $edit.FindName('IncrementBox').IsChecked = $true
        Pump 300
        Save-Shot $edit (Join-Path $Out "simulator-edit-body-$suffix.png") $Width $Height $Scale
        $edit.FindName('EditTabs').SelectedIndex = 0
        $edit.FindName('RepeatBox').Text = '1'
        $edit.FindName('DelayBox').Text = '0'
        $edit.FindName('IncrementBox').IsChecked = $false
        $field.Value = '생산LOT'
        Pump 300
        Save-Shot $edit (Join-Path $Out "simulator-edit-error-$suffix.png") $Width $Height $Scale
        $edit.Close()
        $w.FindName('RoleBox').SelectedIndex = 0
    }
    # 테마 단추가 찍는 테마를 가리키게 한다(누른 것으로만 보이게 하고 사용자 폴더에는 기억하지 않는다).
    $loading = $w.GetType().GetField('_loading', [System.Reflection.BindingFlags]'Instance, NonPublic')
    $loading.SetValue($w, $true)
    $w.FindName($Theme + 'ThemeButton').IsChecked = $true
    [NexaOps.Common.Wpf.ThemeManager]::Apply(($Theme -eq 'Dark'), $false) # 기억하지 않는다
    $loading.SetValue($w, $false)
    $notice = $w.FindName('NoticeBar')
    $tabs = $w.FindName('Tabs')

    # ── 자료 없음: 새 SMD, 연결 안 함 ──
    Shot 'empty'

    # ── 조회 실패: 읽지 못하는 SMD ──
    [void]$w.OpenSmd($brokenSmd)
    Shot 'smd-open-failed'
    $notice.Close()

    # ── 연결 끊김 1: 연결을 시작하고 상대를 기다림 ──
    [void]$w.OpenSmd($smdPath)
    $port = Get-FreePort
    $w.FindName('PortBox').Text = "$port"
    $w.FindName('DeviceIdBox').Text = '1'
    $w.FindName('T3Box').Text = '2'
    [void]$w.StartSession()
    Pump 800
    $notice.Close()
    Shot 'waiting'

    # ── 정상: 호스트가 붙어 메시지를 주고받음 ──
    $yaml = "secs:`n  - name: HOST`n    role: host`n    mode: active`n    address: 127.0.0.1`n    port: $port`n    deviceId: 1`n    t3: 2`n    t5: 1`n    autoReply: all`n"
    $linkSettings = [NexaSimulator.Configuration.SimulatorSettings]::Parse($yaml, 'capture').Secs[0]
    $peer = New-Object NexaSimulator.Runtime.SecsLink($linkSettings, [NexaSimulator.Secs.SmdFile]::Load($smdPath), $null)
    $peer.Start()
    if (-not (Wait-Until { $w.IsConnected })) { throw '창이 상대와 붙지 못했다.' }
    Wait-Task ($peer.SendAsync($peer.Find('S1F13_EstablishComm')))
    Wait-Task ($peer.SendAsync($peer.Find('S2F41_Start')))
    $messages = $w.FindName('MessageGrid')
    $messages.SelectedItem = ($w.Smd.Messages | Where-Object { $_.Name -eq 'S6F11_LotStarted' })
    Pump 200
    Wait-Task ($w.SendSelectedAsync())
    Pump 500
    $notice.Close()
    $w.FindName('ItemGrid').SelectedIndex = 6
    $live = $w.FindName('LiveGrid')
    function Select-LastLive {
        if ($live.Items.Count -eq 0) { return }
        $live.SelectedIndex = $live.Items.Count - 1
        $live.ScrollIntoView($live.SelectedItem)
    }
    Select-LastLive
    Shot 'connected'
    if (!$Only -or $Only -contains 'edit-result') {
        $edit = $w.CreateSendLog($false)
        Set-CaptureWindow $edit $Width $Height $Scale
        $edit.Show()
        $lines = @($live.Items | Where-Object { $_.Entry.Stream -eq 6 } | ForEach-Object { $_.Entry.ToText($null) })
        $edit.LoadText(($lines -join ''), 'S6F11.log')
        $edit.Rows[0].Fields[1].Value = '5001'
        if ($Only -contains 'extras') {
            $edit.FindName('RepeatBox').Text = '3'
            $edit.Rows[0].Fields[0].Value = '{SEQ:000}'
            # 실제 모달을 렌더링하고 취소한 뒤, 이력에 아무것도 남지 않았는지 확인한다.
            $timer = New-Object System.Windows.Threading.DispatcherTimer
            $timer.Interval = [TimeSpan]::FromMilliseconds(550)
            $timer.add_Tick({
                $dialog = [System.Windows.Application]::Current.Windows | Where-Object { $_ -is [NexaSimulator.Desktop.TransmissionWindow] } | Select-Object -First 1
                if (!$dialog) { return }
                $timer.Stop()
                try {
                    $dialog.FindName('GridRows').SelectedIndex = 1
                    Save-Shot $dialog (Join-Path $Out "simulator-review-$suffix.png") $Width $Height $Scale
                } finally { $dialog.Close() }
            })
            $w.AskOverride = $null
            $timer.Start()
            try { Wait-Task ($edit.SendPickedAsync()) } finally { $timer.Stop() }
            if ($edit.History.Count -ne 0) { throw '확인 창에서 취소해도 송신했다.' }
        }
        $w.AskOverride = [Func[string, System.Windows.MessageBoxResult]] { param($m) [System.Windows.MessageBoxResult]::Yes }
        try { Wait-Task ($edit.SendPickedAsync()) }
        finally { $w.AskOverride = [Func[string, System.Windows.MessageBoxResult]] { param($m) [System.Windows.MessageBoxResult]::No } }
        if ($edit.Rows[0].ResultText -notlike 'S6F12*') { throw '수정한 요청의 응답을 받지 못했다.' }
        $edit.FindName('EditTabs').SelectedIndex = 2
        Pump 400
        Save-Shot $edit (Join-Path $Out "simulator-edit-result-$suffix.png") $Width $Height $Scale
        if ($Only -contains 'extras') {
            $history = [NexaSimulator.Desktop.TransmissionWindow]::new($edit.History, $null)
            Set-CaptureWindow $history $Width $Height $Scale
            $history.Show()
            $history.FindName('GridRows').SelectedIndex = 2
            Pump 300
            Save-Shot $history (Join-Path $Out "simulator-history-$suffix.png") $Width $Height $Scale
            [IO.File]::WriteAllText((Join-Path $Out 'example-report.html'), [NexaSimulator.Desktop.ViewModels.TransmissionRecord]::Report($edit.History))
            $history.Close()
        }
        $edit.Close()
    }

    # ── 타이머·통신 이상 칸을 편 화면(응답 지연과 틀린 응답을 켬) ──
    $w.FindName('ReplyDelayBox').Text = '300'
    $w.FindName('ReplyFaultBox').SelectedIndex = 5
    $more = $w.FindName('MoreBox')
    $more.IsChecked = $true; Send-Click $more
    $notice.Close()
    Shot 'timers-faults'
    $more.IsChecked = $false; Send-Click $more
    $w.FindName('ReplyDelayBox').Text = '0'
    $w.FindName('ReplyFaultBox').SelectedIndex = 0
    $notice.Close()

    # ── 알람 1: 정의와 형식이 다른 메시지를 받음 ──
    $wrong = [NexaGEM.Abstractions.Item]::L([NexaGEM.Abstractions.Item[]]@([NexaGEM.Abstractions.Item]::A('PAUSE')))
    Wait-Task ($peer.SendAsync([byte]2, [byte]41, $true, $wrong, $null))
    Pump 500
    Select-LastLive
    Shot 'alarm-format-differs'
    $notice.Close()

    # ── 알람 2: 요청을 보냈는데 답이 없음(T3 시간 초과). 상대에 응답 정의가 없는 메시지를 보낸다 ──
    $messages.SelectedItem = ($w.Smd.Messages | Where-Object { $_.Name -eq 'S2F17_DateTimeRequest' })
    $peer.Smd.Remove($peer.Find('S2F18_DateTimeData')) | Out-Null
    try { Wait-Task ($w.SendSelectedAsync()) 8000 } catch { }
    Pump 500
    Select-LastLive
    Shot 'alarm-no-reply'
    $notice.Close()

    # ── 연결 끊김 2: 붙어 있던 상대가 끊음 ──
    $peer.DisposeAsync().AsTask().Wait(10000) | Out-Null
    $peer = $null
    Pump 1500
    Shot 'disconnected'
    $notice.Close()
    $w.StopSession()
    Pump 500

    # ── 로그 뷰어: 자료 없음, 예제 로그, 읽지 못하는 로그 ──
    $tabs.SelectedItem = $w.FindName('ViewerTab')
    Pump 400
    Shot 'viewer-empty'
    [void]$w.OpenLog((Join-Path $samples 'example-vendor.log'))
    $viewer = $w.FindName('ViewerGrid')
    if ($viewer.Items.Count -gt 0) { $viewer.SelectedIndex = 0 }
    $notice.Close()
    Shot 'viewer'
    [void]$w.OpenLog($brokenLog)
    Shot 'viewer-open-failed'
    if ($Only -contains 'extras' -and $Only -contains 'edit-result') {
        $scenarioEdit = $w.CreateSendLog($false)
        Set-CaptureWindow $scenarioEdit $Width $Height $Scale
        $scenarioEdit.Show()
        $scenarioEdit.LoadText(($lines -join ''), 'S6F11.log')
        $scenarioEdit.Rows[0].Fields[1].Value = '5001'
        $w.AskOverride = [Func[string, System.Windows.MessageBoxResult]] { param($m) [System.Windows.MessageBoxResult]::Yes }
        try { Send-Click $scenarioEdit.FindName('ScenarioButton') }
        finally { $w.AskOverride = [Func[string, System.Windows.MessageBoxResult]] { param($m) [System.Windows.MessageBoxResult]::No } }
        Pump 350
        if ($tabs.SelectedItem -ne $w.FindName('ScenarioTab')) { throw '시나리오 만들기 실패' }
        Save-Shot $w (Join-Path $Out "simulator-scenario-$suffix.png") $Width $Height $Scale
        $scenarioEdit.Close()
    }
}
finally {
    if ($peer) { $peer.DisposeAsync().AsTask().Wait(10000) | Out-Null }
    Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}
# 창을 닫지 않고 끝낸다(닫으면 저장을 묻거나 창 배치를 쓴다).
[Environment]::Exit(0)
