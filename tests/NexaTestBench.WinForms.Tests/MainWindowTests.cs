using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Every_step_of_every_included_scenario_can_be_shown() => OnWindow(window =>
    {
        int shown = 0;
        var profileIds = new HashSet<string>();
        var programs = Find<SelectWidget>(window);
        var modes = Find<SegmentedControlWidget>(window);
        for (int program = 0; program < programs.Items.Count; program++)
        {
            programs.SelectedIndex = program;
            profileIds.Add(window.Plan!.Profile.Id);
            foreach (string mode in modes.Items.Select(item => item.Value).ToArray())
            {
                modes.SelectedValue = mode;
                foreach (Scenario scenario in window.Plan!.Profile.ScenariosOf(window.Plan.Mode).ToArray())
                {
                    window.ShowScenario(scenario);
                    Assert.Same(scenario, window.Plan!.Scenario);
                    Assert.Same(scenario, Find<ScenarioList>(window).Selected);
                    for (int step = 0; step < window.Plan.Visible.Count; step++, shown++)
                    {
                        window.MoveTo(step);
                        Assert.Equal(step, window.Position);
                        Application.DoEvents();
                    }
                }
            }
        }

        Assert.Equal(5, programs.Items.Count);
        Assert.Equal(new[] { "client-plc-tc-demo", "client-plc-tc-extended-demo", "indexer", "my-cim", "sample" }, profileIds.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        Assert.True(shown > 100, $"{shown}단계");
    });

    [Fact]
    public void Arrow_keys_move_between_steps_and_stop_at_both_ends() => OnWindow(window =>
    {
        int last = window.Plan!.Visible.Count - 1;

        Press(window, Keys.Left);
        Assert.Equal(0, window.Position);
        Press(window, Keys.Right);
        Assert.Equal(1, window.Position);
        for (int press = 0; press < last + 3; press++) Press(window, Keys.Right);
        Assert.Equal(last, window.Position);
    });

    [Fact]
    public void Arrow_keys_stay_with_a_control_that_uses_them() => OnWindow(window =>
    {
        Find<SelectWidget>(window).Select();

        Assert.False(Press(window, Keys.Right));
        Assert.Equal(0, window.Position);
    });

    [Fact]
    public void Playing_stops_when_another_step_is_chosen() => OnWindow(window =>
    {
        Find<ScenarioList>(window).Select();
        Assert.True(Press(window, Keys.Space));
        Assert.True(window.Playing);

        window.MoveTo(2);

        Assert.False(window.Playing);
        Assert.Equal(2, window.Position);
    });

    [Fact]
    public void Playing_from_the_last_step_starts_over() => OnWindow(window =>
    {
        window.MoveTo(int.MaxValue);

        window.TogglePlay();

        Assert.True(window.Playing);
        Assert.Equal(0, window.Position);
    });

    [Fact]
    public void Playing_says_it_is_a_preview_that_talks_to_nothing() => OnWindow(window =>
    {
        PlainBadge badge = Find<PlainBadge>(window);
        Assert.False(badge.Visible);

        window.TogglePlay();
        Assert.Equal((true, "미리 보기 · 통신하지 않음", "미리 보기"), (badge.Visible, badge.Text, ScenarioDetail(window)));
        Assert.Equal(badge.Text, badge.AccessibleName);

        window.TogglePlay();
        Assert.Equal((false, string.Empty), (badge.Visible, ScenarioDetail(window)));
    });

    [Fact]
    public void Group_titles_are_skipped_in_the_list() => OnWindow(window =>
    {
        ScenarioList list = Find<ScenarioList>(window);
        string[] seen = [.. window.Plan!.Profile.ScenariosOf(window.Plan.Mode).Select(scenario => scenario.Id)];
        var moved = new List<string> { list.Selected!.Id };

        for (int press = 0; press < seen.Length + 2; press++)
        {
            PressIn(list, Keys.Down);
            if (moved[^1] != list.Selected!.Id) moved.Add(list.Selected.Id);
            Assert.Equal(list.Selected.Id, window.Plan!.Scenario.Id);
        }

        Assert.Equal(seen, moved);
        PressIn(list, Keys.Home);
        Assert.Equal(seen[0], list.Selected!.Id);
        PressIn(list, Keys.End);
        Assert.Equal(seen[^1], list.Selected!.Id);
    });

    [Fact]
    public void Long_names_are_wrapped_and_shown_in_full_in_the_smallest_window() => OnWindow(window =>
    {
        ScenarioList list = Find<ScenarioList>(window);
        Assert.All(Heights(), height => Assert.Equal(36, height));
        window.Size = window.MinimumSize;
        list.Show(window.Plan!.Profile.ScenariosOf(window.Plan.Mode), window.Plan.Scenario, _ => RunVerdict.Unchecked);
        Application.DoEvents();
        Assert.True(Heights().Max() > 36);
        for (int row = 0; row < list.RowCount; row++)
        {
            if (list[1, row].Value is not string { Length: > 0 } name) continue;
            int width = list.Columns[1].Width - list.Columns[1].InheritedStyle!.Padding.Horizontal;
            Size needed = TextRenderer.MeasureText(name, MainWindow.TextFont, new Size(width, int.MaxValue), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            Assert.True(needed.Width <= width && needed.Height <= list.Rows[row].Height, $"{name}: 칸 {width}x{list.Rows[row].Height}, 필요 {needed}");
        }

        window.ClientSize = new Size(1440, 900);
        Application.DoEvents();
        Assert.All(Heights(), height => Assert.Equal(36, height));

        int[] Heights() => [.. Enumerable.Range(0, list.RowCount).Where(row => list[1, row].Value is string { Length: > 0 }).Select(row => list.Rows[row].Height)];
    });

    [Fact]
    public void Names_in_the_list_are_not_cut_by_any_result_at_the_first_size() => OnWindow(window =>
    {
        ScenarioList list = Find<ScenarioList>(window);
        var programs = Find<SelectWidget>(window);
        var modes = Find<SegmentedControlWidget>(window);
        var cut = new List<string>();
        for (int program = 0; program < programs.Items.Count; program++)
        {
            programs.SelectedIndex = program;
            foreach (string mode in modes.Items.Select(item => item.Value).ToArray())
            {
                modes.SelectedValue = mode;
                foreach (RunVerdict? verdict in new RunVerdict?[] { null, RunVerdict.Pass, RunVerdict.Unchecked })
                {
                    list.Show(window.Plan!.Profile.ScenariosOf(window.Plan.Mode), window.Plan.Scenario, _ => verdict);
                    Application.DoEvents();
                    // 묶음 제목은 칸을 넘겨 적으므로 빼고 본다.
                    for (int row = 0; row < list.RowCount; row++)
                        if (list[1, row].Value is string { Length: > 0 } name)
                            foreach (DataGridViewColumn column in list.Columns)
                                if (column.Visible && list[column.Index, row].PreferredSize.Width is int needed && needed > column.Width) cut.Add($"{mode} {verdict} {name}: {column.Name} 칸 {column.Width}, 필요 {needed}");
                }
            }
        }

        Assert.True(cut.Count == 0, string.Join('\n', cut));
    });

    [Fact]
    public void A_profile_with_problems_is_not_opened_and_the_screen_stays() => OnWindow(window =>
    {
        ScenarioPlan before = window.Plan!;
        string path = Temporary(before.Profile.Written.Replace("\"target\"", "\"targets\""));

        Assert.False(window.OpenProfile(path));

        Assert.Same(before, window.Plan);
        Assert.Contains("모르는 항목이 있습니다(targets)", window.NoticeText);
        Assert.Equal(5, Find<SelectWidget>(window).Items.Count);
    });

    [Fact]
    public void Opening_a_profile_with_the_same_id_replaces_the_old_one() => OnWindow(window =>
    {
        window.OpenProfile("없는 파일.json");
        Assert.NotEmpty(window.NoticeText);
        string path = Temporary(window.Plan!.Profile.Written.Replace("\"NexaMachine.Indexer\"", "\"바꾼 이름\""));

        Assert.True(window.OpenProfile(path));

        SelectWidget programs = Find<SelectWidget>(window);
        Assert.Equal(5, programs.Items.Count);
        Assert.Equal("바꾼 이름", programs.SelectedItem);
        Assert.Equal("바꾼 이름", window.Plan!.Profile.Name);
        Assert.Empty(window.NoticeText);
    });

    [Fact]
    public void Switching_the_theme_repaints_the_window_and_renames_the_button() => OnWindow(window =>
    {
        ButtonWidget button = All<ButtonWidget>(window).Single(item => item.Text == "다크 테마");
        ScenarioList list = Find<ScenarioList>(window);
        float light = list.BackgroundColor.GetBrightness();

        button.PerformClick();
        Application.DoEvents();

        Assert.Equal("라이트 테마", button.Text);
        Assert.True(light > 0.8 && list.BackgroundColor.GetBrightness() < 0.2);
        button.PerformClick();
        Assert.Equal("다크 테마", button.Text);
    });

    [Fact]
    public void The_written_step_is_shown_in_full() => OnWindow(window =>
    {
        ExpansionPanelWidget panel = Find<ExpansionPanelWidget>(window);
        TextFieldWidget text = All<TextFieldWidget>(panel).Single();

        panel.Expanded = true;
        Application.DoEvents();

        Assert.Equal(window.Plan!.Scenario.Steps[0].Written, text.Text.ReplaceLineEndings("\n"));
        Point end = text.GetPositionFromCharIndex(text.TextLength - 1);
        Assert.InRange(end.Y + text.Font.Height, 1, text.ClientSize.Height);
    });

    [Fact]
    public void The_window_opens_without_any_profile() => OnStaThread(() =>
    {
        using var window = new MainWindow(Path.Combine(Path.GetTempPath(), "없는 폴더"), LinkFile());
        Show(window);

        window.TogglePlay();
        Press(window, Keys.Right);

        Assert.Null(window.Plan);
        Assert.False(window.Playing);
    });

    private static string ScenarioDetail(MainWindow window) =>
        Find<TabStripWidget>(window).Tabs.Single(item => item.Id == "scenario").Detail ?? string.Empty;
}
