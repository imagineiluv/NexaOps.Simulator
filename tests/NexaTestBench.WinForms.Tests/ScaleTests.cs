using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>화면 배율에 맞춰 창을 키울 때 지켜야 할 것. 창이 커질 때 WinForms가 하는 일을 그대로 시킨다.</summary>
public sealed class ScaleTests
{
    [Fact]
    public void Tabs_and_later_fields_grow_with_the_window_and_buttons_keep_their_own_size() => OnWindow(window =>
    {
        ButtonWidget button = All<ButtonWidget>(window).Single(item => item.Text == "프로필 열기");
        Size before = button.Size;
        window.ShowTab("link");
        Mode(window, 1);
        int field = window.Links.Detail.Input(LinkSetup.PortField).Height;

        window.Scale(new SizeF(1.5f, 1.5f));
        Application.DoEvents();
        Assert.True(All<HeaderTabs>(window).Single().Width >= 495);
        // 단추는 배율로 크기를 직접 정한다. 시험하는 동안 배율은 그대로이므로 크기도 그대로다.
        Assert.Equal(before, button.Size);

        Mode(window, 0);
        Mode(window, 1);
        Assert.InRange(window.Links.Detail.Input(LinkSetup.PortField).Height, field * 1.4, field * 1.6);
    });

    [Fact]
    public void A_splitter_squeezed_below_its_least_widths_returns_to_its_ratio() => OnStaThread(() =>
    {
        using var splitter = new ScaledSplitter { Size = new Size(1440, 700), LeastPanel1 = 254, LeastPanel2 = 290, SplitRatio = 0.225 };
        splitter.CreateControl();
        Assert.Equal(324, splitter.SplitterDistance);
        splitter.Width = 300;
        splitter.Width = 1000;
        Assert.Equal(254, splitter.SplitterDistance);
        splitter.Width = 1440;
        Assert.Equal((324, 0.225), (splitter.SplitterDistance, splitter.SplitRatio));
    });

    [Fact]
    public void The_limit_column_gives_way_to_participant_names_in_the_smallest_window() => OnWindow(window =>
    {
        SequenceChartWidget chart = All<SequenceChartWidget>(window).Single(item => item != window.Links.Map);
        ScenarioPlan plan = window.Plan!;
        window.ShowScenario(plan.Profile.ScenariosOf(plan.Mode).Single(scenario => scenario.Id == "S05-2"));
        Assert.Contains(chart.Columns, column => column.Header == "제한 시간");
        window.Size = window.MinimumSize;
        Application.DoEvents();
        Assert.DoesNotContain(chart.Columns, column => column.Header == "제한 시간");
        Assert.All(new[] { false, true }, recorded =>
        {
            IReadOnlyList<SequenceColumn> columns = ScenarioChart.ColumnsFor(chart, window.Plan!, recorded);
            int lane = (chart.ClientSize.Width - columns.Sum(column => column.Width + 8) - 48) / window.Plan!.Participants.Count();
            using var strong = new Font(chart.Font, FontStyle.Bold);
            Assert.All(window.Plan.Participants, item => Assert.True(
                TextRenderer.MeasureText(item.Name, strong, Size.Empty, TextFormatFlags.NoPadding).Width <= lane - 4, $"{item.Name}: 칸 {lane}"));
        });
        window.ClientSize = new Size(1440, 900);
        Application.DoEvents();
        Assert.Contains(chart.Columns, column => column.Header == "제한 시간");
    });

    private static void Mode(MainWindow window, int index)
    {
        SegmentedControlWidget modes = All<SegmentedControlWidget>(window).Single(control => control.AccessibleName == "시험 방식");
        modes.SelectedValue = modes.Items[index].Value;
        Application.DoEvents();
    }
}
