using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using NexaEmulator.Workflows;
using NexaOps.Common;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>워크플로우 그룹: 파일에 적기, 고를 목록, 목록 거르기 부품.</summary>
    [Collection(WpfCollection.Name)]
    public class GroupTests
    {
        private readonly WpfThread _wpf;

        public GroupTests(WpfThread wpf) => _wpf = wpf;

        private static WorkflowModel Parse(string json) => WorkflowModel.Parse(Encoding.UTF8.GetBytes(json), "w.workflow");

        [Fact]
        public void Group_is_kept_in_the_file_with_the_trigger_and_unknown_settings()
        {
            var model = Parse(@"{ ""version"": ""2.0"", ""metadata"": { ""id"": ""w"", ""extensions"": { ""nexa.plcemu"": { ""group"": ""LOT 진행"", ""other"": 1, ""trigger"": { ""on"": ""startup"" } } } },
                ""graph"": { ""nodes"": [ { ""id"": ""a"", ""type"": ""log"", ""properties"": { ""message"": ""x"" } } ], ""edges"": [] } }");
            Assert.Equal("LOT 진행", model.Group);

            model.Group = "  알람   시험 ";
            var again = WorkflowModel.Parse(model.ToBytes(), "w.workflow");
            Assert.Equal("알람 시험", again.Group);
            Assert.Equal(TriggerKind.Startup, again.Trigger.Kind);
            Assert.Contains("\"other\": 1", Encoding.UTF8.GetString(again.ToBytes()));

            again.Group = " ";
            Assert.Null(again.Group);
            Assert.DoesNotContain("\"group\"", Encoding.UTF8.GetString(again.ToBytes()));
        }

        [Fact]
        public void Compact_form_takes_a_group_without_a_trigger()
        {
            var model = Parse(@"{ ""group"": ""LOT 진행"", ""nodes"": [ { ""id"": ""a"", ""type"": ""log"", ""message"": ""x"" } ] }");
            Assert.Equal("LOT 진행", model.Group);
            Assert.False(model.Trigger.Written);

            var error = Assert.Throws<InvalidDataException>(() => Parse(@"{ ""group"": 3, ""nodes"": [ { ""id"": ""a"", ""type"": ""log"" } ] }")).Message;
            Assert.Contains("group은", error);
        }

        [Fact]
        public void Undo_brings_the_group_back()
        {
            var model = new WorkflowModel("w", "w") { Group = "A" };
            var history = new WorkflowHistory(model);
            model.Group = "B";
            history.Record(model);
            Assert.True(history.Undo(model));
            Assert.Equal("A", model.Group);
            Assert.True(history.Redo(model));
            Assert.Equal("B", model.Group);
        }

        [Fact]
        public void Groups_of_many_files_change_at_once_and_broken_files_are_told()
        {
            var folder = Path.Combine(Path.GetTempPath(), "nexa-group-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                string File_(string name) => Path.Combine(folder, name + ".workflow");
                foreach (var name in new[] { "a", "b" }) new WorkflowModel(name, name).Save(File_(name));
                File.WriteAllText(File_("broken"), "{");

                var failed = WorkflowGroups.Set(new[] { File_("a"), File_("broken"), File_("b") }, "LOT 진행");
                Assert.StartsWith("broken.workflow: ", Assert.Single(failed));
                Assert.All(new[] { "a", "b" }, name => Assert.Equal("LOT 진행", WorkflowModel.Load(File_(name)).Group));
                Assert.Equal("{", File.ReadAllText(File_("broken")));

                Assert.Empty(WorkflowGroups.Set(new[] { File_("a") }, null));
                Assert.Null(WorkflowModel.Load(File_("a")).Group);
            }
            finally
            {
                Directory.Delete(folder, true);
            }
        }

        [Fact]
        public void Choices_are_all_then_names_then_none()
        {
            Assert.Empty(GroupChoice.List(new string?[] { null, " " }));
            Assert.Equal(new[] { "전체 (5)", "Alarm (1)", "Lot (3)", "그룹 없음 (1)" }, GroupChoice.List(new[] { "Lot", "lot ", null, "Alarm", "LOT" }).Select(c => c.Text));
            Assert.Equal(new[] { "전체 (1)", "Lot (1)" }, GroupChoice.List(new[] { "Lot" }).Select(c => c.Text));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("-")]
        [InlineData("=-")]
        [InlineData("=LOT 진행")]
        public void Chosen_group_is_remembered(string? saved)
        {
            var choice = GroupChoice.Parse(saved);
            Assert.Equal(saved, choice.Saved);
            Assert.Equal(saved is null || saved == "-", choice.Accepts(null));
            Assert.Equal(saved is null || saved == "=LOT 진행", choice.Accepts("lot 진행"));
        }

        [Fact]
        public void Filter_counts_hidden_errors_and_returns_to_all_when_the_group_is_gone() => _wpf.Run(() =>
        {
            var filter = new GroupFilter { Saved = "=LOT" };
            var changed = 0;
            filter.Changed += (s, e) => changed++;
            var hidden = (Button)filter.FindName("HiddenErrorButton");

            // 아직 읽는 중이면 기억한 그룹을 버리지 않는다.
            filter.Show(new (string?, bool)[0]);
            Assert.Equal((Visibility.Collapsed, "LOT", 0), (filter.Visibility, filter.NewGroup, changed));

            filter.Show(new (string?, bool)[] { ("LOT", true), ("알람", true), (null, false) });
            Assert.Equal((Visibility.Visible, "LOT", 0), (filter.Visibility, filter.NewGroup, changed));
            Assert.Equal((Visibility.Visible, "숨은 오류 1개"), (hidden.Visibility, hidden.Content));

            hidden.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, hidden));
            Assert.True(filter.Chosen.IsAll);
            Assert.Equal(1, changed);

            filter.Choose(GroupChoice.Of(null));
            Assert.Equal((false, true, 2), (filter.Accepts("LOT"), filter.Accepts(null), changed));
            filter.Show(new (string?, bool)[] { ("LOT", false) });
            Assert.True(filter.Chosen.IsAll);
            Assert.Equal((Visibility.Collapsed, 3), (hidden.Visibility, changed));
        });

        [Fact]
        public void Picker_tells_once_and_uses_the_known_spelling() => _wpf.Run(() =>
        {
            var picker = new GroupPicker { Groups = () => new[] { "LOT 진행", null, "알람" } };
            var changed = 0;
            picker.Changed += (s, e) => changed++;
            var box = (ComboBox)picker.FindName("NameBox");

            picker.Group = "알람";
            Assert.Equal(("알람", 0), (box.Text, changed));
            box.Text = " lot  진행";
            Assert.Equal(("알람", 0), (picker.Group, changed));
            picker.Commit();
            picker.Commit();
            Assert.Equal(("LOT 진행", "LOT 진행", 1), (picker.Group, box.Text, changed));
            box.Text = " ";
            picker.Commit();
            Assert.Null(picker.Group);
            Assert.Equal(2, changed);
        });

        [Fact]
        public void Window_fills_in_the_group_only_when_all_share_it() => _wpf.Run(() =>
        {
            Assert.Equal("A", new GroupWindow(new[] { "w1", "w2" }, new[] { "A", "a" }, new[] { "A", "B" }).Group);
            var mixed = new GroupWindow(new[] { "w1", "w2", "w3" }, new[] { "A", null, "A" }, new[] { "A", "B" });
            Assert.Null(mixed.Group);
            Assert.Equal("w1 외 2개", ((TextBlock)mixed.FindName("TargetText")).Text);
        });
    }
}
