using System.Text;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using NexaTestBench.Traces;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

public sealed class ResultViewTests
{
    private const int Equipment = 1;

    [Fact]
    public void An_NG_run_is_saved_and_goes_into_a_report_of_NG_only() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Assert.Equal("시험을 시작하면 새 기록을 만들고 자동으로 저장합니다.", window.SavedText);
        Fail(stage);
        window.ShowTab("result");
        ResultView view = window.Results;
        RunSession session = Assert.Single(window.Book.Sessions);
        Assert.Same(session, view.Session);
        Assert.Single(Directory.GetFiles(window.Book.Folder!, "*.json"));
        Assert.Equal($"시험 결과는 {session.Name} 기록에 자동으로 저장됩니다.", window.SavedText);
        Assert.Equal("S02-1", view.Grid.Selected!.Id);
        Assert.True(view.Panel.ChartButton.Enabled);
        // 표의 칸은 직접 그린다. 그리다 오류가 나면 DataGridView가 삼키고 빈 칸을 보이므로 그린 것을 본다.
        Assert.True(InkBelowHeader(view.Grid) > 300, "결과 표의 줄이 그려지지 않았습니다.");

        int total = session.Scenarios.Count();
        Assert.Equal([("All", $"전체 {total}", false), ("Fail", "NG 1", false), ("Unchecked", "확인 필요 0", true), ("NotRun", $"미실행 {total - 1}", false), ("Pass", "OK 0", true)],
            view.Filters.Items.Select(item => (item.Value, item.Label, item.Disabled)));
        view.Filters.SelectedValue = "Fail";
        RunWindow.Drain();
        // NG로 거르면 NG인 항목을 펼쳐 보인다.
        Assert.Equal(2, view.Grid.Lines.Count);
        Assert.StartsWith("S02-1/0/", view.Grid.Lines[1].Id, StringComparison.Ordinal);
        Assert.Equal("보고서와 CSV에 NG 시나리오 1개만 담습니다.", window.SavedText);

        string folder = Directory.CreateTempSubdirectory("scenario-report-").FullName;
        List<string> named = [], opened = [];
        window.SaveAs = (_, name) =>
        {
            named.Add(name);
            return Path.Combine(folder, name);
        };
        window.OpenFile = opened.Add;
        stage.Click("보고서 보기");
        string report = Assert.Single(opened);
        Assert.StartsWith("indexer-vendor-NG-", Path.GetFileName(report), StringComparison.Ordinal);
        Assert.Contains("<h1>시나리오 시험 보고서 · NG만</h1>", File.ReadAllText(report), StringComparison.Ordinal);
        Assert.Equal($"NG만 담은 보고서를 저장하고 웹 브라우저로 열었습니다. {Path.GetFileName(report)}", window.SavedText);
        // 가장 좁은 창에서도 파일 이름까지 보인다.
        window.Size = window.MinimumSize;
        RunWindow.Drain();
        StatusTextWidget note = All<StatusTextWidget>(window).Single(label => label.Visible && label.Text == window.SavedText);
        Assert.True(note.GetPreferredSize(Size.Empty).Width <= note.Width, $"안내 칸 {note.Width}, 필요 {note.GetPreferredSize(Size.Empty).Width}");

