using System.Text;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;
using ConnectionState = NexaTestBench.Links.ConnectionState;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>이어서 시험, 기록 삭제, 연결 기록, 단축키, 초점.</summary>
public sealed class EaseTests
{
    private const int Equipment = 1;

    [Fact]
    public void Runs_go_on_in_order_and_stop_at_the_first_that_is_not_OK() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        MainWindow window = stage.Window;
        Assert.True(stage.Shows("OK 0 / 8"));
        stage.Click("이어서 시험");
        Assert.Equal("S01", window.Run!.Plan.Scenario.Id);
        Assert.True(stage.Shows("이어서 시험 1 / 8 · "));
        // 처음부터 다시 연결하는 시나리오라서 새로 열린 연결이 접속한다.
        stage.Pass(0.5);
        stage.Eqp.Report(ConnectionState.Connected);
        stage.Pass(1);
        stage.Plc.Report(ConnectionState.Connected);
        stage.Plc.Turn(("Alive", true), ("NetReady", true), ("Emergency", true), ("TransferPermit", true));
        stage.Pass(0.5);

        // 다음 시나리오도 보내기 전에 따로 묻는다.
        Assert.Equal("S02-1", window.Run!.Plan.Scenario.Id);
        Assert.Single(stage.Asked);
        stage.Pass(0.3);
        stage.Eqp.Frame("REP", "RGET", "CMD-0000|NAK", 49);
        RunWindow.Drain();
        Assert.Null(window.Run);
        Assert.Equal("이어서 시험: 8개 가운데 1개가 OK입니다. S02-1 글라스 꺼내기 (GET)에서 멈췄습니다. 결과: NG", window.NoticeText);
        Assert.True(stage.Shows("OK 1 / 8"));

