using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NexaOps.Common;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Scenarios;
using Xunit;

namespace NexaSimulator.Tests
{
    // 시나리오 그룹과 목록 거르기.
    public sealed partial class SecsWindowTests
    {
        private const string OneDelay = "steps:\n  - delay: 1s\n";

        [Fact]
        public void Group_is_written_only_when_there_is_one()
        {
            Assert.DoesNotContain("group", Scenario.Parse(OneDelay).ToYaml());
            var scenario = Scenario.Parse("name: a\ngroup: LOT 진행\n" + OneDelay);
            Assert.Equal("LOT 진행", scenario.Group);
            Assert.Equal("LOT 진행", Scenario.Parse(scenario.ToYaml()).Group);
            Assert.Equal("LOT 진행", scenario.Clone().Group);
        }

        [Fact]
        public void The_list_shows_the_chosen_group_and_new_scenarios_join_it() => _wpf.Run(() =>
        {
            Write("a", "group: LOT\n" + OneDelay);
            Write("b", "group: 알람\nsteps:\n  - send: S9F99_None\n");
            Write("c", OneDelay);
            Write("d", "group: LOT\n" + OneDelay);
            var layout = new LayoutStore { ["filter.group"] = "=LOT" };
            var window = Open(layout);
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var pane = ShowScenarios(window);
                WpfThread.Settle();
                var filter = Part<GroupFilter>(pane, "ScenarioGroupFilter");
                var list = Part<ListBox>(pane, "ScenarioList");
                string[] Shown() => list.Items.Cast<ScenarioRow>().Select(r => r.Name).ToArray();
                string? Selected() => (list.SelectedItem as ScenarioRow)?.Name;

                Assert.Equal(new[] { "a", "d" }, Shown());
                Assert.Equal("a", Selected());
                Assert.Equal("숨은 오류 1개", ((Button)filter.FindName("HiddenErrorButton")).Content);

                // 고른 것이 숨으면 보이는 첫 줄을 고른다. 편집 칸이 비지 않는다.
                filter.Choose(GroupChoice.Of(null));
                Assert.Equal(new[] { "c" }, Shown());
                Assert.Equal("c", Selected());
                Assert.Equal("c", Part<TextBox>(pane, "NameBox").Text);

                filter.Choose(GroupChoice.Of("LOT"));
                Press(pane, "NewButton");
                Assert.Equal("LOT", pane.Rows.Last().Group);
                Assert.Equal(3, Shown().Length);

                // 편집기에서 그룹을 바꾸면 목록이 따라간다.
                var picker = Part<GroupPicker>(pane, "ScenarioGroupPicker");
                ((ComboBox)picker.FindName("NameBox")).Text = "새 그룹";
                picker.Commit();
                Assert.Equal("새 그룹", filter.NewGroup);
                Assert.Equal(new[] { "새 시나리오" }, Shown());
                Assert.Equal("새 시나리오", Selected());
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }

            Assert.Equal("=새 그룹", layout["filter.group"]);
        });

        [Fact]
        public void Several_scenarios_change_group_together_and_editing_stays() => _wpf.Run(() =>
        {
            foreach (var name in new[] { "a", "b", "c" }) Write(name, OneDelay);
            var window = Open();
            try
            {
                var pane = ShowScenarios(window);
                var filter = Part<GroupFilter>(pane, "ScenarioGroupFilter");
                var list = Part<ListBox>(pane, "ScenarioList");
                Assert.Equal(Visibility.Collapsed, filter.Visibility);

                Press(pane, "AddDelayButton");
                Assert.True(Part<Button>(pane, "UndoButton").IsEnabled);
                list.SelectedItems.Add(pane.Rows[1]);
                Assert.True(Part<Button>(pane, "UndoButton").IsEnabled); // 더 골라도 편집하던 것이 다시 열리지 않는다.
                Assert.Equal("a", Part<TextBox>(pane, "NameBox").Text);

                pane.SetGroup(list.SelectedItems.Cast<ScenarioRow>().ToList(), "LOT");
                Assert.Equal(new[] { "LOT", "LOT", null }, pane.Rows.Select(r => r.Group));
                Assert.Equal(new[] { true, true, false }, pane.Rows.Select(r => r.IsDirty));
                Assert.Equal((Visibility.Visible, "LOT"), (filter.Visibility, Part<GroupPicker>(pane, "ScenarioGroupPicker").Group));

                Assert.True(pane.Save());
                Assert.Equal("LOT", Scenario.Load(Path.Combine(ScenarioFolder, "b.scenario.yaml")).Group);
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });
    }
}
