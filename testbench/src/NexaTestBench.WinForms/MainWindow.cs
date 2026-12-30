using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>프로필을 열어 시험 대상과 연결하고, 시나리오를 미리 보고 시험하는 창.</summary>
internal sealed partial class MainWindow : Form
{
    private const int StepDelay = 1500, WaitDelay = 2600, SignalBarHeight = 36;
    // 제목과 다섯 단계가 들어가는 높이.
    private const int LeastSteps = 360;
    private const string LinkTab = "link", ScenarioTab = "scenario", CopyState = "상태 파일 경로 복사";
    private static readonly string WindowName = $"NexaTestBench {TesterVersion.Current}";
    internal const string FileFilter = "시나리오 프로필 (*.json)|*.json|모든 파일 (*.*)|*.*";

    /// <summary>글자만 있는 위젯의 왼쪽 여백. 안쪽 여백과 합쳐 16에 놓인 단추, 입력 칸과 왼쪽 끝이 맞는다.</summary>
    internal const int TextEdge = 12;

    internal static readonly Font TextFont = new("맑은 고딕", WidgetTypography.PointsForPixels(14));
    internal static readonly Font CaptionFont = new("맑은 고딕", WidgetTypography.PointsForPixels(12));
    internal static readonly Font StrongFont = new("맑은 고딕", WidgetTypography.PointsForPixels(16), FontStyle.Bold);
    // 창의 글꼴과 같은 크기지만, 같은 객체를 쓰면 단추가 테마의 더 큰 글꼴로 바꾼다.
    private static readonly Font ButtonFont = new("맑은 고딕", WidgetTypography.PointsForPixels(14));
    // 배지도 같은 까닭으로 따로 둔다. 두지 않으면 테마의 작은 배지 글꼴이 되어 옆의 글보다 작다.
    private static readonly Font BadgeFont = new("맑은 고딕", WidgetTypography.PointsForPixels(14));
    private static readonly Font TitleFont = new("맑은 고딕", WidgetTypography.PointsForPixels(20), FontStyle.Bold);

    private readonly List<Profile> _profiles = [];
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly ThemeController _theme;
    private readonly LinkDesk _desk;
    private readonly string _linkFile;
    private readonly string? _linkProblem;

    private readonly HeaderTabs _tabs = new() { AccessibleName = "화면", MinimumSize = new Size(330, 0), Width = 330, Height = 55, Margin = new Padding(16, 0, 0, 0) };
    private readonly LinkView _linkView;
    private readonly ScaledSplitter _scenarioView;
    private readonly ResultView _resultView;
    private readonly ChromeBandWidget _linkFoot, _player, _runFoot, _resultFoot;

