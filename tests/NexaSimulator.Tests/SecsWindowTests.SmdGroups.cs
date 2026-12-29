using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>같은 메시지 이름이 그룹마다 되풀이되는 SMD와, SMD 정의와 모양이 다른 요청 보내기.</summary>
    public sealed partial class SecsWindowTests
    {
        private static string GroupedMessage(string group, string name, int stream, int function, string direction, string body) =>
            "<" + name + "><Header><MessageName>" + name + "</MessageName><Description PairName=\"" + group + "\">설명</Description><Stream>" + stream +
            "</Stream><Function>" + function + "</Function><Direction>" + direction + "</Direction><Wait>True</Wait></Header><DataItem>" + body + "</DataItem></" + name + ">";

        private string GroupedSmd(string firstGroup, string secondGroup)
        {
            var path = Path.Combine(_folder, "groups.smd");
            File.WriteAllText(path, "<SECSMessage>" +
                GroupedMessage(firstGroup, "Report", 6, 11, "H&lt;-E", "<U4 Count='1' Fixed='True' ItemName='CEID'>1</U4>") +
                GroupedMessage(secondGroup, "Report", 6, 11, "H&lt;-E", "<A Count='3' Fixed='True' ItemName='LOTID'>LOT</A>") +
                GroupedMessage(secondGroup, "Other", 5, 1, "H&lt;-E", string.Empty) + "</SECSMessage>");
            return path;
        }

        [Fact]
        public void Opening_an_smd_with_the_same_name_in_two_groups_does_not_warn() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var grid = (DataGrid)window.FindName("MessageGrid");
                var column = grid.Columns.Single(c => (string)c.Header == "그룹");
                Assert.True(window.OpenSmd(SampleSmd()));
                Assert.Equal(Visibility.Collapsed, column.Visibility); // 그룹이 없는 SMD

                Assert.True(window.OpenSmd(GroupedSmd("LOADER", "UNLOADER")));
                Assert.False(((NoticeBarWidget)window.FindName("NoticeBar")).IsOpen); // 경고가 없다. 연 것은 상태 줄에만 적는다.
                Assert.DoesNotContain(window.CheckSmd(), p => !p.IsNote || p.Text.Contains("똑같은"));
                Assert.Equal(Visibility.Visible, column.Visibility);
                var side = (ColumnDefinition)window.FindName("MessageColumn");
                Assert.True(side.MinWidth > side.Width.Value); // 이름이 잘리지 않게 넓힌다. 저장한 너비는 그대로다.

                // 그룹으로 찾는다.
                Box(window, "MessageSearchBox").Text = "report unloader";
                Assert.Same(window.Smd.Messages[1], Assert.Single(grid.Items.Cast<SmdMessage>()));
                Box(window, "MessageSearchBox").Text = string.Empty;

                // 다른 그룹의 이름과는 겹쳐도 되고, 같은 그룹 안에서는 안 된다.
                grid.SelectedItem = window.Smd.Messages[2];
                var name = Box(window, "NameBox");
                name.Text = "Report";
                name.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, name));
                Assert.Equal("Other", window.Smd.Messages[2].Name);
                grid.SelectedItem = window.Smd.Messages[0];
                name.Text = "Other";
                name.RaiseEvent(new RoutedEventArgs(UIElement.LostFocusEvent, name));
                Assert.Equal("Other", window.Smd.Messages[0].Name);

                // 그룹이 요청의 번호뿐이면 칸을 더 차지하지 않는다.
                window.AskOverride = _ => MessageBoxResult.No;
                Assert.True(window.OpenSmd(GroupedSmd("S6F11", "S6F11")));
                Assert.Equal(Visibility.Collapsed, column.Visibility);
                Assert.True(side.MinWidth < side.Width.Value);
            }
            finally { window.Close(); }
        });

        /// <summary>단계에는 이름만 적힌다. 같은 이름을 줄줄이 보이면 뒤의 것을 골라도 맨 앞 것이 쓰인다.</summary>
        [Fact]
        public void A_scenario_shows_a_repeated_name_once_and_says_which_one_is_used() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(GroupedSmd("LOADER", "UNLOADER")));
                var pane = ShowScenarios(window);
                Press(pane, "NewButton");
                Press(pane, "AddSendButton");
                var labels = Part<ComboBox>(pane, "MessageBox").Items.Cast<ScenarioChoice>().Select(c => c.Label).ToArray();
                Assert.Equal(new[] { "S6F11 Report (같은 이름 2개 중 맨 앞)", "S5F1 Other" }, labels);
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });

        [Fact]
        public void A_request_that_differs_from_the_smd_goes_out_only_when_picked_by_hand() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S5F1 W <L <B 0x81> <U4 1001> <A 'PRESSURE'>>\nSEND S5F1 W <L <B 0x81> <U4 1001>>");
                Assert.Equal(new[] { true, false }, send.Rows.Select(r => r.IsPicked));

                // "모두 선택"은 형식이 다른 것을 켜지 않는다. 끌 때는 함께 끈다.
                var all = (CheckBox)send.FindName("AllBox");
                Assert.True(all.IsChecked);
                all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, all));
                Assert.False(send.Rows[1].IsPicked);
                send.Rows[1].IsPicked = true;
                var preview = send.CreatePreview()!;
                Assert.Contains("SMD 정의와 형식이 다른 요청 1건 포함", TextOf(preview, "Summary"));
                preview.Close();
                all.IsChecked = false;
                all.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent, all));
                Assert.All(send.Rows, r => Assert.False(r.IsPicked));

                // 값을 고쳐 형식이 달라진 요청은 말없이 빠지지도, 그대로 나가지도 않는다. 다시 체크해야 보낸다.
                send.LoadText("SEND S5F1 W <L <B 0x81> <U4 1001> <A 'PRESSURE'>>\nSEND S1F1 W");
                send.Rows[0].Fields[2].Value = new string('P', 200);
                Assert.Equal("형식 다름", send.Rows[0].LeftOut);
                Assert.True(send.Rows[0].Blocked);
                Assert.Null(send.CreatePreview());
                Assert.Contains("그대로 보내려면 체크", TextOf(send, "StateText"));
                send.Rows[0].IsPicked = true;
                Assert.False(send.Rows[0].Blocked);
                preview = send.CreatePreview()!;
                Assert.NotNull(preview);
                preview.Close();
                send.Rows[0].Fields[2].Value = "PRESSURE";
                Assert.True(send.Rows[0].IsPicked);
                send.Rows[0].Fields[2].Value = new string('P', 200);
                Assert.True(send.Rows[0].Blocked); // 체크는 그때 본 형식에만 해당한다.
                send.Close();
            }
            finally { window.Close(); }
        });
    }
}