        stage.Click("CSV로 저장");
        byte[] csv = File.ReadAllBytes(Path.Combine(folder, named[^1]));
        Assert.Equal([0xEF, 0xBB, 0xBF], csv[..3]);
        string[] lines = Encoding.UTF8.GetString(csv, 3, csv.Length - 3).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, lines.Length);
        Assert.StartsWith("시나리오,시나리오 이름,마지막 결과,회차,단계", lines[0], StringComparison.Ordinal);
        Assert.StartsWith("S02-1,글라스 꺼내기 (GET),NG,1,", lines[1], StringComparison.Ordinal);

        // 그만두면 아무것도 만들지 않는다.
        window.SaveAs = (_, _) => null;
        view.Filters.SelectedValue = "All";
        RunWindow.Drain();
        stage.Click("보고서 보기");
        Assert.Single(opened);
    });

    [Fact]
    public void A_run_that_ends_while_results_are_open_leaves_them_alone() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        ResultView view = window.Results;
        Fail(stage);
        window.ShowTab("result");
        view.Filters.SelectedValue = "Fail";
        RunWindow.Drain();

        window.ShowTab("scenario");
        stage.Click("다시 시험");
        stage.Pass(0.3);
        window.ShowTab("result");
        Assert.NotNull(stage.Button("시험 화면 열기"));
        Assert.False(view.Panel.ChartButton.Enabled);
        Assert.False(stage.Button("새 기록 만들기")!.Enabled);

        stage.Eqp.Frame("REP", "RGET", "CMD-0000|NAK", 49);
        RunWindow.Drain();
        Assert.Null(window.Run);
        Assert.Equal(ResultFilter.Fail, view.Filter);
        Assert.Equal("S02-1 시험 완료. 결과 NG.", window.SavedText);
        Assert.Null(stage.Button("시험 화면 열기"));

        stage.Click("새 결과 보기");
        Assert.Equal(ResultFilter.All, view.Filter);
        Assert.Equal($"시험 결과는 {view.Session!.Name} 기록에 자동으로 저장됩니다.", window.SavedText);
        ResultRow row = ResultTable.RowsOf(view.Session, ResultFilter.All).Single(item => item.Scenario.Id == "S02-1");
        Assert.Equal("2회 시험 · NG 2회", row.Again);
        // 두 번 시험했으면 회차를 고를 수 있다. 최근 것이 위에 있다.
        SelectWidget round = All<SelectWidget>(view.Panel).Single();
        Assert.True(round.Visible);
        Assert.Equal(["2회차 · NG · 마지막", "1회차 · NG"], round.Items.Cast<object>().Select(item => item.ToString()));
    });

    [Fact]
    public void A_record_on_the_chart_opens_in_the_results_and_back() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        RunRecord record = window.Record!;
        int position = window.Position;
        stage.Click("결과 열기");
        Assert.Equal("result", Find<TabStripWidget>(window).SelectedTabId);
        Assert.Equal("S02-1", window.Results.Grid.Selected!.Id);

        window.MoveTo(0);
        stage.Click("차트에서 보기");
        Assert.Equal("scenario", Find<TabStripWidget>(window).SelectedTabId);
        Assert.Same(record, window.Record);
        Assert.Equal(position, window.Position);
    });

    [Fact]
    public void The_filters_keep_the_width_the_widget_measures_at_every_size() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        window.ShowTab("result");
        SegmentedControlWidget filters = window.Results.Filters;
        // 넓은 창은 거르기 5개를 다 보이고, 좁은 창은 고를 수 있는 3개만 보인다.
        foreach ((Size size, int count) in ((Size, int)[])[(new(1920, 1080), 5), (window.MinimumSize, 3)])
        {
            window.Size = size;
            RunWindow.Drain();
            Assert.Equal(count, filters.Items.Count);
            // 위젯은 칸마다 이름 너비와 여백을 잡는다. 결과 화면은 그 너비를 바꾸지 않는다.
            Assert.True(filters.AutoSize);
            Assert.Equal(filters.GetPreferredSize(Size.Empty), filters.Size);
        }
    });

    [Fact]
    public void The_fold_button_leaves_the_line_before_the_filters_shrink() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        window.ShowTab("result");
        SegmentedControlWidget filters = window.Results.Filters;
        ButtonWidget fold = stage.Button("모두 펼치기")!;
        window.Size = window.MinimumSize;
        RunWindow.Drain();
        // 거르기가 다 나오고 개수도 두 자리인 기록.
        filters.Items = [.. new[] { "전체 24", "NG 3", "확인 필요 10", "중단 1", "미실행 5", "OK 5" }.Select(label => new SegmentItem(label, label))];
        foreach (int wider in new[] { 20, 40 })
        {
            window.Width = window.MinimumSize.Width + wider;
            RunWindow.Drain();
            Assert.Equal(6, filters.Items.Count);
            Assert.Equal(filters.GetPreferredSize(Size.Empty), filters.Size);
            Assert.True(fold.Bottom <= filters.Top, $"단추 {fold.Bounds}, 거르기 {filters.Bounds}");
            Assert.True(fold.Right <= fold.Parent!.ClientSize.Width);
            // 결과는 단추의 위가 아니라 왼쪽에 둔다.
            Assert.Contains(fold.Parent.Controls.OfType<StatusTextWidget>(), label => label.Text == "NG" && label.Right <= fold.Left && label.Bottom > fold.Top);
            Assert.All(fold.Parent.Controls.OfType<StatusTextWidget>(), label => Assert.False(label.Bounds.IntersectsWith(fold.Bounds), label.Text));
            // 적는 칸은 이름을 옆에 두어도 잘리지 않는다.
            Assert.All(All<CaptionedInput>(window.Results).SelectMany(All<TextFieldWidget>), input => Assert.True(input.Visible && input.Height >= window.LogicalToDeviceUnits(32) && input.Bottom <= input.Parent!.ClientSize.Height && input.Width > window.LogicalToDeviceUnits(60), $"{input.AccessibleName} {input.Bounds}"));
            Assert.True(window.Results.Grid.DisplayedRowCount(includePartialRow: false) >= 5);
        }

        // 넓히면 다시 한 줄에 놓는다.
        window.Size = new Size(1920, 1080);
        RunWindow.Drain();
        Assert.True(fold.Top < filters.Bottom && fold.Left >= filters.Right, $"단추 {fold.Bounds}, 거르기 {filters.Bounds}");
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_selected_row_keeps_the_color_of_its_result(bool dark) => RunWindow.On(Equipment, "S02-1", stage =>
    {
        if (dark) stage.Click("다크 테마");
        try
        {
            Fail(stage);
            stage.Window.ShowTab("result");
            RunWindow.Drain();
            ResultGrid grid = stage.Window.Results.Grid;
            Assert.Equal("S02-1", grid.Selected!.Id);
            Assert.True(ColoredInResult(grid) > 10, $"고른 줄의 NG 글자에 색이 없습니다. {ColoredInResult(grid)}");

            // 중단은 사람이 볼 것이므로 다른 색으로 남는다.
            stage.Window.ShowTab("scenario");
            stage.Click("다시 시험");
            stage.Pass(0.3);
            stage.Click("시험 중지");
            stage.Pass(1);
            stage.Window.ShowTab("result");
            RunWindow.Drain();
            Assert.Equal(("S02-1", RunVerdict.Stopped), (grid.Selected!.Id, grid.Selected.Row!.Verdict));
            Assert.True(ColoredInResult(grid) > 10, $"고른 줄의 중단 글자에 색이 없습니다. {ColoredInResult(grid)}");
        }
        finally
        {
            if (dark) stage.Click("라이트 테마");
        }
    });

    [Fact]
    public void Records_and_what_was_written_are_there_after_reopening()
    {
        string? folder = null;
        RunWindow.On(Equipment, "S02-1", stage =>
        {
            Fail(stage);
            stage.Window.ShowTab("result");
            All<TextFieldWidget>(stage.Window.Results).Single(input => input.AccessibleName == "시험자").Text = "시험자 갑";
            folder = stage.Window.Book.Folder;
        });

        OnStaThread(() =>
        {
            using var window = new MainWindow(Path.Combine(AppContext.BaseDirectory, "profiles"), LinkFile(), open: _ => new FakeLink(), recordFolder: folder);
            Show(window);
            var modes = Find<SegmentedControlWidget>(window);
            modes.SelectedValue = modes.Items[Equipment].Value;
            window.ShowTab("result");
            RunSession session = Assert.Single(window.Book.Sessions);
            Assert.Equal(("시험자 갑", RunVerdict.Fail), (session.Tester, Assert.Single(session.Runs).Verdict));
            Assert.Same(session, window.Results.Session);
            // 같은 프로필로 시험했으므로 차트로 볼 수 있다.
            Assert.Same(window.Plan!.Profile, session.Profile);
            Assert.True(window.Results.Panel.ChartButton.Enabled);
            window.Close();
        });
    }

    [Fact]
    public void A_record_from_the_command_line_opens_in_its_own_program_and_mode() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        RunSession here = Assert.Single(window.Book.Sessions);
        // 통합 시험 방식으로 다른 폴더에서 시험한 기록.
        var other = new RunBook(Directory.CreateTempSubdirectory("scenario-other-").FullName);
        Profile profile = here.Profile;
        TestMode all = profile.Modes[0];
        var run = new RunRecord(new ScenarioPlan(profile, all, profile.ScenariosOf(all).First()), here.CreatedAt.AddDays(-1), []);
        run.Add(new StepRecord(run.Plan.Visible[0], StepResult.Pass, 0.1));
        run.Close([], []);
        RunSession made = other.Add(run);
        Assert.Null(other.Save(made));

        window.ShowTab("result");
        window.PickRecord = () => made.File;
        stage.Click("가져오기");
        RunSession taken = window.Results.Session!;
        Assert.True(taken.Imported);
        Assert.Equal(all.Id, window.Plan!.Mode.Id);
        Assert.Equal($"{taken.Name} 기록의 사본을 저장했습니다. 새로 시험한 결과는 여기에 넣지 않습니다.", window.SavedText);
        Assert.True(stage.Shows("다른 곳에서 가져온 기록"));
        Assert.EndsWith(" · 가져온 기록", (string)window.Results.Sessions[0, 0].Value!, StringComparison.Ordinal);
        // 끌어다 놓아도 같고, 같은 기록은 한 번만 둔다.
        Assert.True(window.OpenDropped(made.File!));
        Assert.Equal($"이미 있는 기록이라 그것을 엽니다. {taken.Name}", window.SavedText);
        Assert.Equal(2, window.Book.Sessions.Count);

        window.PickRecord = () => Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json");
        stage.Click("가져오기");
        Assert.StartsWith("가져오지 못한 기록: indexer.json\n시험 기록이 아닙니다.", window.NoticeText, StringComparison.Ordinal);
        Assert.Same(taken, window.Results.Session);
    });

    [Fact]
    public void The_list_shows_the_equipment_as_it_is_written() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        Fail(stage);
        stage.Window.ShowTab("result");
        SessionList list = stage.Window.Results.Sessions;
        TextFieldWidget equipment = All<TextFieldWidget>(stage.Window.Results).Single(input => input.AccessibleName == "설비 번호");
        equipment.Text = string.Empty;
        int one = list.Rows[0].Height;
        equipment.Text = "IDX-07";
        Assert.True(list.Rows[0].Height > one);
        Assert.EndsWith(" · IDX-07", (string)list[0, 0].Value!, StringComparison.Ordinal);
    });

    [Fact]
    public void An_import_tells_which_traffic_file_was_not_copied() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        RunSession here = Assert.Single(window.Book.Sessions);
        var other = new RunBook(Directory.CreateTempSubdirectory("scenario-other-").FullName);
        RunSession made = other.Start(here.Profile, here.Mode, here.CreatedAt.AddYears(-1));
        var run = new RunRecord(here.Runs[0].Plan, made.CreatedAt, []);
        run.Add(new StepRecord(run.Plan.Visible[0], StepResult.Pass, 0.1));
        run.Close([], []);
        other.Add(run);
        Assert.Null(other.Save(made));
        string wire = other.WireOf(run)!;
        Directory.CreateDirectory(Path.GetDirectoryName(wire)!);
        File.WriteAllText(wire, "오간 것");

        using (new FileStream(wire, FileMode.Open, FileAccess.Read, FileShare.None)) Assert.True(window.ImportRecord(made.File!));
        RunRecord copied = window.Results.Session!.Runs[0];
        Assert.False(File.Exists(window.Book.WireOf(copied)));
        Assert.Contains(Path.GetFileName(wire), window.NoticeText, StringComparison.Ordinal);
        Assert.Contains("다른 프로그램이 파일 사용 중", window.NoticeText, StringComparison.Ordinal);

        // 사유를 해결한 뒤 다시 가져오면 빠진 것만 채운다.
        Assert.True(window.ImportRecord(made.File!));
        Assert.Equal("오간 것", File.ReadAllText(window.Book.WireOf(copied)!));
        Assert.Empty(window.NoticeText);
        Assert.Equal(2, window.Book.Sessions.Count);
    });

    [Fact]
    public void Every_difference_of_a_compared_record_can_be_read() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        RunSession here = Assert.Single(window.Book.Sessions);
        here.Equipment = "IDX-01";
        var other = new RunBook(Directory.CreateTempSubdirectory("scenario-other-").FullName);
        RunSession made = other.Start(here.Profile, here.Mode, here.CreatedAt.AddYears(-1));
        made.Equipment = "IDX-FIELD-07";
        var run = new RunRecord(here.Runs[0].Plan, made.CreatedAt, []);
        run.Add(new StepRecord(run.Plan.Visible[0], StepResult.Pass, 0.1));
        run.Close([], []);
        other.Add(run);
        Assert.Null(other.Save(made));
        Assert.True(window.ImportRecord(made.File!));

        int shown = 0;
        window.RunCompare = compare =>
        {
            shown++;
            Show(compare);
            NoticeLabelWidget notice = All<NoticeLabelWidget>(compare).Single();
            string[] lines = compare.DifferenceText.Split('\n');
            Assert.Equal(["기록은 다른 곳에서 시험해 가져온 것입니다.", "설비 번호가 다릅니다. IDX-FIELD-07 → IDX-01"], [lines[0][(lines[0].IndexOf(':') + 4)..], lines[1]]);
            Assert.True(notice.Height >= lines.Length * notice.Font.Height, $"{notice.Height}, 글자 {notice.Font.Height}");
            // 연도, 설비 번호, 가져온 기록이 붙어도 이름이 잘리지 않는다.
            foreach (int column in new[] { 2, 3 })
                Assert.True(TextRenderer.MeasureText(compare.Grid.Columns[column].HeaderText, compare.Grid.Columns[column].HeaderCell.Style.Font).Width < compare.Grid.Columns[column].Width, compare.Grid.Columns[column].HeaderText);
            compare.Close();
        };
        stage.Click("기록 비교");
        Assert.Equal(1, shown);
    });

    [Fact]
    public void What_passed_in_a_run_is_compared_with_a_picked_log() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        Fail(stage);
        string wire = window.Book.WireOf(Assert.Single(window.Book.Sessions).Runs[0])!;
        Assert.True(File.Exists(wire), wire);
        window.ShowTab("result");

        (int shown, string? saved, string? opened) = (0, null, null);
        window.SaveAs = (_, name) => saved = Path.Combine(Path.GetDirectoryName(wire)!, name);
        window.OpenFile = path => opened = path;
        window.RunLogCompare = compare =>
        {
            shown++;
            Show(compare);
            // 시험 로그는 보고 있는 시험의 것이 들어 있고, 기준을 고르기 전에는 비교할 수 없다.
            Assert.Equal([wire], compare.Test.Value.Places);
            Assert.StartsWith("S02-1 ", compare.Test.Shown.Text, StringComparison.Ordinal);
            Assert.False(compare.CompareButton.Enabled);
            // 시각 칸이 옆 단추보다 낮게 앉지 않는다.
            foreach (Control time in new[] { compare.Base.Since, compare.Test.Until }) Assert.InRange(time.Top + (time.Height / 2) - (compare.Base.Pick.Top + (compare.Base.Pick.Height / 2)), -1, 1);

            string other = Path.Combine(Path.GetDirectoryName(wire)!, "기준.jsonl");
            string[] lines = File.ReadAllLines(wire);
            File.WriteAllLines(other, lines);
            compare.PickLogs = _ => [other];
            compare.Base.Pick.PerformClick();
            Compared(compare);
            Assert.Equal(TraceVerdict.Same, compare.Comparison!.Verdict);
            Assert.Equal(0, compare.Grid.RowCount);

            // 기준에 비교할 것이 없으면 OK로 세지 않는다. 파일을 다시 고르면 앞의 결과는 지운다.
            File.WriteAllLines(other, lines.Where(line => !line.Contains("\"kind\":\"frame\"", StringComparison.Ordinal)));
            compare.Base.Pick.PerformClick();
            Assert.Null(compare.Comparison);
            Assert.False(compare.ReportButton.Enabled);
            Compared(compare);
            Assert.NotEqual(TraceVerdict.Same, compare.Comparison!.Verdict);
            Assert.True(compare.Grid.RowCount > 0);
            compare.ReportButton.PerformClick();
            Assert.Contains("글라스와 LOT 번호", compare.SummaryText, StringComparison.Ordinal);

            // 잘못 적은 시각은 알리고 앞의 결과를 남기지 않는다.
            compare.Base.Since.Text = "어제";
            Compared(compare);
            Assert.Contains("시각을 읽을 수 없음", compare.NoticeText, StringComparison.Ordinal);
            Assert.Null(compare.Comparison);
            compare.Close();
        };
        stage.Click("로그 비교");
        Assert.Equal(1, shown);
        Assert.Equal(saved, opened);
        Assert.Contains("로그 비교", File.ReadAllText(saved!), StringComparison.Ordinal);

        static void Compared(TraceWindow compare)
        {
            compare.CompareButton.PerformClick();
            Assert.False(compare.CompareButton.Enabled);
            WaitFor(() => compare.CompareButton.Enabled, "로그 비교");
        }
    });

    [Fact]
    public void Two_logs_are_compared_without_a_record() => OnWindow(window =>
    {
        window.ShowTab("result");
        int shown = 0;
        window.RunLogCompare = compare =>
        {
            shown++;
            Show(compare);
            Assert.Empty(compare.Test.Value.Places);
            Assert.False(compare.CompareButton.Enabled);
        };
        All<ButtonWidget>(window).Single(button => button.Visible && button.Text == "로그 비교").PerformClick();
        Assert.Equal(1, shown);
    });

    [Fact]
    public void A_long_path_without_spaces_is_shown_whole_in_the_log_table() => OnWindow(window =>
    {
        window.ShowTab("result");
        int shown = 0;
        window.RunLogCompare = compare =>
        {
            shown++;
            Show(compare);
            compare.Size = compare.MinimumSize;
            string gone = Path.Combine(Path.GetTempPath(), "NexaTestBench-" + Guid.NewGuid().ToString("N"), new string('w', 60), "wire-trace-of-the-day-everything-was-fine-2026-12-26.jsonl");
            compare.PickLogs = _ => [gone];
            compare.Base.Pick.PerformClick();
            compare.Test.Pick.PerformClick();
            compare.CompareButton.PerformClick();
            WaitFor(() => compare.CompareButton.Enabled, "로그 비교");

            DataGridViewCell cell = compare.Grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[2]).First(cell => ((string)cell.Value!).Contains(gone, StringComparison.Ordinal));
            // 표는 띄어쓰기가 없는 긴 낱말을 나누지 못하고 통째로 감춘다. 칸에 들어가는 줄로 나누어 주어야 다 보인다.
            string[] lines = ((string)cell.FormattedValue!).Split('\n');
            int room = cell.OwningColumn!.Width - cell.InheritedStyle.Padding.Horizontal;
            Assert.All(lines, line => Assert.True(TextRenderer.MeasureText(line, MainWindow.TextFont, Size.Empty, TextFormatFlags.NoPrefix).Width <= room, $"칸 {room}, 줄 {line}"));
            Assert.EndsWith(gone, string.Concat(lines), StringComparison.Ordinal);
            Assert.True(cell.OwningRow!.Height >= (lines.Length * MainWindow.TextFont.Height) + cell.InheritedStyle.Padding.Vertical, $"줄 {lines.Length}개, 높이 {cell.OwningRow.Height}");
        };
        All<ButtonWidget>(window).Single(button => button.Visible && button.Text == "로그 비교").PerformClick();
        Assert.Equal(1, shown);
    });

    [Fact]
    public void A_record_is_found_by_what_was_written_on_it() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        ResultView view = window.Results;
        Fail(stage);
        window.ShowTab("result");
        RunSession first = view.Session!;
        Assert.False(view.Find.Visible);
        (first.Equipment, first.Memo) = ("IDX-01", "로봇 교체 전");
        stage.Click("새 기록 만들기");
        RunSession second = view.Session!;
        Assert.NotSame(first, second);
        second.Equipment = "IDX-02";
        Assert.True(view.Find.Visible);

        // 찾는 동안에도 보던 기록은 그대로 둔다. 하나 남은 줄을 누르면 열린다.
        view.Find.Text = "idx-01 교체";
        Assert.Equal((1, "찾은 기록 1개"), (view.Sessions.RowCount, view.ListTitle));
        Assert.Same(second, view.Session);
        Assert.Null(view.Sessions.Selected);
        view.Sessions.CurrentCell = view.Sessions[0, 0];
        Assert.Same(first, view.Session);
        Assert.Equal("idx-01 교체", view.Find.Text);

        view.Find.Text = "없는 말";
        Assert.Equal((0, "찾는 기록 없음"), (view.Sessions.RowCount, view.ListTitle));
        Assert.Same(first, view.Session);
        // 새로 연 기록이 찾던 글자에 가려지지 않는다.
        view.Open(second);
        Assert.Equal((2, "시험 기록", string.Empty), (view.Sessions.RowCount, view.ListTitle, view.Find.Text));
        Assert.Same(second, view.Sessions.Selected);
    });

    [Fact]
    public void Two_records_can_be_compared_in_a_window() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        Fail(stage);
        stage.Window.ShowTab("result");
        RunWindow.Drain();
        // 비교할 기록이 없으면 단추도 없다.
        Assert.Null(stage.Button("기록 비교"));
        RunSession old = stage.Window.Results.Session!;
        stage.Pass(120);
        stage.Click("새 기록 만들기");
        Assert.Null(stage.Button("기록 비교"));
        RunRecord run = new(old.Runs[0].Plan, old.CreatedAt.AddMinutes(2), []);
        foreach (int index in run.Plan.Visible) run.Add(new StepRecord(index, ScenarioPlan.IsJudged(run.Plan.KindOf(index)) ? StepResult.Pass : StepResult.Done, 0));
        run.Close([], []);
        RunSession fresh = stage.Window.Book.Add(run);
        Assert.NotSame(old, fresh);
        stage.Window.Results.Open(fresh);

        int shown = 0;
        stage.Window.RunCompare = compare =>
        {
            shown++;
            Show(compare);
            Assert.Same(old, compare.Comparison.Before);
            Assert.Equal("고쳐짐 1", compare.SummaryText);
            Assert.Equal(string.Empty, compare.DifferenceText);
            DataGridViewRow row = Assert.Single(compare.Grid.Rows.Cast<DataGridViewRow>());
            Assert.Equal(["고쳐짐", "NG", "OK"], new[] { 0, 2, 3 }.Select(column => row.Cells[column].Value));
            Assert.Equal([old.Name, fresh.Name], new[] { 2, 3 }.Select(column => compare.Grid.Columns[column].HeaderText));
        };
        stage.Click("기록 비교");
        // 앞 기록을 보고 있어도 앞뒤가 바뀌지 않는다.
        stage.Window.Results.Open(old);
        stage.Click("기록 비교");
        Assert.Equal(2, shown);

        // 시험 중에는 답할 것을 가리지 않게 감춘다.
        stage.Window.ShowTab("scenario");
        stage.Click("다시 시험");
        stage.Window.ShowTab("result");
        RunWindow.Drain();
        Assert.NotNull(stage.Window.Run);
        Assert.Null(stage.Button("기록 비교"));
    });

    private static int InkBelowHeader(DataGridView grid)
    {
        using var bitmap = new Bitmap(grid.Width, grid.Height);
        grid.DrawToBitmap(bitmap, new Rectangle(Point.Empty, grid.Size));
        int ink = 0;
        for (int y = grid.ColumnHeadersHeight + 2; y < bitmap.Height; y++)
            for (int x = 0; x < bitmap.Width; x++)
                if (bitmap.GetPixel(x, y).GetBrightness() < 0.5f) ink++;
        return ink;
    }

    /// <summary>고른 줄의 결과 글자에서 붉거나 노란 점의 수. 앞의 그림은 세지 않는다.</summary>
    private static int ColoredInResult(DataGridView grid)
    {
        using var bitmap = new Bitmap(grid.Width, grid.Height);
        grid.DrawToBitmap(bitmap, new Rectangle(Point.Empty, grid.Size));
        Rectangle cell = grid.GetCellDisplayRectangle(1, grid.CurrentCellAddress.Y, cutOverflow: true);
        int colored = 0;
        for (int y = cell.Top + 2; y < cell.Bottom - 2; y++)
            for (int x = cell.Left + grid.LogicalToDeviceUnits(22); x < cell.Right - 2; x++)
            {
                // 검은 글자도 가장자리에는 붉은 점과 푸른 점이 같은 만큼 생기므로 서로 지운다.
                Color pixel = bitmap.GetPixel(x, y);
                colored += pixel.R - pixel.B > 60 ? 1 : pixel.B - pixel.R > 60 ? -1 : 0;
            }

        return colored;
    }

    /// <summary>설비가 명령을 거절해 NG로 끝나는 시험.</summary>
    private static void Fail(RunWindow stage)
    {
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Eqp.Frame("REP", "RGET", "CMD-0000|NAK", 49);
        RunWindow.Drain();
        Assert.Null(stage.Window.Run);
    }
}
