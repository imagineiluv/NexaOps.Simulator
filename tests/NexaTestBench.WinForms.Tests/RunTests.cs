using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

public sealed class RunTests
{
    private const int Cim = 0, Equipment = 1;

    [Fact]
    public void A_run_is_followed_answered_and_kept_as_a_record() => RunWindow.On(Cim, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        stage.Click("시험 시작");
        Assert.Empty(stage.Asked);
        Assert.Equal((2, "시험 중"), (window.Position, stage.Detail("scenario")));
        Assert.Equal(["할 일"], stage.Banners());
        Assert.True(stage.Shows("3 / 9 단계 · 오른쪽에 적힌 할 일을 하세요."));
        Assert.Null(stage.Button("재생"));

        stage.Eqp.Frame("REQ", "RGET", "FLD-0009|L|P01:01|ARM:L|LOT-7|GL-77");
        stage.Pass(5);
        Assert.Equal((5, "답 필요"), (window.Position, stage.Detail("scenario")));
        Assert.Equal(["할 일", "확인하고 답하세요"], stage.Banners());
        Assert.True(stage.Shows("판정한 단계 1 / 3"));
        stage.Click("맞음");
        stage.Completed("FLD-0009", "GL-77", "LOT-7");
        stage.Pass(1);

        Assert.Equal((null, RunVerdict.Pass), (window.Run, window.Record!.Verdict));
        Assert.Equal((8, "OK", string.Empty), (window.Position, stage.ResultOf("S02-1"), stage.Detail("scenario")));
        Assert.Empty(stage.Banners());
        Assert.NotNull(stage.Button("다시 시험"));
        stage.Click("기록 닫기");
        Assert.Null(window.Record);
        stage.Click("지난 결과 보기");
        Assert.Equal((RunVerdict.Pass, 8), (window.Record!.Verdict, window.Position));
        stage.Click("재생");
        Assert.Equal(("기록 다시 보기 · 통신하지 않음", "다시 보기"), (Find<PlainBadge>(window).Text, stage.Detail("scenario")));
        // 가장 좁은 창에서도 아래 줄의 단추가 잘리지 않는다.
        window.Size = window.MinimumSize;
        Application.DoEvents();
        Control row = stage.Button("멈춤")!.Parent!;
        Assert.All(row.Controls.Cast<Control>().Where(control => control.Visible), control => Assert.True(control.Right <= row.ClientSize.Width, $"{control.Text} {control.Right} > {row.ClientSize.Width}"));
        stage.Click("다음 시나리오");
        Assert.Equal(("S02-2", null, string.Empty), (window.Plan!.Scenario.Id, window.Record, stage.Detail("scenario")));
        Assert.False(Find<PlainBadge>(window).Visible);
        Assert.Equal("OK", stage.ResultOf("S02-1"));
    });

    [Fact]
    public void Values_that_differ_are_shown_side_by_side() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        stage.Click("시험 시작");
        stage.Pass(0.3);
        string sent = stage.Eqp.LastBody[..8];
        stage.Eqp.Frame("REP", "RGET", "CMD-0000|NAK", 49);
        RunWindow.Drain();
        CompareGrid grid = All<CompareGrid>(stage.Window).Single(grid => !stage.Window.Results.Contains(grid));
        Assert.True(grid.Visible);
        Assert.Equal([("결과", "0 (수락)", "1 (거절)"), ("명령 번호", sent, "CMD-0000"), ("표시", "ACK", "NAK")],
            grid.Rows.Cast<DataGridViewRow>().Select(row => ((string)row.Cells[0].Value!, (string)row.Cells[1].Value!, (string)row.Cells[2].Value!)));
        Assert.Equal(("NG", 2), (stage.ResultOf("S02-1"), stage.Window.Position));
        Assert.Null(stage.Button("다음 시나리오"));

        // 다른 단계로 가면 표를 감춘다.
        stage.Window.MoveTo(1);
        Assert.False(grid.Visible);
    });

    [Fact]
    public void A_person_writes_what_was_different() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Accept();
        stage.Pass(70);
        Assert.DoesNotContain("오래 걸렸습니다", stage.Banners());
        Find<AnswerPanel>(stage.Window).Tick();
        Assert.Equal(["오래 걸렸습니다", "할 일", "확인하고 답하세요"], stage.Banners());
        stage.Click("다름");
        Assert.Null(stage.Button("맞음"));
        stage.Click("돌아가기");
        Assert.NotNull(stage.Button("맞음"));
        stage.Click("다름");
        TextFieldWidget note = All<TextFieldWidget>(stage.Window).Single(field => field is { Visible: true, Multiline: true, ReadOnly: false });
        note.Text = "글라스가 기울었음";
        stage.Click("NG로 기록");
        StepRecord[] steps = [.. stage.Window.Record!.Steps];
        Assert.Equal((StepResult.Fail, "글라스가 기울었음", true), (steps[^1].Result, steps[^1].Note, steps[^2].Slow));
        Assert.Contains(StepDetails.Items(stage.Window.Plan!, stage.Window.Position, stage.Window.Record, null), item => item is { Name: "실제", Value: "글라스가 기울었음" });
    });

    [Theory]
    [InlineData("127.0.0.1", 1)]
    [InlineData("198.51.100.7", 2)]
    public void A_log_replay_shows_where_it_goes_and_asks_about_another_computer(string host, int checks) => WindowTest.OnStaThread(() =>
    {
        string text = File.ReadAllText(Path.Combine("profiles", "indexer.json")).Replace("{\"id\":\"S02-1\",", "{\"id\":\"S02-1\",\"replay\":true,", StringComparison.Ordinal);
        Profile profile = ProfileFile.Read(text).Profile!;
        TestMode mode = profile.Modes.Single(item => item.Id == "all");
        var plan = new ScenarioPlan(profile, mode, profile.Scenarios.Single(item => item.Id == "S02-1"));
        IReadOnlyList<LinkSetup> links = LinkSetup.For(profile, mode);
        links.Single(link => link.Link.Id == "tc").Set(LinkSetup.HostField, host);
        Assert.True(StartQuestion.IsNeeded(plan));
        using QuestionCard card = StartQuestion.Of(plan, links);
        Assert.Contains(card.Facts, fact => fact.Value == $"CIM {host}:15001");
        Assert.Contains(card.Facts, fact => fact.Value == "CIM 접속 대기");
        Assert.Equal(checks, card.Checks.Count);
        Assert.False(card.IsReady);
        foreach (CheckWidget check in card.Checks) check.Checked = true;
        Assert.True(card.IsReady);
    });

    [Fact]
    public void Nothing_is_sent_to_equipment_before_a_person_agrees() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        QuestionCard? card = null;
        stage.OnAsk = asked =>
        {
            card = asked;
            Assert.Equal([("시나리오", "S02-1 글라스 꺼내기 (GET)"), ("먼저 할 일", "P01의 1번 슬롯에 글라스를 놓고 하부 암을 비워 두세요."), ("보낼 곳", "설비 EQP 192.0.2.20:7000"), ("보낼 명령", "RGET 꺼내기"), ("보내기 전 확인", "Emergency M102, TransferPermit M103 ON · 설비 신호 연결됨"), ("", "비상 아님 · 이송 허가")],
                asked.Facts.Select(fact => (fact.Name, fact.Value)));
            Assert.Equal("취소", ((ButtonWidget)asked.AcceptButton).Text);
            Assert.False(asked.IsReady);
            asked.Checks[0].Checked = true;
            Assert.False(asked.IsReady);
            asked.Checks[1].Checked = true;
            Assert.True(asked.IsReady);
        };
        stage.Says = false;
        stage.Click("시험 시작");
        stage.Pass(5);
        Assert.NotNull(card);
        Assert.Equal((null, null), (stage.Window.Run, stage.Window.Record));
        Assert.Empty(stage.Eqp.Sent);
        Assert.Equal(["설비가 실제로 움직일 수 있습니다."], stage.Asked);

        // 묻는 동안 연결이 끊기면 시작하지 않는다.
        stage.Says = true;
        stage.OnAsk = _ => stage.Eqp.Report(ConnectionState.Lost, "끊겼습니다.");
        stage.OnAsk += _ => RunWindow.Drain();
        stage.Click("시험 시작");
        Assert.Null(stage.Window.Run);
    });

    /// <summary>시작 창의 글은 실제로 하는 일과 같아야 한다.</summary>
    [Theory]
    [InlineData(true, "S05-1", "보내지 않고 시험을 중단합니다.", "비상 아님 · 이송 허가 · 여섯 신호 OFF")]
    [InlineData(false, "S02-1", "이송 허가가 꺼져도 보냅니다.")]
    [InlineData(false, "S05-1", "이송 허가가 꺼져도 보냅니다.")]
    public void The_question_says_what_is_read_again_before_sending(bool reads, string scenario, string told, string? also = null)
    {
        string text = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json"));
        if (!reads) text = text.Replace("\"safetyOn\":[\"Emergency\",\"TransferPermit\"],", string.Empty, StringComparison.Ordinal);
        Profile profile = ProfileFile.Read(text).Profile!;
        TestMode mode = profile.Modes[Equipment];
        using QuestionCard card = StartQuestion.Of(new(profile, mode, profile.Scenarios.Single(item => item.Id == scenario)), LinkSetup.For(profile, mode));
        PropertyListItem[] checks = [.. card.Facts.SkipWhile(fact => fact.Name != "보내기 전 확인")];
        Assert.EndsWith(told, checks[0].Detail.Replace(" 켜 둔 신호를 끄는 것은 막지 않습니다.", string.Empty), StringComparison.Ordinal);
        Assert.Equal(reads ? VisualTone.Neutral : VisualTone.Warning, checks[0].Tone);
        Assert.Equal(also, checks.Skip(1).SingleOrDefault()?.Value);
    }

    [Fact]
    public void The_completion_signal_waits_for_the_button_and_shows_the_time_left() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Plc.Turn(("ReceiveAble", true));
        stage.Pass(1);
        stage.Plc.Turn(("ReceiveStart", true));
        stage.Pass(20);
        Assert.Equal("SendStart ON", stage.Plc.Written[^1]);
        Assert.Equal(["할 일"], stage.Banners());
        Assert.True(ScenarioChart.IsTiming(stage.Window.Run!, 5));
        stage.Click("마침");
        Assert.Equal("SendComplete ON", stage.Plc.Written[^1]);
    });

    [Fact]
    public void Signals_left_on_are_turned_off_before_anything_else() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        var programs = Find<SelectWidget>(stage.Window);
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Plc.Turn(("ReceiveAble", true));
        stage.Pass(1);
        stage.Plc.Turn(("ReceiveStart", true));
        stage.Pass(2);
        stage.Click("시험 중지");
        Assert.Equal(["SendAble", "SendStart"], stage.Window.LeftOn!.Names);
        Assert.Equal(["설비에 켜 둔 신호"], stage.Banners());
        Assert.False(stage.Button("다시 시험")!.Enabled);
        Assert.False(programs.Enabled);
        Assert.Equal(LinkHold.Signals, Hold(stage, "plc"));
        Assert.Equal(LinkHold.None, Hold(stage, "eqp"));

        stage.Plc.Stuck.Add("SendStart");
        stage.Click("신호 모두 끄기");
        Assert.NotNull(stage.Button("끄는 중"));
        stage.Pass(2);
        Assert.Equal((true, "SendStart"), (stage.Window.LeftOn!.StillOn, Assert.Single(stage.Window.LeftOn.Names)));
        Assert.True(stage.Shows("켜 둔 신호 1개가 아직 ON입니다."));

        stage.Plc.Report(ConnectionState.Lost, "끊겼습니다.");
        RunWindow.Drain();
        Assert.Null(stage.Button("신호 모두 끄기"));
        stage.Click("연결 화면 열기");
        Assert.True(stage.Shows("설비에 켜 둔 신호 1개가 남았습니다. 다시 연결한 뒤 끄세요."));
        stage.Plc.Stuck.Clear();
        stage.Plc.Report(ConnectionState.Connected);
        RunWindow.Drain();
        stage.Click("시나리오 열기");
        stage.Click("신호 모두 끄기");
        stage.Pass(2);
        Assert.Null(stage.Window.LeftOn);
        Assert.True(stage.Shows("신호 1개가 OFF인 것을 확인했습니다."));
        Assert.True(programs.Enabled);
        Assert.True(stage.Button("다시 시험")!.Enabled);
        Assert.Empty(stage.Banners());
    });

    [Fact]
    public void The_note_on_signals_left_on_is_not_cut_in_the_smallest_window() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        MainWindow window = stage.Window;
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Plc.Turn(("ReceiveAble", true));
        stage.Pass(1);
        stage.Click("시험 중지");
        window.Size = window.MinimumSize;
        RunWindow.Drain();
        StatusTextWidget note = All<StatusTextWidget>(window).Single(label => label.Visible && label.Text.StartsWith("켜 둔 신호 ", StringComparison.Ordinal) && label.Text.EndsWith("남았습니다.", StringComparison.Ordinal));
        Assert.True(note.GetPreferredSize(Size.Empty).Width <= note.Width, $"안내 칸 {note.Width}, 필요 {note.GetPreferredSize(Size.Empty).Width}");
        window.ClientSize = new Size(1440, 900);
        RunWindow.Drain();
        Assert.NotNull(stage.Button("속도 1배"));
    });

    [Fact]
    public void The_note_on_signals_left_on_is_not_cut_beside_every_button_of_the_results() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        MainWindow window = stage.Window;
        Start("시험 시작");
        stage.Click("시험 중지");
        stage.Click("신호 모두 끄기");
        stage.Pass(2);
        window.ShowTab("result");
        stage.Click("새 기록 만들기");
        window.ShowTab("scenario");
        stage.Plc.Turn(("ReceiveAble", false));
        Start("다시 시험");
        // 결과 화면을 보는 동안 연결이 끊겨 시험이 끝나고, 다시 연결해 꺼도 신호가 남는다.
        window.ShowTab("result");
        stage.Plc.Report(ConnectionState.Lost, "끊겼습니다.");
        RunWindow.Drain();
        Assert.Null(window.Run);
        stage.Plc.Report(ConnectionState.Connected);
        RunWindow.Drain();
        window.ShowTab("scenario");
        stage.Plc.Stuck.Add("SendAble");
        stage.Click("신호 모두 끄기");
        stage.Pass(2);
        window.ShowTab("result");
        window.Size = window.MinimumSize;
        RunWindow.Drain();

        Assert.All(new[] { "새 결과 보기", "시나리오 열기", "기록 비교", "로그 비교", "CSV로 저장", "보고서 보기" }, name => Assert.NotNull(stage.Button(name)));
        Assert.Equal("켜 둔 신호 1개가 아직 ON입니다.", window.SavedText);
        StatusTextWidget note = All<StatusTextWidget>(window).Single(label => label.Visible && label.Text == window.SavedText);
        Assert.True(note.GetPreferredSize(Size.Empty).Width <= note.Width, $"안내 칸 {note.Width}, 필요 {note.GetPreferredSize(Size.Empty).Width}");

        void Start(string button)
        {
            stage.Click(button);
            stage.Pass(0.3);
            stage.Plc.Turn(("ReceiveAble", true));
            stage.Pass(1);
        }
    });

    [Fact]
    public void Nothing_else_can_be_changed_during_a_run() => RunWindow.On(Cim, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        var list = Find<ScenarioList>(window);
        stage.Click("시험 시작");
        Assert.False(Find<SelectWidget>(window).Enabled);
        Assert.False(Find<SegmentedControlWidget>(window).Enabled);
        Assert.False(stage.Button("프로필 열기")!.Enabled);
        PressIn(list, Keys.Down);
        Press(window, Keys.Right);
        window.MoveTo(0);
        window.TogglePlay();
        Assert.Equal(("S02-1", 2, false), (window.Plan!.Scenario.Id, window.Position, window.Playing));

        window.ShowTab("link");
        RunWindow.Drain();
        Assert.Equal(LinkHold.Run, Hold(stage, "eqp"));
        Assert.True(stage.Shows("시험 중에는 연결을 바꿀 수 없습니다."));
        Assert.False(stage.Button("모두 끊기")!.Enabled);
        stage.Click("시험 화면 열기");
        Assert.NotNull(stage.Button("시험 중지"));
    });

    [Fact]
    public void A_run_needs_its_connections_first_unless_it_starts_with_them() => RunWindow.On(Cim, "S02-1", stage =>
    {
        Assert.False(stage.Button("시험 시작")!.Enabled);
        Assert.True(stage.Shows("먼저 연결하세요."));
        stage.Click("연결 화면 열기");
        Assert.Equal("link", Find<TabStripWidget>(stage.Window).SelectedTabId);
        stage.Window.ShowTab("scenario");
        stage.Window.ShowScenario(stage.Window.Plan!.Profile.Scenarios.Single(item => item.Fresh));
        Assert.True(stage.Shows("시작하면 연결부터 합니다."));
        stage.Click("시험 시작");
        Assert.Equal(0, stage.Window.Run!.Position);
        Assert.True(stage.Eqp.Started);
    }, connected: false);

    [Fact]
    public void Closing_during_a_run_asks_first_and_waits_for_it_to_end() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        stage.Click("시험 시작");
        stage.Pass(1);
        stage.Asked.Clear();
        stage.Says = false;
        stage.Window.Close();
        Assert.Equal("시험 중입니다. 시험을 중지하고 닫을까요?", Assert.Single(stage.Asked));
        Assert.NotNull(stage.Window.Run);

        // 시험은 중지하지만 켜 둔 신호가 남았으므로 한 번 더 묻는다.
        stage.OnAsk = card => stage.Says = card.Question.StartsWith("시험 중", StringComparison.Ordinal);
        stage.Window.Close();
        RunWindow.Drain();
        Assert.Equal("설비에 켜 둔 신호 1개가 남았습니다. 끄지 않고 닫을까요?", stage.Asked[^1]);
        Assert.Equal((null, true), (stage.Window.Run, stage.Window.Visible));

        (stage.OnAsk, stage.Says) = (null, true);
        stage.Window.Close();
        Assert.False(stage.Window.Visible);
        Assert.True(stage.Plc.Closed);
    });

    [Fact]
    public void Closing_asks_before_a_result_that_was_not_saved_is_lost() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        string folder = BlockRecords(stage);
        stage.Click("시험 시작");
        stage.Pass(1);
        stage.Asked.Clear();
        stage.OnAsk = card => stage.Says = card.Question.StartsWith("시험 중입니다.", StringComparison.Ordinal);
        stage.Window.Close();
        RunWindow.Drain();
        Assert.Equal(["시험 중입니다. 시험을 중지하고 닫을까요?", "저장하지 못한 시험 기록이 1개 있습니다. 저장하지 않고 닫을까요?"], stage.Asked);
        Assert.Equal((null, true), (stage.Window.Run, stage.Window.Visible));
        Assert.StartsWith("시험 기록을 저장하지 못했습니다.", stage.Window.NoticeText, StringComparison.Ordinal);

        // 사유를 해결하고 다시 닫으면 저장한 뒤 묻지 않고 닫는다.
        File.Delete(folder);
        stage.Asked.Clear();
        stage.Window.Close();
        Assert.Empty(stage.Asked);
        Assert.False(stage.Window.Visible);
        Assert.Single(Directory.GetFiles(folder, "*.json"));
    });

    [Fact]
    public void A_result_that_cannot_be_saved_does_not_keep_the_window_open() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        BlockRecords(stage);
        stage.Click("시험 시작");
        stage.Pass(1);
        stage.Window.Run!.Stop();
        RunWindow.Drain();
        stage.Asked.Clear();
        stage.Window.Close();
        Assert.Equal("저장하지 못한 시험 기록이 1개 있습니다. 저장하지 않고 닫을까요?", Assert.Single(stage.Asked));
        Assert.False(stage.Window.Visible);
    });

    /// <summary>기록 폴더와 같은 이름의 파일을 두어 기록을 저장하지 못하게 한다.</summary>
    private static string BlockRecords(RunWindow stage)
    {
        string folder = stage.Window.Book.Folder!;
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        Directory.CreateDirectory(Path.GetDirectoryName(folder)!);
        File.WriteAllText(folder, string.Empty);
        return folder;
    }

    [Fact]
    public void A_lost_connection_is_not_blamed_on_the_target() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        stage.Click("시험 시작");
        stage.Pass(1);
        stage.Eqp.Report(ConnectionState.Lost, "설비가 연결을 끊었습니다.");
        RunWindow.Drain();
        Assert.Equal((RunVerdict.Stopped, "중단"), (stage.Window.Record!.Verdict, stage.ResultOf("S02-1")));
        Assert.NotNull(stage.Button("연결 화면 열기"));
    });

    [Fact]
    public void Every_step_of_a_run_and_its_record_can_be_shown_at_every_size() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        stage.Window.Size = stage.Window.MinimumSize;
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Plc.Turn(("ReceiveStart", true));
        stage.Pass(1);
        stage.Plc.Turn(("ReceiveAble", true));
        RunWindow.Drain();
        for (int position = 0; position < stage.Window.Plan!.Visible.Count; position++)
        {
            stage.Window.MoveTo(position);
            foreach (OperatorStateBannerWidget banner in All<OperatorStateBannerWidget>(stage.Window).Where(banner => banner.Visible))
            {
                Assert.True(banner.Height >= banner.PreferredHeight, "상자의 글이 잘립니다.");
                Assert.True(banner.ReasonLabel.Bottom <= banner.StateLayout.Height, "상자의 글이 잘립니다.");
                Assert.Equal(banner.BackColor, banner.StateLayout.BackColor);
            }
        }

        Assert.Equal("NG", stage.ResultOf("S05-1"));
        Assert.Contains(StepDetails.Items(stage.Window.Plan, 3, stage.Window.Record, null), item => item is { Name: "실제", Value: "순서 다름" });
    });

    [Theory]
    [InlineData(null)]
    [InlineData("다름")]
    public void Answer_buttons_stay_whole_when_the_window_changes_size(string? pressed) => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        window.Size = new Size(1920, 1080);
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Accept();
        stage.Pass(70);
        if (pressed is not null) stage.Click(pressed);
        AnswerPanel panel = Find<AnswerPanel>(window);
        List<int> banners = [];
        // 글의 줄 수가 바뀌는 크기를 오간다. 최대화했다가 되돌리는 것과 같다.
        foreach (Size size in new[] { new Size(1920, 1080), new Size(1280, 800), new Size(1920, 1080), window.MinimumSize })
        {
            window.Size = size;
            Application.DoEvents();
            banners.Add(All<OperatorStateBannerWidget>(panel).Where(banner => banner.Visible).Sum(banner => banner.Height));
            // 답 칸은 든 것과 높이가 같아야 한다. 모자라면 단추가 잘리고, 남으면 아래 설명과 벌어진다.
            Assert.True(BottomOf(panel) == panel.ClientSize.Height, $"창 {size}: 답 칸의 높이 {panel.ClientSize.Height}, 든 것의 끝 {BottomOf(panel)}");
            Assert.True(BottomOf(panel.Parent!) <= panel.Parent!.ClientSize.Height, $"창 {size}: 설명 칸의 높이 {panel.Parent!.ClientSize.Height}, 든 것의 끝 {BottomOf(panel.Parent!)}");
        }

        Assert.True(banners[1] > banners[0], "좁은 창에서 글의 줄이 늘지 않아 이 시험이 보려는 것을 보지 못합니다.");

        static int BottomOf(Control stack) => stack.Controls.Cast<Control>().Where(control => control.Visible).Max(control => control.Bottom + control.Margin.Bottom) + stack.Padding.Bottom;
    });

    private static LinkHold Hold(RunWindow stage, string link) =>
        stage.Window.HoldOf(stage.Window.Desk.ItemsOf(stage.Window.Plan!.Profile, stage.Window.Plan.Mode).Single(item => item.Setup.Link.Id == link));
}