        // OK인 S01은 건너뛰고, 묻는 창에서 취소하면 시작하지 않는다.
        stage.Says = false;
        stage.Click("이어서 시험");
        Assert.Null(window.Run);
        Assert.Equal("이어서 시험: 7개 가운데 0개가 OK입니다. S02-1 글라스 꺼내기 (GET) 앞에서 취소했습니다.", window.NoticeText);
        Assert.True(stage.Button("이어서 시험")!.Enabled);
    });

    [Fact]
    public void One_scenario_is_repeated_until_it_is_not_OK() => RunWindow.On(Equipment, "S01", stage =>
    {
        MainWindow window = stage.Window;
        stage.Says = false;
        stage.Click("반복 시험");
        Assert.Equal((null, 0), (window.Run, window.Book.Sessions.Count));

        stage.Says = true;
        stage.OnAsk = card => Find<SelectWidget>(card).SelectedIndex = 0;
        stage.Click("반복 시험");
        stage.OnAsk = null;
        for (int round = 1; round <= 2; round++)
        {
            Assert.Equal("S01", window.Run!.Plan.Scenario.Id);
            Assert.True(stage.Shows($"반복 시험 {round} / 5 · "), $"{round}번째");
            // 처음부터 다시 연결하는 시나리오라서 새로 열린 연결이 접속한다.
            stage.Pass(0.5);
            stage.Eqp.Report(ConnectionState.Connected);
            stage.Pass(1);
            stage.Plc.Report(ConnectionState.Connected);
            stage.Plc.Turn(("Alive", true), ("NetReady", true), ("Emergency", true), ("TransferPermit", true));
            stage.Pass(0.5);
        }

        Assert.True(stage.Shows("반복 시험 3 / 5 · "));
        Assert.False(stage.Button("반복 시험")!.Enabled);
        window.Run!.Stop();
        stage.Pass(1);
        Assert.Null(window.Run);
        Assert.Equal("반복 시험 S01: 5번 가운데 2번이 OK입니다. 3번째에서 멈췄습니다. 결과: 중단", window.NoticeText);
        Assert.Equal([RunVerdict.Pass, RunVerdict.Pass, RunVerdict.Stopped], Assert.Single(window.Book.Sessions).Runs.Select(run => run.Verdict));
    });

    [Fact]
    public void A_repeat_goes_on_after_NG_only_when_chosen_and_shows_the_times() => RunWindow.On(0, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        stage.OnAsk = card =>
        {
            SelectWidget[] picks = [.. All<SelectWidget>(card)];
            Assert.Equal(["횟수", "NG나 확인 못 함이 나오면"], picks.Select(pick => pick.AccessibleName));
            (picks[0].SelectedIndex, picks[1].SelectedIndex) = (0, 1);
        };
        stage.Click("반복 시험");
        for (int round = 1; round <= 5; round++)
        {
            Assert.True(stage.Shows($"반복 시험 {round} / 5 · "), $"{round}번째");
            // 두 번은 다른 곳에서 꺼내라고 한다.
            stage.Eqp.Frame("REQ", "RGET", $"FLD-000{round}|L|{(round is 2 or 4 ? "P02:01" : "P01:01")}|ARM:L|LOT-7|GL-77");
            RunWindow.Drain();
            if (round is 2 or 4) continue;
            stage.Pass(5);
            stage.Click(round == 5 ? "확인 못 함" : "맞음");
            stage.Completed($"FLD-000{round}", "GL-77", "LOT-7");
            stage.Pass(1);
        }

        Assert.Null(window.Run);
        Assert.Equal("반복 시험 S02-1: 5번 가운데 2번이 OK입니다. NG 2번. 확인 필요 1번.", window.NoticeText);
        IReadOnlyList<StepTimes> times = ResultTable.TimesOf(Assert.Single(window.Book.Sessions).Runs);
        Assert.Equal(2, times.Sum(step => step.Failed));

        window.ShowTab("result");
        RunWindow.Drain();
        PropertyListWidget list = All<PropertyListWidget>(window.Results).Single(item => item.AccessibleName == "모든 회차의 단계별 시간");
        Assert.True(list.Visible);
        Assert.Equal(times.Select(step => $"{step.Position}단계"), list.Items.Select(item => item.Name));

        // 고른 것은 다음에 물을 때도 그대로다.
        stage.Says = false;
        stage.OnAsk = card => Assert.Equal(1, All<SelectWidget>(card).Last().SelectedIndex);
        window.ShowTab("scenario");
        stage.Click("반복 시험");
    });

    [Fact]
    public void A_repeat_with_real_equipment_cannot_go_on_after_NG() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        stage.Says = false;
        stage.OnAsk = card => Assert.Equal("횟수", Assert.Single(All<SelectWidget>(card)).AccessibleName);
        stage.Click("반복 시험");
        Assert.Single(stage.Asked);
    });

    [Fact]
    public void A_person_looking_elsewhere_is_called_once_and_can_answer_with_a_key() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        (int called, bool watched) = (0, false);
        (window.Flash, window.IsWatched) = (() => called++, () => watched);
        string name = window.Text;
        for (int round = 0; round < 2; round++)
        {
            stage.Click(round == 0 ? "시험 시작" : "다시 시험");
            // 묻지 않을 때의 숫자 키는 아무 일도 하지 않는다.
            Press(window, Keys.D1);
            Assert.Equal(name, window.Text);
            stage.Pass(0.3);
            stage.Accept();
            stage.Pass(5);
            Assert.Equal(1, called);
            Assert.Equal($"답 필요 · S02-1 · {name}", window.Text);
            if (round == 0)
            {
                // 누르고 있어서 되풀이된 키는 쓰지 않는다.
                Assert.False(Press(window, Keys.D1, repeated: true));
                Assert.NotNull(window.Run);
                Assert.True(Press(window, Keys.D1));
            }
            else
            {
                Assert.True(Press(window, Keys.NumPad2));
                RunWindow.Drain();
                // 까닭을 적는 동안의 숫자는 답이 아니다.
                Press(window, Keys.D1);
                Assert.NotNull(window.Run);
                stage.Click("NG로 기록");
            }

            RunWindow.Drain();
            Assert.Null(window.Run);
            Assert.Equal((round == 0 ? RunVerdict.Pass : RunVerdict.Fail, name), (window.Record!.Verdict, window.Text));
            // 창을 보고 있으면 부르지 않는다.
            watched = true;
        }
    });

    [Fact]
    public void Steps_come_before_the_signal_chart_in_a_small_window() => OnWindow(window =>
    {
        window.ShowScenario(window.Plan!.Profile.Scenarios.Single(item => item.Id == "S05-1"));
        var signals = Find<PioTimingChartWidget>(window);
        var chart = All<SequenceChartWidget>(window).Single(item => item.AccessibleName == "시나리오 차트");
        Assert.True(signals.Visible);
        window.Size = window.MinimumSize;
        RunWindow.Drain();
        Assert.False(signals.Visible);
        int tall = chart.Height;
        Assert.True(tall >= window.LogicalToDeviceUnits(44 + (5 * 48)), $"차트 높이 {tall}");

        // 사람이 펼치면 크기가 바뀌어도 그대로 둔다.
        Click(window, "신호 차트 펼치기");
        Assert.True(signals.Visible);
        Assert.True(chart.Height < tall);
        window.Height += 10;
        RunWindow.Drain();
        Assert.True(signals.Visible);
        Click(window, "신호 차트 접기");
        window.ClientSize = new Size(1440, 900);
        RunWindow.Drain();
        Assert.False(signals.Visible);

        window.ShowScenario(window.Plan.Profile.Scenarios.Single(item => item.Id == "S01"));
        Assert.DoesNotContain(All<ButtonWidget>(window), button => button.Visible && button.Text.StartsWith("신호 차트", StringComparison.Ordinal));
    });

    [Fact]
    public void Every_reason_a_profile_was_not_opened_can_be_read_and_copied() => OnWindow(window =>
    {
        string? copied = null;
        window.Copy = text => copied = text;
        QuestionCard? asked = null;
        window.Ask = card =>
        {
            asked = card;
            return true;
        };
        string path = Temporary(window.Plan!.Profile.Written.Replace("\"expect\"", "\"expects\"", StringComparison.Ordinal));
        Assert.False(window.OpenProfile(path));
        Click(window, "모두 보기");
        Assert.True(asked!.Facts.Count > 5);
        Assert.All(asked.Facts, fact => Assert.Contains(fact.Value, copied, StringComparison.Ordinal));

        Assert.True(window.OpenProfile(Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json")));
        Assert.DoesNotContain(All<ButtonWidget>(window), button => button.Visible && button.Text == "모두 보기");
    });

    [Fact]
    public void Scenario_names_break_between_words() => RunWindow.On(Equipment, "S01", stage =>
    {
        stage.Window.Size = stage.Window.MinimumSize;
        RunWindow.Drain();
        var list = Find<ScenarioList>(stage.Window);
        list.Columns[0].Width += list.LogicalToDeviceUnits(60);
        for (int row = 0; row < list.RowCount; row++)
        {
            string name = (string)list[1, row].Value!, shown = (string)list[1, row].FormattedValue!;
            Assert.Equal(name, shown.ReplaceLineEndings(" "));
        }

        Assert.Contains(Enumerable.Range(0, list.RowCount), row => ((string)list[1, row].FormattedValue!).Contains('\n', StringComparison.Ordinal));
        // 줄 높이는 나눈 줄 수만큼이다.
        RunWindow.Drain();
        foreach (int row in Enumerable.Range(0, list.RowCount).Where(row => ((string)list[1, row].Value!).Length > 0))
        {
            int lines = ((string)list[1, row].FormattedValue!).ReplaceLineEndings("\n").Split('\n').Length;
            Assert.InRange(list.Rows[row].Height, list.LogicalToDeviceUnits(18 * lines), list.LogicalToDeviceUnits(16 + (20 * lines)));
        }
    });

    [Fact]
    public void A_name_cut_in_the_editor_list_is_shown_whole_on_hover() => OnWindow(_ =>
    {
        using var form = new Form { ClientSize = new Size(260, 200), StartPosition = FormStartPosition.Manual, Location = new Point(-8000, -8000) };
        var list = new PickList("시나리오") { Dock = DockStyle.Fill };
        form.Controls.Add(list);
        form.Show();
        const string Long = "이름이 아주 길어서 목록의 칸에는 다 들어가지 않는 시나리오";
        list.Show([new PickRow("짧은 이름", "3단계"), new PickRow(Long, "3단계"), new PickRow(Long, "3단계", Inner: true)], 0);
        RunWindow.Drain();
        Assert.Equal([Long, Long], Enumerable.Range(1, 2).Select(row => list[0, row].ToolTipText));
    });

    [Fact]
    public void The_hint_of_an_empty_log_does_not_look_selected() => OnWindow(window =>
    {
        window.ShowTab("link");
        RunWindow.Drain();
        DataGridView log = All<DataGridView>(window).Single(grid => grid.Visible && grid.RowCount == 1);
        DataGridViewCell cell = log.Rows[0].Cells.Cast<DataGridViewCell>().Single(item => item.FormattedValue is "아직 연결한 적이 없습니다.");
        DataGridViewCellStyle? painted = null;
        log.CellFormatting += (_, e) => painted = e.CellStyle;
        _ = cell.FormattedValue;
        Assert.Equal((painted!.BackColor, painted.ForeColor), (painted.SelectionBackColor, painted.SelectionForeColor));
        Assert.Equal([cell.OwningColumn], log.Columns.Cast<DataGridViewColumn>().Where(column => column.Visible));

        // 기록이 생기면 시각과 연결 칸이 돌아온다.
        Click(window, "모두 연결");
        RunWindow.Drain();
        Assert.All(log.Columns.Cast<DataGridViewColumn>(), column => Assert.True(column.Visible));
    });

    [Fact]
    public void Every_line_starts_at_the_same_left_edge() => OnWindow(window =>
    {
        foreach (string tab in new[] { "scenario", "link", "result" })
        {
            window.ShowTab(tab);
            RunWindow.Drain();
            Control[] first = [.. All<Control>(window).Where(control => control is StatusTextWidget or ButtonWidget && control.Visible && control.Text.Length > 0 && Left(control) < 40)];
            Assert.NotEmpty(first);
            // 글자만 있는 위젯은 안쪽 여백 4를 더해야 단추와 같은 자리다.
            Assert.All(first, control => Assert.True(Left(control) + (control is ButtonWidget ? 0 : 4) == 16, $"{tab} {control.Text}: {Left(control)}"));
        }

        int Left(Control control) => window.PointToClient(control.PointToScreen(Point.Empty)).X;
    });

    [Fact]
    public void Opening_a_record_does_not_move_the_chart() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        SequenceChartWidget chart = All<SequenceChartWidget>(stage.Window).Single(item => item.AccessibleName == "시나리오 차트");
        int before = chart.Top;
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Accept();
        stage.Pass(5);
        Press(stage.Window, Keys.D1);
        RunWindow.Drain();
        Assert.NotNull(stage.Button("기록 닫기"));
        Assert.Equal(before, chart.Top);
    });

    private static void Click(MainWindow window, string text)
    {
        All<ButtonWidget>(window).Single(button => button.Visible && button.Text == text).PerformClick();
        RunWindow.Drain();
    }

    [Fact]
    public void A_record_is_deleted_only_after_asking() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        var discarded = new List<string>();
        window.Discard = path =>
        {
            discarded.Add(path);
            File.Delete(path);
        };
        Assert.Null(stage.Button("기록 삭제"));
        Fail(stage);
        RunSession session = Assert.Single(window.Book.Sessions);
        string wire = window.Book.WireOf(Assert.Single(session.Runs))!;
        Assert.True(File.Exists(wire), wire);
        window.ShowTab("result");
        stage.Says = false;
        stage.Click("기록 삭제");
        Assert.Same(session, Assert.Single(window.Book.Sessions));
        Assert.Empty(discarded);

        stage.Says = true;
        TextFieldWidget memo = All<TextFieldWidget>(window.Results).Last(field => field.Visible);
        memo.Text = "지울 기록";
        stage.Click("기록 삭제");
        // 시험하는 동안 오간 것을 적은 파일도 함께 버린다.
        Assert.Equal([session.File!, wire], discarded);
        Assert.Empty(window.Book.Sessions);
        Assert.Null(window.Results.Session);
        Assert.Null(window.Record);
        Assert.Equal(string.Empty, stage.ResultOf("S02-1"));
        Assert.Null(stage.Button("기록 삭제"));
        Assert.Equal($"{session.Name} 기록을 휴지통으로 옮겼습니다.", window.SavedText);
        // 적다 만 메모를 저장하는 시계가 지운 파일을 다시 만들지 않는다.
        Thread.Sleep(900);
        RunWindow.Drain();
        Assert.Empty(Directory.GetFiles(window.Book.Folder!));
    });

    [Fact]
    public void Opening_a_screen_does_not_put_the_focus_on_a_button_that_changes_something() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        stage.Click("결과 열기");
        Assert.Same(window.Results.Grid, Deepest(window));
        Assert.True(Press(window, Keys.Control | Keys.D1));
        Assert.Same(window.Links.Map, Deepest(window));
        Assert.True(Press(window, Keys.Control | Keys.D2));
        Assert.IsType<SequenceChartWidget>(Deepest(window));

        // 메모를 적는 동안 시험이 끝나도 초점을 옮기지 않는다.
        Assert.True(Press(window, Keys.Control | Keys.D3));
        TextFieldWidget memo = All<TextFieldWidget>(window.Results).Last(field => field.Visible);
        memo.Select();
        Control typing = Deepest(window);
        window.ShowTab("result");
        Assert.Same(typing, Deepest(window));
    });

    [Fact]
    public void F5_starts_only_where_the_scenario_is_shown() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        window.ShowTab("link");
        Press(window, Keys.F5);
        RunWindow.Drain();
        Assert.Empty(stage.Asked);
        window.ShowTab("scenario");
        Press(window, Keys.F5);
        RunWindow.Drain();
        Assert.Single(stage.Asked);
        Assert.NotNull(window.Run);
        Press(window, Keys.Shift | Keys.F5);
        stage.Pass(1);
        Assert.Equal((null, RunVerdict.Stopped), (window.Run, window.Record!.Verdict));

        stage.OnAsk = card => Assert.Equal(["닫기"], All<ButtonWidget>(card).Where(button => button.Enabled && button.Text.Length > 0).Select(button => button.Text));
        Press(window, Keys.F1);
        Assert.Equal("NexaTestBench 사용 방법", stage.Asked[^1]);
        stage.OnAsk = null;
    });

    [Fact]
    public void The_connection_log_keeps_the_chosen_row_and_is_saved_as_CSV() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        window.ShowTab("link");
        RunWindow.Drain();
        DataGridWidget log = window.Links.Log;
        string first = (string)log[2, 0].Value!;
        log.ClearSelection();
        log.Rows[0].Selected = true;
        stage.Eqp.Report(ConnectionState.Failed, "127.0.0.1:17000에서 접속을 받지 않습니다. 설비 EQP가 실행 중인지, 포트가 맞는지 확인하세요. 방화벽도 확인하세요.");
        RunWindow.Drain();
        Assert.Equal(first, Assert.Single(log.SelectedRows.Cast<DataGridViewRow>()).Cells[2].Value);
        Assert.Contains(first, log.GetClipboardContent()?.GetText(), StringComparison.Ordinal);
        Assert.Equal(window.Desk.LogOf(window.Plan!.Profile).Select(entry => entry.Text), log.Rows.Cast<DataGridViewRow>().Select(row => (string)row.Cells[2].Value!));

        // 까닭이 길면 줄을 바꿔 다 보인다.
        window.Size = window.MinimumSize;
        RunWindow.Drain();
        Assert.True(log.Rows[0].Height > log.Rows[log.RowCount - 1].Height * 3 / 2, $"{log.Rows[0].Height} / {log.Rows[log.RowCount - 1].Height}");

        string path = Path.Combine(Directory.CreateTempSubdirectory("scenario-log-").FullName, "log.csv");
        window.SaveAs = (_, _) => path;
        stage.Click("CSV로 저장");
        byte[] bytes = File.ReadAllBytes(path);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        string[] lines = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.StartsWith("시각,연결,내용", lines[0], StringComparison.Ordinal);
        Assert.Equal(log.RowCount + 1, lines.Length);
        Assert.Contains("방화벽도 확인하세요.", lines[^1], StringComparison.Ordinal);
    });

    [Fact]
    public void The_log_can_be_searched_by_connection_and_text() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        window.ShowTab("link");
        RunWindow.Drain();
        DataGridView log = window.Links.Log;
        Assert.Equal(["모든 연결", "설비 명령", "설비 신호", "테스터"], window.Links.Who.Items.Cast<object>().Select(item => item.ToString()));
        int all = log.RowCount;
        // 내용에 맞추는 칸은 기록이 쌓이면 화면을 멈추게 한다. 폭을 정해 두되 글자는 다 들어가야 한다.
        Assert.All(log.Columns.Cast<DataGridViewColumn>(), column => Assert.NotEqual(DataGridViewAutoSizeColumnMode.AllCells, column.InheritedAutoSizeMode));
        Assert.All(log.Rows.Cast<DataGridViewRow>().SelectMany(row => new[] { row.Cells[0], row.Cells[1] }), cell => Assert.True(cell.PreferredSize.Width <= cell.OwningColumn!.Width, $"{cell.Value}: {cell.PreferredSize.Width} > {cell.OwningColumn.Width}"));

        window.Links.Who.SelectedIndex = 2;
        Assert.InRange(log.RowCount, 1, all - 1);
        Assert.All(log.Rows.Cast<DataGridViewRow>(), row => Assert.Equal("설비 신호", row.Cells[1].Value));

        window.Links.Find.Text = "거절";
        Assert.Equal("찾는 기록이 없습니다.", Assert.Single(log.Rows.Cast<DataGridViewRow>()).Cells[2].Value);
        Assert.False(stage.Button("CSV로 저장")!.Enabled);
        Assert.True(window.Links.Find.Visible);

        // 거르는 동안에도 맞는 새 줄만 들어온다.
        stage.Eqp.Report(ConnectionState.Failed, "설비가 거절했습니다.");
        RunWindow.Drain();
        Assert.Equal("찾는 기록이 없습니다.", Assert.Single(log.Rows.Cast<DataGridViewRow>()).Cells[2].Value);
        stage.Plc.Report(ConnectionState.Failed, "PLC가 거절했습니다.");
        RunWindow.Drain();
        Assert.Equal("PLC가 거절했습니다.", Assert.Single(log.Rows.Cast<DataGridViewRow>()).Cells[2].Value);

        string path = Path.Combine(Directory.CreateTempSubdirectory("scenario-log-").FullName, "log.csv");
        window.SaveAs = (_, _) => path;
        stage.Click("CSV로 저장");
        Assert.Equal(2, File.ReadAllLines(path).Length);
        Assert.Contains("찾은 연결 기록 1줄", window.NoticeText, StringComparison.Ordinal);

        window.Links.Find.Text = string.Empty;
        window.Links.Who.SelectedIndex = 0;
        Assert.Equal(all + 2, log.RowCount);
    });

    [Fact]
    public void Lines_that_come_together_are_drawn_together_and_none_is_lost() => OnWindow(window =>
    {
        window.ShowTab("link");
        RunWindow.Drain();
        DataGridView log = window.Links.Log;
        int drawn = 0;
        log.RowsAdded += (_, _) => drawn++;
        for (int line = 0; line < 2100; line++) window.Desk.Note(window.Plan!.Profile, $"줄 {line}");
        WaitFor(() => log.Rows[0].Cells[2].Value is "줄 2099", "마지막 줄");
        // 한 줄마다 그리면 2,100번이다. 느린 PC에서도 0.1초에 한 번을 넘지 않는다.
        Assert.InRange(drawn, 1, 200);
        Assert.Equal(window.Desk.LogOf(window.Plan!.Profile).Select(entry => entry.Text), log.Rows.Cast<DataGridViewRow>().Select(row => (string)row.Cells[2].Value!));

        // 다른 화면을 보는 동안 온 것은 돌아왔을 때 보인다.
        window.ShowTab("scenario");
        window.Desk.Note(window.Plan.Profile, "안 보는 동안");
        window.ShowTab("link");
        WaitFor(() => log.Rows[0].Cells[2].Value is "안 보는 동안", "안 보는 동안 온 줄");
    });

    [Theory]
    [InlineData(1100, true)]
    [InlineData(1600, false)]
    public void Signals_take_one_column_when_two_would_cut_their_names(int width, bool single) => OnWindow(window =>
    {
        window.ShowTab("link");
        window.Width = width;
        Application.DoEvents();
        LampBoardWidget lamps = window.Links.Lamps;
        Assert.Equal(single, lamps.SingleColumn);
        Assert.Equal(window.Plan!.Profile.Signals.Count, lamps.LeftItems.Count + lamps.RightItems.Count);
    });

    private static Control Deepest(ContainerControl window)
    {
        Control focused = window;
        while (focused is ContainerControl { ActiveControl: { } inner }) focused = inner;
        return focused;
    }

    private static void Fail(RunWindow stage)
    {
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Eqp.Frame("REP", "RGET", "CMD-0000|NAK", 49);
        RunWindow.Drain();
        Assert.Null(stage.Window.Run);
    }
}
