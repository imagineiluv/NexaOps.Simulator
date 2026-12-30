using System.Globalization;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>창에서 로그와 시점을 골라 재생 시나리오를 만들고 여는 것.</summary>
public sealed class ReplayWindowTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

    /// <summary>신호가 1초, 11초, 21초에 바뀐 로그와 그 사이의 상태 사본.</summary>
    private static string Log(params int[] copies)
    {
        string folder = Directory.CreateTempSubdirectory("nexatestbench-").FullName, log = Path.Combine(folder, "wire-trace.jsonl");
        File.WriteAllLines(log, new[] { (1, "true"), (11, "false"), (21, "true") }.Select(one =>
            $$"""{"kind":"pio","at":"{{Start.AddSeconds(one.Item1):O}}","owner":"Equipment","signal":"SendAble","rawLevel":{{one.Item2}},"level":{{one.Item2}}}"""));
        foreach (int second in copies) File.WriteAllText(Path.Combine(folder, $"state-{Start.AddSeconds(second).UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)}.db"), $"상태 {second}");
        return log;
    }

    private static void Pick(ReplayWindow replay, string log)
    {
        replay.PickLogs = () => [log];
        replay.Log.Pick.PerformClick();
        WaitFor(() => !replay.Busy, "로그 읽기");
    }

    private static void Make(ReplayWindow replay)
    {
        replay.MakeButton.PerformClick();
        WaitFor(() => !replay.Busy, "시나리오 만들기");
    }

    [Fact]
    public void A_picked_point_becomes_a_scenario_that_is_opened() => OnWindow(window =>
    {
        string log = Log(10, 20), file = Path.Combine(Path.GetDirectoryName(log)!, "new.json");
        Profile before = window.Plan!.Profile;
        (int shown, string? copied) = (0, null);
        window.Copy = text => copied = text;
        window.RunReplay = replay =>
        {
            shown++;
            Show(replay);
            Assert.False(replay.MakeButton.Enabled);
            Assert.False(replay.SaveButton.Enabled);
            Pick(replay, log);
            Assert.Equal(["3", "2", "1"], replay.Grid.Rows.Cast<DataGridViewRow>().Select(row => row.Cells[2].Value));
            Assert.True(replay.Log.Since.Enabled);
            Fits(replay);

            // 사본에서 시작하면 로그도 사본을 만든 때부터이므로 시작 시각을 받지 않는다.
            replay.Grid.CurrentCell = replay.Grid[0, 1];
            Assert.False(replay.Log.Since.Enabled);
            Make(replay);
            Assert.NotNull(replay.Draft);
            Assert.True(replay.SaveButton.Enabled);
            Assert.Same(replay.SaveButton, replay.AcceptButton);

            // 다른 시점을 고르면 앞에서 만든 것을 저장할 수 없다.
            replay.Grid.CurrentCell = replay.Grid[0, 2];
            Assert.Null(replay.Draft);
            Assert.False(replay.SaveButton.Enabled);
            replay.Grid.CurrentCell = replay.Grid[0, 1];
            Make(replay);

            // 있는 파일이면 사유를 알리고 창을 그대로 둔다.
            replay.PickFile = _ => log;
            replay.SaveButton.PerformClick();
            WaitFor(() => !replay.Busy, "저장");
            Assert.Contains("이미 있는 파일", replay.NoticeText, StringComparison.Ordinal);
            Assert.True(replay.Visible);

            // 문서 폴더가 아니라 로그가 있는 폴더에서 고르기 시작한다.
            Assert.Equal(Path.GetDirectoryName(log), replay.SaveFolder);
            replay.PickFile = name =>
            {
                Assert.StartsWith($"{before.Id}-재생-", name, StringComparison.Ordinal);
                return file;
            };
            replay.SaveButton.PerformClick();
            WaitFor(() => replay.SavedPath is not null, "저장");
        };
        All<ButtonWidget>(window).Single(button => button.Text == "로그 재생").PerformClick();

        Assert.Equal(1, shown);
        string state = Path.Combine(Path.GetDirectoryName(log)!, "new.state.db");
        Assert.Equal("상태 10", File.ReadAllText(state));
        Assert.Equal(("R01", before.Id), (window.Plan!.Scenario.Id, window.Plan.Profile.Id));
        Assert.NotSame(before, window.Plan.Profile);
        Assert.Contains(state, window.NoticeText, StringComparison.Ordinal);
        ButtonWidget copy = All<ButtonWidget>(window).Single(button => button.Text == "상태 파일 경로 복사");
        Assert.True(copy.Visible);
        copy.PerformClick();
        Assert.Equal((state, "복사됨"), (copied, copy.Text));

        // 창 크기를 바꿔도 단추가 안내 안에 남고, 만든 시나리오가 목록에서 가려지지 않는다.
        ScenarioList list = Find<ScenarioList>(window);
        foreach (Size size in new[] { window.MinimumSize, new Size(1600, 950), window.MinimumSize })
        {
            window.Size = size;
            Application.DoEvents();
            Control dismiss = ((NoticeLabelWidget)copy.Parent!).DismissButton!;
            Assert.InRange(dismiss.Left - copy.Right, 0, 16);
            int row = list.CurrentCellAddress.Y;
            Assert.Equal("R01", list.Selected!.Id);
            Assert.Equal(list.Rows[row].Height, list.GetRowDisplayRectangle(row, cutOverflow: true).Height);
        }

        // 재생한 시험을 원래 로그와 비교할 때는 기준 로그도 고른 시점부터 본다.
        var run = new RunRecord(window.Plan, DateTimeOffset.Now, []);
        run.Add(new StepRecord(run.Plan.Visible[0], StepResult.Pass, 0.1));
        run.Close([], []);
        window.Results.Open(window.Book.Add(run), "R01");
        window.ShowTab("result");
        string? since = null;
        window.RunLogCompare = compare => since = compare.Base.Since.Text;
        All<ButtonWidget>(window).Single(button => button.Visible && button.Text == "로그 비교").PerformClick();
        Assert.Equal(Start.AddSeconds(10).ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), since);

        // 다시 만들면 번호가 겹치지 않는다.
        window.RunReplay = replay => Assert.Equal("R02", replay.ScenarioId);
        window.ReplayLogs();
        Assert.Equal("R01", window.Plan.Scenario.Id);
    });

    [Fact]
    public void Without_a_state_copy_the_person_is_told_to_set_it_up() => OnWindow(window =>
    {
        int shown = 0;
        window.RunReplay = replay =>
        {
            shown++;
            Show(replay);
            Pick(replay, Log());
            Assert.Equal(1, replay.Grid.RowCount);
            Assert.Contains("상태 사본 없음", replay.NoticeText, StringComparison.Ordinal);
            replay.Log.Since.Text = "어제";
            Make(replay);
            Assert.Contains("시각을 읽을 수 없음", replay.NoticeText, StringComparison.Ordinal);
            Assert.False(replay.SaveButton.Enabled);
            replay.Close();
        };
        Scenario before = window.Plan!.Scenario;
        window.ReplayLogs();
        Assert.Equal(1, shown);
        Assert.Same(before, window.Plan.Scenario);
    });

    [Fact]
    public void A_mode_that_moves_real_equipment_has_no_replay() => OnWindow(window =>
    {
        SegmentedControlWidget modes = All<SegmentedControlWidget>(window).Single(control => control.AccessibleName == "시험 방식");
        modes.SelectedValue = window.Plan!.Profile.Modes.First(mode => mode.Caution is not null).Id;
        Application.DoEvents();
        window.RunReplay = _ => Assert.Fail("실제 설비에 보내는 시험 방식에서 창이 열림");
        Assert.True(Press(window, Keys.Control | Keys.R));
        Assert.Contains("로그 재생 불가", window.NoticeText, StringComparison.Ordinal);
        Assert.Contains("쓸 수 있는 시험 방식: 통합 시험.", window.NoticeText, StringComparison.Ordinal);
    });

    private static void Fits(Form window)
    {
        window.Size = window.MinimumSize;
        Application.DoEvents();
        Assert.All(All<ButtonWidget>(window).Where(button => button.Visible), button =>
            Assert.True(TextRenderer.MeasureText(button.Text, button.Font).Width + 8 <= button.Width && button.Right <= button.Parent!.ClientSize.Width, button.Text));
    }
}