    private readonly SelectWidget _profilePicker = new() { AccessibleName = "프로그램", Width = 220, MouseWheelBehavior = MouseWheelBehavior.Never };
    private readonly SegmentedControlWidget _modePicker = new() { AccessibleName = "시험 방식" };
    private readonly StatusTextWidget _modeNote = new() { Tone = VisualTone.Neutral };
    private readonly NoticeLabelWidget _notice = new() { Dock = DockStyle.Top, Dismissible = true, Visible = false, AccessibleName = "안내" };
    private readonly ScenarioList _list = new() { Dock = DockStyle.Fill };
    private readonly StatusTextWidget _name = new() { Font = TitleFont };
    private readonly StatusTextWidget _verdict = new() { Font = TitleFont, Margin = new Padding(0, 0, 8, 0), Anchor = AnchorStyles.None };
    private readonly StatusTextWidget _count = new() { Tone = VisualTone.Neutral, Anchor = AnchorStyles.None };
    private readonly FlowLayoutPanel _summary = new() { AutoSize = true, WrapContents = false };
    private readonly StatusTextWidget _goal = new() { Tone = VisualTone.Neutral };
    private readonly SequenceChartWidget _chart = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, AccessibleName = "시나리오 차트" };
    private readonly PioTimingChartWidget _signals = new()
    {
        Dock = DockStyle.Fill, AccessibleName = "신호 차트",
    };
    private readonly Panel _signalBox = new() { Dock = DockStyle.Fill, Margin = Padding.Empty, Padding = new Padding(16, 12, 16, 8) };
    private readonly ButtonWidget _foldSignals;
    private bool? _signalsOpen;
    private readonly TableLayoutPanel _stage = new() { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
    private readonly StepPanel _detail = new();
    private readonly ScrollViewportWidget _detailScroll = new() { Dock = DockStyle.Fill, AllowedScrollBars = ScrollBars.Vertical };
    private readonly ButtonWidget _first, _previous, _play, _next, _speed, _themeSwitch, _open, _edit, _replay, _linkAll, _unlinkAll, _toScenario;
    private readonly ButtonWidget _start, _stopRun, _turnOff, _toLinks, _nextScenario, _toggleRecord;
    private readonly ButtonWidget _toResult, _seeNew, _backRun, _compare, _compareLogs, _saveCsv, _openReport;
    private readonly StatusTextWidget _linkCount = new() { Tone = VisualTone.Neutral, Margin = Padding.Empty };
    private readonly StatusTextWidget _position = new() { Tone = VisualTone.Neutral, Margin = new Padding(8, 0, 0, 0) };
    private bool _speedHidden;
    private readonly PlainBadge _playing = new() { Tone = VisualTone.Info, MarkerVisible = false, Visible = false, Font = BadgeFont, Margin = new Padding(8, 0, 0, 0) };
    private readonly StatusTextWidget _startNote = new() { Tone = VisualTone.Neutral, AutoEllipsis = true, AutoSize = false, TextAlign = ContentAlignment.MiddleRight, Margin = new Padding(8, 0, 12, 0) };
    private readonly StatusTextWidget _runNote = new() { AutoEllipsis = true, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(8, 0, 12, 0) };
    private readonly StatusTextWidget _runWarning = new() { Tone = VisualTone.Neutral, Text = "중지해도 움직이는 설비는 멈추지 않습니다.", Margin = new Padding(0, 0, 8, 0) };

    private ScenarioPlan? _plan;
    private readonly ButtonWidget _showProblems, _copyState;
    private (string File, IReadOnlyList<string> Problems)? _unread;
    private double _rate = 1;
    private bool _filling;

    /// <param name="profileFolder">시작할 때 모두 여는 프로필의 폴더.</param>
    /// <param name="linkFile">사람이 바꾼 연결 주소를 저장할 파일.</param>
    /// <param name="profilePath">시작할 때 열어 보일 프로필.</param>
    /// <param name="open">연결을 만드는 방법. 적지 않으면 실제로 통신한다.</param>
    /// <param name="time">시험의 시간을 재는 시계. 적지 않으면 이 PC의 시계를 쓴다.</param>
    /// <param name="recordFolder">시험 기록을 저장할 폴더. 적지 않으면 연결 주소 파일 옆의 records 폴더에 둔다.</param>
    public MainWindow(string profileFolder, string linkFile, string? profilePath = null, Func<LinkSetup, ILinkConnection>? open = null, TimeProvider? time = null, string? recordFolder = null)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Icon = AppIcon;
        Text = WindowName;
        Font = TextFont;
        ClientSize = new Size(1440, 900);
        MinimumSize = new Size(1100, 640);
        StartPosition = FormStartPosition.CenterScreen;

        _first = Command("처음", () => MoveTo(0), weight: ButtonWeight.Soft);
        _previous = Command("이전", () => MoveTo(Position - 1), weight: ButtonWeight.Soft);
        _play = Command("재생", TogglePlay, weight: ButtonWeight.Soft);
        _next = Command("다음", () => MoveTo(Position + 1), weight: ButtonWeight.Soft);
        _speed = Command("속도 1배", ChangeSpeed, longest: "속도 0.5배", ButtonWeight.Soft);
        _themeSwitch = Command("다크 테마", SwitchTheme, weight: ButtonWeight.Quiet);
        _linkAll = Command("모두 연결", ConnectAll, weight: ButtonWeight.Large);
        _unlinkAll = Command("모두 끊기", DisconnectAll, weight: ButtonWeight.Large);
        _toScenario = Command("시나리오 열기", () => ShowTab(ScenarioTab), weight: ButtonWeight.Large);
        _open = Command("프로필 열기", ChooseProfile, weight: ButtonWeight.Quiet);
        _edit = Command("프로필 편집", EditProfile, weight: ButtonWeight.Quiet);
        _replay = Command("로그 재생", ReplayLogs, weight: ButtonWeight.Quiet);
        _start = Command("시험 시작", () => _ = StartRunAsync(), weight: ButtonWeight.Large);
        _stopRun = Command("시험 중지", () => _run?.Stop(), weight: ButtonWeight.Large);
        (_stopRun.Variant, _stopRun.FillMode) = (ButtonVariant.Danger, WidgetFillMode.Outline);
        _runSeries = Command("이어서 시험", () => _ = RunSeriesAsync());
        _repeat = Command("반복 시험", () => _ = RepeatAsync());
        _turnOff = Command("신호 모두 끄기", () => _ = TurnOffAsync(), weight: ButtonWeight.Large);
        _toLinks = Command("연결 화면 열기", () => ShowTab(LinkTab), weight: ButtonWeight.Large);
        _nextScenario = Command("다음 시나리오", ShowNextScenario, weight: ButtonWeight.Large);
        _toggleRecord = Command("기록 닫기", ToggleRecord);
        _toResult = Command("결과 열기", ShowResultOf, weight: ButtonWeight.Large);
        _seeNew = Command("새 결과 보기", SeeFresh, weight: ButtonWeight.Large);
        _backRun = Command("시험 화면 열기", () => ShowTab(ScenarioTab), weight: ButtonWeight.Large);
        _compare = Command("기록 비교", CompareSessions, weight: ButtonWeight.Large);
        _compareLogs = Command("로그 비교", CompareLogs, weight: ButtonWeight.Large);
        _saveCsv = Command("CSV로 저장", SaveCsv, weight: ButtonWeight.Large);
        _openReport = Command("보고서 보기", SaveReport, weight: ButtonWeight.Large);
        _linkAll.Variant = _toScenario.Variant = _turnOff.Variant = _toLinks.Variant = _nextScenario.Variant = _openReport.Variant = ButtonVariant.Primary;
        _foldSignals = Command("신호 차트 접기", FoldSignals, longest: "신호 차트 펼치기", ButtonWeight.Soft);
        _foldSignals.Margin = Padding.Empty;
        _showProblems = Command("모두 보기", ShowProblems);
        _copyState = Command(CopyState, CopyStatePath, longest: CopyState);
        _showProblems.Visible = _copyState.Visible = false;
        Flash = FlashTaskbar;
        SaveAs = ChooseFile;
        PickRecord = ChooseRecord;
        RunEditor = editor => editor.ShowDialog(this);
        RunCompare = compare => compare.ShowDialog(this);
        RunLogCompare = compare => compare.ShowDialog(this);
        RunReplay = replay => replay.ShowDialog(this);

        (_profileFolder, _linkFile) = (profileFolder, linkFile);
        _memory = WindowMemory.Load(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(linkFile))!, "window.json"));
        AllowDrop = true;

        // 통신 스레드에서 온 일은 이 창의 스레드에서 처리한다.
        SynchronizationContext here = SynchronizationContext.Current!;
        var changes = new LinkChanges(linkFile, new WindowsSecrets());
        _linkProblem = changes.Load();
        _desk = new LinkDesk(changes, run => here.Post(_ => run(), null), open, time);
        _logFile = new LinkLogFile(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(linkFile))!, "logs"));
        _logFile.DropOld(DateTime.Now);
        _logTimer.Tick += (_, _) => FlushLog();
        _desk.Logged += entry =>
        {
            _logFile.Add(entry, _profiles.Find(item => item.Id == entry.ProfileId)?.Name ?? entry.ProfileId);
            _logTimer.Start();
        };
        _book = new RunBook(recordFolder ?? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(linkFile))!, "records"), time);
        _resultView = new ResultView(_book) { Visible = false };
        _linkView = new LinkView(_desk, HoldOf, item => MayConnect([item])) { Visible = false };
        _linkView.LogAsked += SaveLog;
        _linkView.FolderAsked += OpenLogFolder;
        _linkView.SaveFailed += text => ShowNotice(text, VisualTone.Danger);
        _scenarioView = BuildScenarioView();
        _player = BuildPlayer();
        _runFoot = BuildRunFoot();
        _linkFoot = BuildLinkFoot();
        _resultFoot = BuildResultFoot();

        Controls.Add(_scenarioView);
        Controls.Add(_linkView);
        Controls.Add(_resultView);
        Controls.Add(_notice);
        Controls.Add(BuildSelectors());
        Controls.Add(BuildHeader());
        Controls.Add(_player);
        Controls.Add(_runFoot);
        Controls.Add(_linkFoot);
        Controls.Add(_resultFoot);
        ResumeLayout(performLayout: true);

        _theme = new ThemeController(this, _memory.Dark ? ThemeMode.Dark : ThemeMode.Light) { Profile = WidgetThemeProfiles.IndustrialPrecision };
        ShowTheme();
        _profilePicker.SelectedIndexChanged += (_, _) =>
        {
            if (_filling) return;
            ShowProfile(_profiles[_profilePicker.SelectedIndex]);
            RememberChoice();
        };
        _modePicker.SelectedValueChanged += (_, _) =>
        {
            if (_filling) return;
            ShowMode();
            RememberChoice();
        };
        _list.ScenarioSelected += (_, _) => ShowScenario(_list.Selected!);
        _chart.StepSelected += (_, e) => MoveTo(e.Index);
        _chart.ClientSizeChanged += (_, _) => FitChart();
        _stage.SizeChanged += (_, _) => FitSignals();
        _signalBox.SizeChanged += (_, _) => PlaceSignalFold();
        _foldSignals.SizeChanged += (_, _) => PlaceSignalFold();
        _notice.SizeChanged += (_, _) => PlaceShowProblems();
        // 안내의 닫기 단추는 SizeChanged를 알린 뒤에 옮겨진다. 그 옆에 놓는 단추는 닫기 단추를 따라간다.
        _notice.DismissButton!.LocationChanged += (_, _) => PlaceShowProblems();
        _startNote.SizeChanged += (_, _) => FitPlayerSoon();
        _startNote.TextChanged += (_, _) => FitPlayerSoon();
        _signals.MouseClick += (_, e) => { if (_signals.HitTestStep(e.Location) is >= 0 and int step) MoveTo(step); };
        _timer.Tick += (_, _) => PlayNext();
        _clock.Tick += (_, _) => ShowElapsed();
        Ask = card => card.Ask(this, _theme.Profile, _theme.Mode);
        _desk.Changed += ShowLinks;
        _desk.Logged += _ => _linkView.ShowLogSoon();
        _tabs.SelectedTabChanged += (_, _) => ShowTab(_tabs.SelectedTabId!);
        WireResults();
        WireTips();
        ShowTab(ScenarioTab);

        LoadFolder(profileFolder);
        List<string> told = Reopen();
        if (_profiles.Count > 0) ShowProfile(_profiles.Find(item => item.Id == _memory.Program) ?? _profiles[0]);
        IReadOnlyList<string> unread = _book.Load(_profiles);
        if (_plan is not null)
        {
            _resultView.Show(_plan.Profile, _plan.Mode);
            ShowRunState();
        }

        if (told.Count > 0) ShowNotice(string.Join('\n', told), VisualTone.Info);
        if (_linkProblem is not null) ShowNotice(_linkProblem, VisualTone.Warning);
        if (unread.Count > 0) ShowNotice(string.Join("\n\n", unread.Take(3)) + (unread.Count > 3 ? $"\n\n외 {unread.Count - 3}개" : string.Empty), VisualTone.Warning);
        if (profilePath is not null) OpenProfile(profilePath);
    }

    internal ScenarioPlan? Plan => _plan;
    internal string NoticeText => _notice.Text;
    internal bool Playing => _timer.Enabled;
    internal int Position => _chart.CurrentIndex;
    internal LinkDesk Desk => _desk;
    internal LinkView Links => _linkView;

    /// <summary>다른 창 뒤에 있거나 최소화되어 있으면 앞으로 나온다.</summary>
    internal void ComeForward()
    {
        // WindowState를 Normal로 바꾸면 최대화했던 창도 작아진다. 최소화하기 전의 모습으로 되돌린다.
        if (WindowState == FormWindowState.Minimized) ShowWindow(Handle, Restore);
        Activate();
    }

    private const int Restore = 9;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool ShowWindow(nint window, int command);

    /// <summary>프로필을 열어 보인다. 잘못된 곳이 있으면 열지 않고 지금 화면을 그대로 둔다.</summary>
    internal bool OpenProfile(string path)
    {
        ProfileReadResult result = ProfileFile.Open(path);
        if (result.Profile is not Profile profile)
        {
            Report(Path.GetFileName(path), result.Problems);
            return false;
        }

        Report(null, []);
        if (Keep(profile) is { Count: > 0 } told) ShowNotice(string.Join('\n', told), VisualTone.Info);
        ShowProfile(_book.Same(profile));
        RememberOpened(profile, path);
        return true;
    }

    /// <summary>시나리오를 미리 보인다.</summary>
    internal void ShowScenario(Scenario scenario)
    {
        TestMode mode = CurrentMode(out Profile profile);
        ShowPlan(new ScenarioPlan(profile, mode, scenario), record: null);
    }

    /// <param name="record">시험한 기록. 미리 보기면 null.</param>
    private void ShowPlan(ScenarioPlan plan, RunRecord? record)
    {
        Stop();
        (_plan, _record, _turnedOff) = (plan, record, null);
        Scenario scenario = plan.Scenario;
        _name.Text = scenario.Name;
        _goal.Text = scenario.Goal?.For(plan.Mode) ?? string.Empty;
        FitChart();
        _chart.SetChart(ScenarioChart.Participants(plan), ScenarioChart.Steps(plan, record, _run));
        ShowSignals();
        FitSignals();
        ShowRunState();
        ShowStep(0);
    }

    /// <summary>재생을 멈추고 단계를 옮긴다. 시험 중에는 시험하는 단계를 벗어나지 않는다.</summary>
    internal void MoveTo(int position)
    {
        if (_run is not null) return;
        Stop();
        ShowStep(position);
    }

    internal void TogglePlay()
    {
        if (_timer.Enabled)
        {
            Stop();
            return;
        }

        if (_plan is null || _run is not null) return;
        if (Position >= _plan.Visible.Count - 1) ShowStep(0);
        _play.Text = "멈춤";
        Wait();
        ShowPlaying();
    }

    /// <summary>재생은 화면에서 단계만 넘긴다. 시험처럼 보이지 않게 통신하지 않는다고 적는다.</summary>
    private void ShowPlaying()
    {
        _playing.Text = _record is null ? "미리 보기 · 통신하지 않음" : "기록 다시 보기 · 통신하지 않음";
        _playing.Visible = Playing;
        FitPlayerSoon();
        if (_run is null) _tabs.SetTabDetail(ScenarioTab, PlayingAs);
    }

    /// <summary>재생 중일 때 시나리오 탭 옆에 적는 말.</summary>
    private string? PlayingAs => !Playing ? null : _record is null ? "미리 보기" : "다시 보기";

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (UseShortcut(keyData)) return true;
        Control focused = FocusOf(this);
        // 누르고 있어서 되풀이된 키로는 답하지 않는다. 다음 질문까지 답해 버릴 수 있다.
        if (_tabs.SelectedTabId == ScenarioTab && focused is not TextBoxBase && AnswerOf(keyData) is int answer && (msg.LParam & RepeatedKey) == 0 && _detail.Choose(answer)) return true;
        if (_run is not null || _tabs.SelectedTabId != ScenarioTab || focused is SelectWidget or SegmentedControlWidget or TabStripWidget or TextBoxBase) return base.ProcessCmdKey(ref msg, keyData);
        switch (keyData)
        {
            case Keys.Right: MoveTo(Position + 1); return true;
            case Keys.Left: MoveTo(Position - 1); return true;
            case Keys.Space when focused is not ButtonBase: TogglePlay(); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        FitSignals();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SaveEdited();
        RememberPlace();
        // 포트를 놓고 상대에게 끊는다고 알릴 시간을 준다. 상대가 답하지 않아도 창은 닫는다.
        _desk.Changed -= ShowLinks;
        _desk.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(3));
        _logTimer.Stop();
        _logFile.Flush();
        base.OnFormClosed(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _timer.Dispose();
            _clock.Dispose();
            _saveTimer.Dispose();
            _logTimer.Dispose();
            _tips.Dispose();
            _theme?.Dispose();
        }

        base.Dispose(disposing);
    }

    private void LoadFolder(string folder)
    {
        if (!Directory.Exists(folder)) return;
        foreach (string path in Directory.EnumerateFiles(folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            ProfileReadResult result = ProfileFile.Open(path);
            if (result.Profile is Profile profile) Keep(profile);
            else Report(Path.GetFileName(path), result.Problems);
        }
    }

    /// <summary>같은 id의 프로필이 있으면 새로 연 것으로 바꾸고, 그 때문에 달라진 연결을 돌려준다.</summary>
    /// <remarks>글자까지 같은 프로필로 시험한 기록이 있으면 그 프로필을 쓴다. 그래야 그 기록을 차트로 열 수 있다.</remarks>
    private IReadOnlyList<string> Keep(Profile profile)
    {
        profile = _book.Same(profile);
        int index = _profiles.FindIndex(item => item.Id == profile.Id);
        if (index < 0)
        {
            _profiles.Add(profile);
            return [];
        }

        Profile old = _profiles[index];
        if (ReferenceEquals(old, profile)) return [];
        _profiles[index] = profile;
        return _desk.Replace(old, profile);
    }

    private void ShowProfile(Profile profile)
    {
        _filling = true;
        _profilePicker.Items.Clear();
        _profilePicker.Items.AddRange([.. _profiles.Select(item => item.Name)]);
        _profilePicker.SelectedIndex = _profiles.IndexOf(profile);
        _modePicker.Items = [.. profile.Modes.Select(mode => new SegmentItem(mode.Id, mode.Name))];
        _modePicker.SelectedValue = (profile.Modes.FirstOrDefault(mode => mode.Id == _memory.Modes.GetValueOrDefault(profile.Id)) ?? profile.Modes[0]).Id;
        _filling = false;
        ShowMode();
    }

    private void ShowMode()
    {
        TestMode mode = CurrentMode(out Profile profile);
        Scenario[] scenarios = [.. profile.ScenariosOf(mode)];
        ShowScenario(scenarios.FirstOrDefault(scenario => scenario == _plan?.Scenario) ?? scenarios[0]);
        _linkView.Show(profile, mode);
        _resultView.Show(profile, mode);
        ShowLinks();
    }

    internal void ShowTab(string id)
    {
        bool link = id == LinkTab, result = id == ResultTab, scenario = !link && !result;
        if (_tabs.SelectedTabId != id) _tabs.SelectTab(id);
        if (!scenario) Stop();
        Control view = link ? _linkView : result ? _resultView : _scenarioView;
        bool moves = !view.Visible && FocusOf(this) != _tabs;
        _linkView.Visible = _linkFoot.Visible = link;
        _resultView.Visible = _resultFoot.Visible = result;
        _scenarioView.Visible = scenario;
        _player.Visible = scenario && _run is null;
        _runFoot.Visible = scenario && _run is not null;
        if (result)
        {
            // 시험이 시작되거나 끝났으면 차트를 열 수 있는지가 달라진다.
            _resultView.Draw();
            ShowResultFoot();
        }

        // 그대로 두면 초점이 첫 단추로 가서, Enter나 스페이스가 뜻하지 않은 일을 한다.
        if (moves) (link ? _linkView.Map : result ? _resultView.Main : _chart).Select();
    }

    /// <summary>초점이 있는 가장 안쪽 컨트롤.</summary>
    private static Control FocusOf(ContainerControl window)
    {
        Control focused = window;
        while (focused is ContainerControl { ActiveControl: { } inner }) focused = inner;
        return focused;
    }

    /// <summary>탭, 연결 화면, 아래쪽 단추를 지금 연결 상태에 맞춘다.</summary>
    private void ShowLinks()
    {
        if (_plan is null) return;
        LinkItem[] used = UsedLinks();
        int connected = used.Count(item => item.Status.State == ConnectionState.Connected);
        bool wrong = used.Any(item => _desk.ProblemsOf(item).Count > 0), all = used.Length > 0 && connected == used.Length;
        bool running = _run is not null, left = _left is not null;
        _tabs.SetTabDetail(LinkTab, used.Length == 0 ? null : $"{connected}/{used.Length}");
        _linkCount.Text = running ? (IsAsking ? $"{_plan.Scenario.Id} 시험이 답을 기다립니다. " : string.Empty) + "시험 중에는 연결을 바꿀 수 없습니다."
            : left ? SignalItem?.Status.State == ConnectionState.Connected
                ? $"켜 둔 신호 {_left!.Names.Count}개를 시나리오 화면에서 끈 뒤에 연결을 끊을 수 있습니다."
                : $"설비에 켜 둔 신호 {_left!.Names.Count}개가 남았습니다. 다시 연결한 뒤 끄세요."
            : used.Length == 0 ? "이 시험 방식에는 연결할 것이 없습니다." : wrong ? "설정을 확인할 연결이 있습니다." : $"{used.Length}개 중 {connected}개 연결됨";
        _linkAll.Visible = !all && !running;
        _toScenario.Visible = all || running;
        _toScenario.Text = running ? "시험 화면 열기" : "시나리오 열기";
        _linkAll.Enabled = !wrong && used.Any(item => !item.Status.IsOpen);
        _unlinkAll.Enabled = !running && !left && used.Any(item => item.Status.IsOpen);
        _linkView.ShowChanges();
        ShowRunState();
    }

    private LinkItem[] UsedLinks() => [.. _desk.ItemsOf(_plan!.Profile, _plan.Mode).Where(item => item.Setup.Role != LinkRole.None)];

    private void ConnectAll()
    {
        LinkItem[] closed = [.. UsedLinks().Where(item => !item.Status.IsOpen)];
        if (!MayConnect(closed)) return;
        foreach (LinkItem item in closed) _desk.Connect(item);
    }

    /// <summary>로그를 재생할 제품이 다른 PC에 있으면 접속하기 전에 묻는다. 접속만으로도 그쪽 제품의 연결을 차지한다.</summary>
    private bool MayConnect(IEnumerable<LinkItem> items)
    {
        LinkSetup[] away = [.. ReplayGuard.AwayToConnect(_plan!.Profile, _plan.Mode, items.Select(item => item.Setup))];
        if (away.Length == 0) return true;
        using QuestionCard card = StartQuestion.OfConnecting(_plan.Profile, away);
        return Ask(card);
    }

    private void DisconnectAll()
    {
        foreach (LinkItem item in UsedLinks()) if (item.Status.IsOpen) _desk.Disconnect(item);
        ShowLinks();
    }

    private TestMode CurrentMode(out Profile profile)
    {
        profile = _profiles[_profilePicker.SelectedIndex];
        return profile.Modes.First(mode => mode.Id == _modePicker.SelectedValue);
    }

    private void ShowStep(int position, bool keepScroll = false)
    {
        if (_plan is null) return;
        int last = _plan.Visible.Count - 1;
        position = Math.Clamp(position, 0, last);
        _chart.CurrentIndex = position;
        if (HasWave) _signals.CurrentStep = position;
        _detail.Show(_plan, position, _record, _run, _left);
        _detailScroll.PerformLayout();
        if (!keepScroll) _detailScroll.ScrollOffset = Point.Empty;
        _position.Text = $"{position + 1} / {last + 1} 단계";
        _first.Enabled = _previous.Enabled = position > 0;
        _next.Enabled = position < last;
    }

    private void PlayNext()
    {
        if (_plan is null || Position >= _plan.Visible.Count - 1)
        {
            Stop();
            return;
        }

        ShowStep(Position + 1);
        Wait();
    }

    /// <summary>지금 단계를 보이는 시간을 잰다. 기다리는 단계는 더 오래 보인다.</summary>
    private void Wait()
    {
        bool waits = _plan!.Scenario.Steps[_plan.Visible[Position]].Wait;
        _timer.Stop();
        _timer.Interval = (int)((waits ? WaitDelay : StepDelay) / _rate);
        _timer.Start();
    }

    private void Stop()
    {
        _timer.Stop();
        _play.Text = "재생";
        ShowPlaying();
    }

    private void ChangeSpeed()
    {
        _rate = _rate switch { 1 => 2, 2 => 0.5, _ => 1 };
        _speed.Text = $"속도 {ScenarioChart.Plain(_rate)}배";
        if (_timer.Enabled) Wait();
    }

    private void SwitchTheme()
    {
        bool dark = _theme.Mode != ThemeMode.Dark;
        _theme.Mode = dark ? ThemeMode.Dark : ThemeMode.Light;
        ShowTheme();
        _memory.Dark = dark;
        _memory.Save();
    }

    /// <summary>Windows 고대비에서는 색을 Windows가 정하므로 테마를 바꿀 수 없다고 알린다.</summary>
    private void ShowTheme()
    {
        bool contrast = _theme.Profile.Resolve(_theme.Mode).IsHighContrast;
        _themeSwitch.Enabled = !contrast;
        _themeSwitch.Text = contrast ? "고대비 테마" : _theme.Mode == ThemeMode.Dark ? "라이트 테마" : "다크 테마";
        _themeSwitch.AccessibleDescription = contrast ? "Windows 고대비를 쓰는 동안에는 바꿀 수 없습니다." : null;
    }

    protected override void OnSystemColorsChanged(EventArgs e)
    {
        base.OnSystemColorsChanged(e);
        ShowTheme();
    }

    private void ChooseProfile()
    {
        using var dialog = new OpenFileDialog { Title = "프로필 열기", Filter = FileFilter };
        if (dialog.ShowDialog(this) == DialogResult.OK) OpenProfile(dialog.FileName);
    }

    private void Report(string? file, IReadOnlyList<string> problems)
    {
        const int shown = 5;
        _unread = null;
        if (file is null)
        {
            ShowNotice(null, VisualTone.Danger);
            return;
        }

        string rest = problems.Count > shown ? $"\n외 {problems.Count - shown}건" : string.Empty;
        ShowNotice($"열지 못한 프로필: {file}\n{string.Join('\n', problems.Take(shown))}{rest}", VisualTone.Danger);
        _unread = (file, problems);
        _showProblems.Visible = true;
        PlaceShowProblems();
    }

    private void ShowNotice(string? text, VisualTone tone)
    {
        _showProblems.Visible = _copyState.Visible = false;
        _copyState.Text = CopyState;
        _notice.Report(text, tone);
        int lines = (text ?? string.Empty).Count(letter => letter == '\n') + 1;
        _notice.Height = (lines * _notice.Font.Height) + LogicalToDeviceUnits(16);
    }

    private void FitChart()
    {
        if (_plan is null) return;
        IReadOnlyList<SequenceColumn> columns = ScenarioChart.ColumnsFor(_chart, _plan, _record is not null);
        if (!_chart.Columns.SequenceEqual(columns)) _chart.Columns = columns;
    }

    /// <summary>자리를 맞추는 도중에 단추를 숨기면 남은 자리가 비므로, 다 맞춘 뒤에 한다.</summary>
    private void FitPlayerSoon()
    {
        if (IsHandleCreated && !IsDisposed) BeginInvoke(FitPlayer);
    }

    /// <summary>시작 단추 옆의 안내가 잘리면, 재생하지 않는 동안 속도 단추를 숨겨 자리를 낸다.</summary>
    private void FitPlayer()
    {
        int speed = _speed.Width + _speed.Margin.Horizontal;
        int room = _startNote.Width - (_speedHidden ? speed : 0);
        bool hide = !Playing && _startNote.GetPreferredSize(Size.Empty).Width > room;
        if (hide == _speedHidden) return;
        _speedHidden = hide;
        _speed.Visible = !hide;
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNullWhen(true, nameof(_plan))]
    private bool HasWave => _plan?.Scenario.Wave is not null;

    /// <summary>신호 차트의 자리를 정한다. 사람이 접거나 펼치지 않았으면, 단계가 몇 줄 보이지 않는 작은 창에서만 접는다.</summary>
    private void FitSignals()
    {
        if (_stage.RowStyles.Count < 4) return;
        int whole = HasWave ? _signals.GetPreferredSize(new Size(_stage.Width, 0)).Height + _signalBox.Padding.Vertical : 0;
        bool open = HasWave && (_signalsOpen ?? _stage.Height - whole >= LogicalToDeviceUnits(LeastSteps));
        _signalBox.Visible = HasWave;
        _signals.Visible = open;
        _foldSignals.Text = open ? "신호 차트 접기" : "신호 차트 펼치기";
        _stage.RowStyles[3].Height = open ? whole : HasWave ? LogicalToDeviceUnits(SignalBarHeight + 8) : 0;
    }

    private void FoldSignals()
    {
        _signalsOpen = !_signals.Visible;
        FitSignals();
    }

    /// <summary>신호 차트의 설명과 같은 줄의 오른쪽 끝에 둔다.</summary>
    private void PlaceSignalFold() => _foldSignals.Location = new Point(_signalBox.ClientSize.Width - _signalBox.Padding.Right - _foldSignals.Width, 0);

    private void PlaceShowProblems()
    {
        int right = _notice.DismissButton is { } dismiss ? dismiss.Left : _notice.ClientSize.Width;
        foreach (ButtonWidget button in new[] { _showProblems, _copyState })
        {
            button.Location = new Point(right - button.Width - LogicalToDeviceUnits(8), (_notice.ClientSize.Height - button.Height) / 2);
            button.BringToFront();
        }
    }

    /// <summary>열지 못한 까닭을 모두 보이고, 고칠 사람에게 보낼 수 있게 복사한다.</summary>
    private void ShowProblems()
    {
        if (_unread is not { } unread) return;
        using var card = new QuestionCard($"열지 못한 프로필: {unread.File}", $"고칠 곳 {unread.Problems.Count}건",
            [.. unread.Problems.Select((problem, index) => new PropertyListItem($"{index + 1}", problem))], [], "모두 복사") { CancelText = "닫기" };
        if (!Ask(card)) return;
        try
        {
            Copy($"{unread.File}\r\n{string.Join("\r\n", unread.Problems)}");
        }
        catch (System.Runtime.InteropServices.ExternalException)
        {
            // 다른 프로그램이 클립보드를 쓰고 있으면 복사할 수 없다.
            ShowNotice("복사하지 못했습니다. 다른 프로그램이 클립보드를 쓰고 있습니다. 잠시 뒤에 다시 하세요.", VisualTone.Warning);
        }
    }

    /// <summary>글을 복사하는 방법.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Action<string> Copy { get; set; } = Clipboard.SetText;

    private ChromeBandWidget BuildHeader()
    {
        _tabs.AddTab(LinkTab, "연결");
        _tabs.AddTab(ScenarioTab, "시나리오");
        _tabs.AddTab(ResultTab, "결과");
        return Band(DockStyle.Top, 56, ChromeEdge.Bottom, stretched: 1,
            new StatusTextWidget { Text = "NexaTestBench", Font = TitleFont, Margin = new Padding(0, 0, 3, 0) }, _tabs, _open, _edit, _replay, _themeSwitch, Command("도움말", ShowHelp, weight: ButtonWeight.Quiet));
    }

    private ChromeBandWidget BuildLinkFoot() => Band(DockStyle.Bottom, FootHeight, ChromeEdge.Top, stretched: 0, _linkCount, _unlinkAll, _linkAll, _toScenario);

    private ChromeBandWidget BuildSelectors()
    {
        _modePicker.AutoSize = true;
        _profilePicker.Margin = _modePicker.Margin = new Padding(0, 0, 16, 0);
        return Band(DockStyle.Top, 52, ChromeEdge.Bottom, stretched: 3,
            new StatusTextWidget { Text = "프로그램", Tone = VisualTone.Neutral, Margin = new Padding(0, 0, 8, 0) }, _profilePicker, _modePicker, _modeNote);
    }

    private ScaledSplitter BuildScenarioView()
    {
        _stage.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _stage.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _stage.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _stage.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _stage.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        _stage.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
        // 아래 여백은 결과 옆의 단추가 있을 때와 높이를 맞춘 것이다. 없으면 기록을 열 때 차트가 밀린다.
        _name.Margin = new Padding(TextEdge, 12, 16, 4);
        _toggleRecord.Margin = new Padding(8, 0, 0, 0);
        _summary.Controls.AddRange([_verdict, _count, _toggleRecord]);
        _summary.Anchor = AnchorStyles.Right;
        _summary.Margin = new Padding(0, 8, 16, 0);
        _goal.Margin = new Padding(TextEdge, 4, 16, 12);
        _stage.Controls.Add(_name, 0, 0);
        _stage.Controls.Add(_summary, 1, 0);
        _stage.Controls.Add(_goal, 0, 1);
        _stage.SetColumnSpan(_goal, 2);
        _stage.Controls.Add(_chart, 0, 2);
        _stage.SetColumnSpan(_chart, 2);
        _signalBox.Controls.AddRange([_foldSignals, _signals]);
        _stage.Controls.Add(_signalBox, 0, 3);
        _stage.SetColumnSpan(_signalBox, 2);
        _notice.Controls.AddRange([_showProblems, _copyState]);
        _detailScroll.Content = _detail;

        // 최소 폭은 컨트롤이 그보다 넓을 때만 정할 수 있어 처음 크기를 먼저 준다.
        var right = new ScaledSplitter { Size = new Size(1140, 730), Dock = DockStyle.Fill, SplitterWidth = 3, LeastPanel2 = 290, SplitRatio = 0.72 };
        right.Panel1.Controls.Add(_stage);
        right.Panel2.Controls.Add(_detailScroll);
        // 처음 크기에서 "확인 필요"가 있어도 시나리오 이름이 잘리지 않는 비율이다.
        var body = new ScaledSplitter { Size = new Size(1440, 730), Dock = DockStyle.Fill, SplitterWidth = 3, LeastPanel1 = 260, SplitRatio = 0.225 };
        body.Panel1.Controls.Add(BuildList());
        body.Panel2.Controls.Add(right);
        return body;
    }

    private ChromeBandWidget BuildPlayer()
    {
        ChromeBandWidget band = Band(DockStyle.Bottom, FootHeight, ChromeEdge.Top, stretched: 7, _first, _previous, _play, _next, _speed, _position, _playing, _startNote, _toResult, _toLinks, _turnOff, _start, _nextScenario);
        _startNote.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        return band;
    }

    private ChromeBandWidget BuildRunFoot()
    {
        ChromeBandWidget band = Band(DockStyle.Bottom, FootHeight, ChromeEdge.Top, stretched: 1, _stopRun, _runNote, _runWarning);
        _runNote.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        band.Visible = false;
        return band;
    }

    /// <summary>창 아래쪽 띠의 높이. 큰 단추의 위아래에 10씩 남는다.</summary>
    internal const int FootHeight = 64;

    /// <summary>컨트롤을 한 줄로 놓은 띠. <paramref name="stretched"/>번째 칸이 남는 폭을 쓴다.</summary>
    internal static ChromeBandWidget Band(DockStyle dock, int height, ChromeEdge edge, int stretched, params Control[] controls)
    {
        // 글자만 있는 위젯은 안쪽에 여백이 있어, 그만큼 당겨야 다른 줄의 단추와 왼쪽 끝이 맞는다.
        var row = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = controls.Length, RowCount = 1, Margin = Padding.Empty, Padding = new Padding(controls[0] is StatusTextWidget ? TextEdge : 16, 0, 8, 0) };
        row.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        for (int column = 0; column < controls.Length; column++)
        {
            row.ColumnStyles.Add(column == stretched ? new ColumnStyle(SizeType.Percent, 100) : new ColumnStyle(SizeType.AutoSize));
            controls[column].Anchor = AnchorStyles.Left;
            row.Controls.Add(controls[column], column, 0);
        }

        // 띠의 선이 안쪽 칸에 가려지지 않게 한 줄을 비운다.
        var band = new ChromeBandWidget { Dock = dock, Height = height, Edge = edge, Padding = new Padding(0, edge == ChromeEdge.Top ? 1 : 0, 0, edge == ChromeEdge.Bottom ? 1 : 0) };
        band.Controls.Add(row);
        return band;
    }

    /// <summary>모든 창에 쓰는 아이콘. 창마다 화면 배율에 맞는 크기를 고른다.</summary>
    internal static Icon AppIcon { get; } = new(typeof(MainWindow).Assembly.GetManifestResourceStream("app.ico")!);

    /// <summary>단추를 만든다. 되풀이해 누르는 동안 글이 바뀌는 단추는 가장 긴 글을 <paramref name="longest"/>에 적어 폭을 고정한다.</summary>
    internal static ButtonWidget Command(string text, Action run, string? longest = null, ButtonWeight weight = ButtonWeight.Normal)
    {
        // 바탕이 없는 단추는 글 옆에 남는 자리가 이미 간격이 된다.
        var button = new CommandButton(text, longest, ButtonFont, weight) { Margin = new Padding(0, 0, weight switch { ButtonWeight.Quiet => 2, ButtonWeight.Soft => 4, _ => 8 }, 0) };
        button.Click += (_, _) => run();
        return button;
    }
}
