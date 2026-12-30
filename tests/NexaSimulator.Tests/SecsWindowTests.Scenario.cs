using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using NexaGEM.Abstractions;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    // 시나리오 탭.
    public sealed partial class SecsWindowTests
    {
        [Fact]
        public void Scenario_from_vendor_log_requires_confirmation_and_stays_offline() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var original = window.Smd;
                var convert = window.CreateConvert(false);
                Assert.True(convert.LoadFile(TestSupport.Sample("secs", "example-vendor.log")));
                var button = (Button)convert.FindName("BuildSimulation");
                window.AskOverride = _ => MessageBoxResult.No;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
                Assert.Same(original, window.Smd);
                window.AskOverride = _ => MessageBoxResult.Yes;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, button));
                Assert.Equal(4, window.Smd.Messages.Count);
                Assert.True(window.IsSmdDirty);
                Assert.False(window.IsStarted);
                Assert.Equal(2, Steps(ShowScenarios(window)).Count);
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });

        [Fact]
        public void Workflow_canvas_and_inspector_edit_the_same_scenario() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var pane = ShowScenarios(window);
                Press(pane, "NewButton");
                Press(pane, "AddDelayButton");
                Press(pane, "AddDelayButton");
                var canvas = Part<NexaSimulator.Desktop.Controls.WorkflowCanvas>(pane, "FlowCanvas");
                Assert.Equal(2, canvas.Model!.Nodes.Count);
                Assert.Equal("2", Assert.Single(canvas.Model.Edges).ToNode);
                var tabs = Part<TabControl>(pane, "InspectorTabs");
                tabs.SelectedIndex = 1;
                canvas.Select("1");
                Assert.Equal(0, tabs.SelectedIndex);
                Assert.Equal(0, Part<DataGrid>(pane, "StepGrid").SelectedIndex);
                Part<TextBox>(pane, "DelayBox").Text = "5s";
                Assert.Equal("5s", canvas.Model.Nodes[0].Row.Step.Delay);
                Press(pane, "DuplicateStepButton");
                Assert.Equal(3, canvas.Model.Nodes.Count);
                Press(pane, "UndoButton");
                Assert.Equal(2, canvas.Model.Nodes.Count);
                Press(pane, "RedoButton");
                Assert.Equal(3, canvas.Model.Nodes.Count);
                var grid = Part<DataGrid>(pane, "StepGrid");
                grid.SelectAll();
                Press(pane, "GroupButton");
                Assert.Contains(canvas.Model.Edges, e => e.FromPort == "반복" && e.ToNode == "1");
                Assert.Equal(4, canvas.Model.Nodes.Count);
                Press(pane, "CheckWorkflowButton");
                Assert.Contains("컴파일 통과", Part<TextBlock>(pane, "RunHint").Text);
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("ConnectionSidebar")).Visibility);
            }
            finally { window.Close(); }
        });

        [Fact]
        public void A_scenario_is_built_by_hand_saved_and_read_back() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var pane = ShowScenarios(window);
                Assert.Empty(pane.Rows);
                Assert.Equal(Visibility.Visible, Part<FrameworkElement>(pane, "EmptyPanel").Visibility);

                Press(pane, "NewButton");
                Assert.True(pane.IsDirty);
                Part<TextBox>(pane, "NameBox").Text = "LOT: 시작";
                Press(pane, "AddReceiveButton");
                Pick(pane, "MessageBox", "S2F41_Start");
                Pick(pane, "AnswerBox", "S2F42_HostCommandAck");
                Value(pane, "HCACK").Value = "4";
                Press(pane, "AddDelayButton");
                Part<TextBox>(pane, "DelayBox").Text = "500ms";
                Press(pane, "AddSendButton");
                Pick(pane, "MessageBox", "S6F11_LotEnded");
                Pick(pane, "ReplyBox", "S6F12");
                Value(pane, "LOTID").Value = "LOT{n:000}";
                Press(pane, "GroupButton");
                Part<TextBox>(pane, "RepeatBox").Text = "3";
                Part<ComboBox>(pane, "StartBox").SelectedIndex = (int)ScenarioStart.Received;
                Assert.Empty(pane.Rows[0].Problems);

                Assert.True(window.HandleKey(Key.S, ModifierKeys.Control, null));
                Assert.False(pane.IsDirty);
                var file = Path.Combine(ScenarioFolder, "LOT_ 시작.scenario.yaml"); // 파일 이름에 못 쓰는 글자는 _로
                var saved = Scenario.Load(file);
                Assert.Equal("LOT: 시작", saved.Name);
                Assert.Equal(ScenarioStart.Received, saved.StartKind);
                Assert.Equal("S2F42_HostCommandAck", saved.Steps[0].Answer);
                Assert.Equal("4", saved.Steps[0].Set!["HCACK"]);
                Assert.Equal(TimeSpan.FromMilliseconds(500), saved.Steps[1].DelayValue);
                Assert.Equal(3, saved.Steps[2].Repeat);
                Assert.Equal("S6F12", saved.Steps[2].Steps![0].Reply);
                Assert.Equal("LOT{n:000}", saved.Steps[2].Steps![0].Set!["LOTID"]);

                // 다시 읽으면 같은 것이 보인다.
                pane.OpenFolder(ScenarioFolder);
                Assert.Equal("LOT: 시작", Assert.Single(pane.Rows).Title);
                Assert.Equal(new[] { "1", "2", "3", "3-1" }, Steps(pane).Select(s => s.Number));
                Assert.Equal("S2F41_Start 받을 때마다", pane.Rows[0].StartText);
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public void A_received_value_is_picked_from_the_menu_and_checked() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var pane = ShowScenarios(window);
                Press(pane, "NewButton");
                Press(pane, "AddReceiveButton");
                Pick(pane, "MessageBox", "S2F41");
                Press(pane, "AddSendButton");
                Pick(pane, "MessageBox", "S6F11_LotStarted");

                // 번호로만 받으면 고를 항목이 없다고 알린다.
                Assert.False(Assert.Single(ReceivedMenu(pane, "LOTID").Items.Cast<MenuItem>()).IsEnabled);

                Part<DataGrid>(pane, "StepGrid").SelectedIndex = 0;
                Pick(pane, "MessageBox", "S2F41_Start");
                Part<DataGrid>(pane, "StepGrid").SelectedIndex = 1;
                var items = ReceivedMenu(pane, "LOTID").Items.Cast<MenuItem>().ToList();
                Assert.Equal(new[] { "S2F41_Start", "RCMD", "LOTID", "RECIPE" }, items.Select(i => ((TextBlock)i.Header).Text));
                Assert.Equal("LOT001", items[2].InputGestureText);
                items[2].RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                var step = pane.Rows[0].Scenario!.Steps[1];
                Assert.Equal("{received:S2F41_Start/LOTID}", step.Set!["LOTID"]);
                Assert.Contains("LOTID=받은 S2F41_Start/LOTID", Steps(pane)[1].More);
                Assert.Empty(pane.Rows[0].Problems);

                // 다시 고르면 바뀌고, 앞에 적은 글자는 남는다.
                ReceivedMenu(pane, "LOTID").Items.Cast<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal("{received:S2F41_Start/RECIPE}", step.Set!["LOTID"]);

                // 틀린 이름은 바로 보이고, 앞의 받기를 지워도 보인다.
                Value(pane, "LOTID").Value = "{received:S2F41_Start/LOT}";
                Assert.Equal("받은 메시지의 항목을 찾지 못함: LOT", Assert.Single(pane.Rows[0].Problems).Text);
                Value(pane, "LOTID").Value = "A-{received:S2F41_Start/LOTID}";
                Assert.Empty(pane.Rows[0].Problems);
                Part<DataGrid>(pane, "StepGrid").SelectedIndex = 0;
                Press(pane, "DeleteStepButton");
                Assert.Equal("앞 단계에서 받지 않는 메시지: S2F41_Start", Assert.Single(pane.Rows[0].Problems).Text);
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public void Steps_are_run_only_when_a_received_value_fits() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var pane = ShowScenarios(window);
                var grid = Part<DataGrid>(pane, "StepGrid");
                var canvas = Part<NexaSimulator.Desktop.Controls.WorkflowCanvas>(pane, "FlowCanvas");
                Press(pane, "NewButton");
                Press(pane, "AddReceiveButton");
                Pick(pane, "MessageBox", "S2F41");
                Press(pane, "AddSendButton");
                Pick(pane, "MessageBox", "S6F11_LotStarted");

                // 번호로만 받으면 견줄 항목을 알 수 없어 묶지 않는다.
                Press(pane, "GroupIfButton");
                Assert.Equal(2, Steps(pane).Count);
                grid.SelectedIndex = 0;
                Pick(pane, "MessageBox", "S2F41_Start");
                grid.SelectedIndex = 1;
                Press(pane, "GroupIfButton");
                var step = pane.Rows[0].Scenario!.Steps[1];
                Assert.Equal("{received:S2F41_Start/RCMD} == START", step.If);
                Assert.Equal(new[] { "받기", "조건", "보내기" }, Steps(pane).Select(s => s.KindText));
                Assert.Equal("RCMD = START", Steps(pane)[1].What);
                Assert.Equal(Visibility.Visible, Part<FrameworkElement>(pane, "ConditionField").Visibility);
                Assert.Equal(Visibility.Collapsed, Part<FrameworkElement>(pane, "RepeatField").Visibility);
                Assert.Equal(Visibility.Collapsed, Part<FrameworkElement>(pane, "DelayField").Visibility);

                // 항목을 바꾸면 비교할 값도 그 항목의 값이 된다.
                Pick(pane, "ConditionItemBox", "{received:S2F41_Start/LOTID}");
                Assert.Equal("{received:S2F41_Start/LOTID} == LOT001", step.If);
                Pick(pane, "ConditionOperatorBox", "!=");
                Part<TextBox>(pane, "ConditionValueBox").Text = "LOT777";
                Assert.Equal("{received:S2F41_Start/LOTID} != LOT777", step.If);
                Assert.Equal("LOTID ≠ LOT777", Steps(pane)[1].What);

                // 크기는 수일 때만 견준다. 고칠 때까지 앞의 조건을 둔다.
                Pick(pane, "ConditionOperatorBox", ">");
                Assert.Equal(Visibility.Visible, Part<FrameworkElement>(pane, "ConditionProblem").Visibility);
                Assert.Equal("{received:S2F41_Start/LOTID} != LOT777", step.If);
                Assert.False(Part<Button>(pane, "RunButton").IsEnabled);
                Part<TextBox>(pane, "ConditionValueBox").Text = "10";
                Assert.Equal("{received:S2F41_Start/LOTID} > 10", step.If);
                Assert.Equal(Visibility.Collapsed, Part<FrameworkElement>(pane, "ConditionProblem").Visibility);
                Assert.Empty(pane.Rows[0].Problems);

                // 다음 단계로 가는 길은 둘이다: 안의 단계를 하고, 건너뛰고.
                grid.SelectedItems.Clear();
                Press(pane, "AddDelayButton");
                Assert.Equal(new[] { "1>2 out", "2>2-1 맞으면", "2-1>3 out", "2>3 아니면" }, canvas.Model!.Edges.Select(x => x.FromNode + ">" + x.ToNode + " " + x.FromPort));
                Assert.Equal(new[] { "맞으면", "아니면" }, canvas.Model.FindNode("2")!.OutputPorts);

                // 되풀이 안의 조건은 두 길 모두 되풀이로 돌아간다.
                grid.SelectedIndex = 1;
                Press(pane, "GroupButton");
                Assert.Equal(new[] { "1>2 out", "2>2-1 실행", "2-1>2-1-1 맞으면", "2-1-1>2 반복", "2-1>2 아니면", "2>3 완료" },
                    canvas.Model.Edges.Select(x => x.FromNode + ">" + x.ToNode + " " + x.FromPort));
                Press(pane, "UndoButton");

                // 앞의 받기를 지우면 조건에 표시되고, 묶음을 풀면 안의 단계만 남는다.
                grid.SelectedIndex = 0;
                Press(pane, "DeleteStepButton");
                Assert.Equal("앞 단계에서 받지 않는 메시지: S2F41_Start", Assert.Single(pane.Rows[0].Problems).Text);
                grid.SelectedIndex = 0;
                Assert.EndsWith("(앞에서 받지 않음)", ((ScenarioChoice)Part<ComboBox>(pane, "ConditionItemBox").SelectedItem).Label);
                Press(pane, "UngroupButton");
                Assert.Equal(new[] { "보내기", "쉬기" }, Steps(pane).Select(s => s.KindText));
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public void What_is_wrong_is_shown_on_the_step_and_stops_the_run() => _wpf.Run(() =>
        {
            Write("wrong", "name: 틀린 것\nsteps:\n  - delay: 1s\n  - send: S9F99_None\n");
            Write("broken", "steps:\n  - sned: A\n");
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var pane = ShowScenarios(window);
                WpfThread.Settle(); // SMD가 바뀌면 조금 뒤에 다시 본다
                Assert.Equal(2, pane.Rows.Count);
                var broken = pane.Rows.Single(r => r.Error != null);
                Assert.Equal("읽지 못함", broken.StateText);
                Select(pane, broken);
                Assert.Equal(Visibility.Collapsed, Part<FrameworkElement>(pane, "EditorPanel").Visibility);
                Assert.Contains("sned", Part<TextBlock>(pane, "EditorEmptyText").Text);

                var row = pane.Rows.Single(r => r.Error is null);
                Select(pane, row);
                Assert.Equal("확인 필요: SMD에 메시지 없음: S9F99_None", row.StateText);
                Assert.Equal("warning", Steps(pane)[1].Tone);
                Assert.False(Part<Button>(pane, "RunButton").IsEnabled);
                Assert.StartsWith("2번 단계: ", Part<TextBlock>(pane, "RunHint").Text);
                Assert.False(pane.Run());

                // 메시지를 고치면 사라지고, 남은 까닭은 연결이다.
                Part<DataGrid>(pane, "StepGrid").SelectedIndex = 1;
                Pick(pane, "MessageBox", "S6F11_LotStarted");
                Assert.Empty(row.Problems);
                Assert.StartsWith("연결 안 됨", Part<TextBlock>(pane, "RunHint").Text);

                // 메시지를 받아 시작하려면 첫 단계가 받기여야 한다.
                Part<ComboBox>(pane, "StartBox").SelectedIndex = (int)ScenarioStart.Received;
                Assert.Equal("첫 단계는 '받기' 필요", Assert.Single(row.Problems).Text);
                Assert.Empty(window.Scenarios.Scenarios);
                Part<ComboBox>(pane, "StartBox").SelectedIndex = (int)ScenarioStart.Every;
                Assert.Equal("10초마다", row.StartText);
                Assert.Same(row.Scenario, Assert.Single(window.Scenarios.Scenarios));

                // 읽지 못하는 글은 칸 아래에 알리고, 앞의 값을 둔 채 저장을 막는다.
                Part<TextBox>(pane, "EveryBox").Text = "곧";
                Assert.Equal(Visibility.Visible, Part<TextBlock>(pane, "StartProblem").Visibility);
                Assert.Equal(TimeSpan.FromSeconds(10), row.Scenario!.EveryValue);
                Assert.False(pane.Save());
                Part<TextBox>(pane, "EveryBox").Text = "2m";
                Assert.True(pane.Save());
                Assert.Equal("2분마다", row.StartText);
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public void The_smallest_window_does_not_cut_off_the_run_button() => _wpf.Run(() =>
        {
            Write("small", "steps:\n  - send: S6F11_LotEnded\n    reply: S6F12\n");
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                var pane = ShowScenarios(window);
                var editor = Part<FrameworkElement>(pane, "EditorPanel");
                var run = Part<FrameworkElement>(pane, "RunButton");
                Assert.True(run.ActualHeight > 20);
                Assert.True(run.TranslatePoint(new Point(run.ActualWidth, run.ActualHeight), pane).Y <= pane.ActualHeight - 16, "실행 단추가 잘린다");
                // The canvas now fills the panel. The floating toolbar needs the bottom clearance.
                var corner = editor.TranslatePoint(new Point(editor.ActualWidth, editor.ActualHeight), pane);
                Assert.True(corner.Y <= pane.ActualHeight && corner.X <= pane.ActualWidth, "편집 칸이 잘린다");
                var add = Part<Button>(pane, "AddNodeButton");
                var viewport = Part<ScrollViewer>(pane, "CanvasScroll");
                var buttonEnd = add.TranslatePoint(new Point(add.ActualWidth, add.ActualHeight), viewport);
                Assert.True(add.ActualHeight > 20 && buttonEnd.X <= viewport.ActualWidth);
                Assert.True(buttonEnd.Y <= viewport.ActualHeight - 16, "노드 추가 단추가 잘린다");
                // 좁으면 도구 줄의 글을 감춘다. 이름은 화면 읽기 프로그램에 남고, 칸이 넓어지면 글이 돌아온다.
                var fit = Part<Button>(pane, "FitButton");
                Assert.Null(fit.Content);
                Assert.Equal("화면 맞춤", System.Windows.Automation.AutomationProperties.GetName(fit));
                // 화면이 작은 PC에서는 창을 넓힐 수 없으므로 옆 칸을 접어 캔버스를 넓힌다.
                window.Width = SideFold.Narrow; // 테두리를 빼면 경계보다 좁다.
                WpfThread.Settle();
                Assert.Equal(Visibility.Collapsed, ((FrameworkElement)window.FindName("ScenarioSidebar")).Visibility);
                Assert.Equal("화면 맞춤", fit.Content);
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public void Step_keys_work_only_in_the_step_list() => _wpf.Run(() =>
        {
            Write("keys", "steps:\n  - delay: 1s\n  - delay: 2s\n  - delay: 3s\n");
            var window = Open();
            try
            {
                var pane = ShowScenarios(window);
                var grid = Part<DataGrid>(pane, "StepGrid");
                string Shown() => string.Join(" ", Steps(pane).Select(s => s.What));
                Assert.True(window.HandleKey(Key.Down, ModifierKeys.Alt, grid));
                Assert.Equal("2초 1초 3초", Shown());
                Assert.True(window.HandleKey(Key.D, ModifierKeys.Control, grid));
                Assert.Equal("2초 1초 1초 3초", Shown());
                Assert.Equal(2, grid.SelectedIndex);
                Assert.True(window.HandleKey(Key.Delete, ModifierKeys.None, grid));
                Assert.Equal("2초 1초 3초", Shown());
                Assert.False(window.HandleKey(Key.Delete, ModifierKeys.None, Part<TextBox>(pane, "NameBox")));
                Assert.False(window.HandleKey(Key.Up, ModifierKeys.Alt, Part<TextBox>(pane, "NameBox")));
                Assert.Equal("2초 1초 3초", Shown());

                // 여러 줄을 묶고 푼다.
                grid.SelectAll();
                Press(pane, "GroupButton");
                Assert.Equal("2번 2초 1초 3초", Shown());
                Press(pane, "UngroupButton");
                Assert.Equal("2초 1초 3초", Shown());
                Assert.Equal(3, grid.SelectedItems.Count);
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public void Unsaved_scenarios_are_asked_about_and_comments_are_not_lost_silently() => _wpf.Run(() =>
        {
            var path = Write("memo", "# 적어 둔 말\nname: 메모\nsteps:\n  - delay: 1s\n");
            var window = Open();
            try
            {
                var asked = new List<string>();
                var answer = MessageBoxResult.Cancel;
                window.AskOverride = text =>
                {
                    asked.Add(text);
                    return answer;
                };
                var pane = ShowScenarios(window);
                Part<TextBox>(pane, "NameBox").Text = "메모 2";
                Assert.Equal("메모 2 *", pane.Rows[0].Title);
                window.Close();
                Assert.True(window.IsVisible); // 그만두면 닫지 않는다
                Assert.Contains("메모 2", Assert.Single(asked));

                answer = MessageBoxResult.No;
                Assert.False(pane.Save()); // 주석이 지워진다고 묻는다
                Assert.Contains("주석", asked.Last());
                Assert.StartsWith("# 적어 둔 말", File.ReadAllText(path));
                answer = MessageBoxResult.Yes;
                Assert.True(pane.Save());
                Assert.Equal("메모 2", Scenario.Load(path).Name);

                // 저절로 시작하는 것의 사본은 꺼 둔다(같은 메시지가 두 번 나가지 않게).
                Part<ComboBox>(pane, "StartBox").SelectedIndex = (int)ScenarioStart.Connected;
                Press(pane, "CopyButton");
                Assert.Equal("메모 2 사본", pane.Rows[1].Name);
                Assert.False(pane.Rows[1].Scenario!.IsAutomatic);
                Assert.True(pane.Rows[0].Scenario!.IsAutomatic);

                Select(pane, pane.Rows[0]);
                Assert.True(pane.DeleteSelected());
                Assert.False(File.Exists(path));
                Assert.Equal("메모 2 사본", Assert.Single(pane.Rows).Name);
                answer = MessageBoxResult.No;
            }
            finally
            {
                window.Close();
            }
        });

        /// <summary>연결되면 저절로 나갈 메시지를 연결을 시작할 때 막대로 보이고, 거기서 끌 수 있다.</summary>
        [Fact]
        public void Starting_the_connection_shows_what_will_be_sent_by_itself() => _wpf.Run(() =>
        {
            Write("auto", "name: 시작\nstart: connected\nsteps:\n  - send: S6F11_LotStarted\n");
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                Box(window, "PortBox").Text = FreePort().ToString();
                Assert.True(window.StartSession());
                var bar = (NexaFramework.Design.Wpf.NoticeBarWidget)window.FindName("NoticeBar");
                Assert.True(bar.IsOpen);
                Assert.Equal("저절로 보낼 시나리오 1개", bar.Title);
                bar.ActionCommand!.Execute(null);
                Assert.False(bar.IsOpen);
                Assert.Empty(window.Scenarios.SelfSending());
                window.StopSession();
            }
            finally
            {
                window.Close();
            }
        });

        [Fact]
        public async Task A_scenario_runs_on_the_window_connection_and_live_rows_become_a_scenario()
        {
            Write("lot", "name: LOT\nstart: received\nsteps:\n  - receive: S2F41_Start\n    answer: S2F42_HostCommandAck\n    set: { HCACK: 4 }\n" +
                         "  - repeat: 2\n    steps:\n      - send: S6F11_LotEnded\n        set: { LOTID: 'LOT{n:000}' }\n        reply: S6F12\n");
            Write("wait", "name: 기다림\nsteps:\n  - receive: S10F3\n    within: 0\n");
            var port = FreePort();
            SecsWindow window = null!;
            ScenarioPanel pane = null!;
            _wpf.Run(() =>
            {
                window = Open();
                Assert.True(window.OpenSmd(SampleSmd()));
                Box(window, "PortBox").Text = port.ToString();
                Assert.True(window.StartSession());
                pane = ShowScenarios(window);
            });
            var lots = new System.Collections.Concurrent.ConcurrentQueue<string>();
            var host = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, T3 = 10, T5 = 1 })
            {
                ReplyPicker = request =>
                {
                    lots.Enqueue(SmlText.Write(request.Root!));
                    return Task.FromResult<SecsMessage?>(request.CreateReply(Item.B(0)));
                },
            };
            try
            {
                host.Start();
                await TestSupport.EventuallyAsync(() => host.IsConnected && On(() => window.IsConnected), "창이 연결되지 않았다");

                // 자동 응답(HCACK 0)보다 시나리오의 답이 먼저다.
                var start = SmdFile.Load(SampleSmd()).Messages.First(m => m.Name == "S2F41_Start");
                var reply = await Within(host.SendAsync(2, 41, true, start.Body!.ToItem()));
                Assert.Contains("0x04", SmlText.Write(reply!.Root!));
                await TestSupport.EventuallyAsync(() => On(() => pane.Rows.Single(r => r.Name == "LOT").Tone) == "success", "시나리오가 끝나지 않았다");
                Assert.Equal(2, lots.Count);
                Assert.Contains("LOT002", lots.Last());
                _wpf.Run(() =>
                {
                    Select(pane, pane.Rows.Single(r => r.Name == "LOT"));
                    Assert.Equal(new[] { "받음, 답 S2F42", "2번 완료", "보냄, 답 S6F12" }, Steps(pane).Select(s => s.StateText));

                    // F5로 실행한다. 다시 눌러도 중지하지 않는다.
                    Select(pane, pane.Rows.Single(r => r.Name == "기다림"));
                    Assert.True(window.HandleKey(Key.F5, ModifierKeys.None, null));
                    Assert.False(Part<Button>(pane, "RunButton").IsEnabled);
                });
                await TestSupport.EventuallyAsync(() => On(() => Steps(pane)[0].StateText) == "실행 중", "단계가 시작하지 않았다");
                _wpf.Run(() =>
                {
                    Assert.True(window.HandleKey(Key.F5, ModifierKeys.None, null));
                    Assert.True(pane.Rows.Single(r => r.Name == "기다림").IsRunning);

                    // 다른 탭에서도 도는 수가 보이고 STOP이 듣는다. 자동으로 시작하는 LOT도 꺼진다.
                    ((TabControl)window.FindName("Tabs")).SelectedItem = window.FindName("ViewerTab");
                    Assert.Equal("실행 중 시나리오 1개", ((TextBlock)window.FindName("ScenarioStateText")).Text);
                    Assert.True(window.HandleKey(Key.F5, ModifierKeys.Shift, null));
                    Assert.True(pane.Rows.Single(r => r.Name == "LOT").IsHeld);
                });
                await TestSupport.EventuallyAsync(() => On(() => pane.Rows.Single(r => r.Name == "기다림").StateText).StartsWith("중지"), "중지되지 않았다");
                Assert.Equal("중지", On(() => Steps(pane)[0].StateText));

                await TestSupport.EventuallyAsync(() => On(() => ((TextBlock)window.FindName("ScenarioStateText")).Text) == "자동 시작 꺼진 시나리오 1개", "자동 시작이 꺼진 것이 보이지 않는다");
                _wpf.Run(() =>
                {
                    Assert.False(((Button)window.FindName("StopScenariosButton")).IsEnabled);
                    Press(window, "ResumeScenariosButton");
                    Assert.False(pane.Rows.Single(r => r.Name == "LOT").IsHeld);
                    Assert.Equal("자동 시작 시나리오 1개", ((TextBlock)window.FindName("ScenarioStateText")).Text);

                    // 고른 시나리오만 중지하고 재개한다.
                    Select(pane, pane.Rows.Single(r => r.Name == "LOT"));
                    Press(pane, "StopButton");
                    Assert.True(pane.Rows.Single(r => r.Name == "LOT").IsHeld);
                    Assert.EndsWith("(중지함)", pane.Rows.Single(r => r.Name == "LOT").StartText);
                    Assert.Equal("재개", Part<Button>(pane, "StopButton").Content);
                    Press(pane, "StopButton");
                    Assert.False(pane.Rows.Single(r => r.Name == "LOT").IsHeld);
                });

                // 주고받은 메시지를 골라 시나리오로 만든다. SMD에 없는 정의는 같이 넣는다.
                await TestSupport.EventuallyAsync(() => On(() => window.LiveCount) == 6, "주고받은 메시지 여섯 개가 보이지 않는다");
                _wpf.Run(() =>
                {
                    ((TabControl)window.FindName("Tabs")).SelectedIndex = 0;
                    window.Smd.Remove(window.Smd.Messages.First(m => m.Name == "S6F11_LotEnded"));
                    var live = Grid(window, "LiveGrid");
                    live.SelectAll();
                    Press(window, "LiveToScenarioButton");
                    Assert.Same(window.FindName("ScenarioTab"), ((TabControl)window.FindName("Tabs")).SelectedItem);
                    var made = pane.Rows.Last();
                    Assert.True(made.IsDirty);
                    Assert.Equal("S2F41_Start", made.Scenario!.Steps[0].Receive);
                    Assert.Equal(3, made.Scenario.Steps.Count);
                    Assert.Empty(made.Problems);
                    var added = made.Scenario.Steps[1].Send;
                    Assert.Contains(window.Smd.Messages, m => m.Name == added && m.Function == 11);
                    Assert.True(window.IsSmdDirty);
                });
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                _wpf.Run(() =>
                {
                    window.StopSession();
                    window.Close();
                });
            }
        }

        private string Write(string name, string yaml)
        {
            Directory.CreateDirectory(ScenarioFolder);
            var path = Path.Combine(ScenarioFolder, name + Scenario.Extension);
            File.WriteAllText(path, yaml);
            return path;
        }

        private static ScenarioPanel ShowScenarios(SecsWindow window)
        {
            ((TabControl)window.FindName("Tabs")).SelectedItem = window.FindName("ScenarioTab");
            WpfThread.Settle();
            return (ScenarioPanel)window.FindName("ScenarioPane");
        }

        private static T Part<T>(ScenarioPanel pane, string name)
            where T : class => (T)pane.FindName(name);

        private static void Press(ScenarioPanel pane, string name)
        {
            var button = Part<Button>(pane, name);
            Assert.True(button.IsEnabled, name);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        }

        private static void Select(ScenarioPanel pane, ScenarioRow row) => Part<ListBox>(pane, "ScenarioList").SelectedItem = row;

        private static IReadOnlyList<ScenarioStepRow> Steps(ScenarioPanel pane) => Part<DataGrid>(pane, "StepGrid").Items.Cast<ScenarioStepRow>().ToList();

        private static void Pick(ScenarioPanel pane, string box, string value)
        {
            var list = Part<ComboBox>(pane, box);
            list.SelectedItem = list.Items.Cast<ScenarioChoice>().Single(c => c.Value == value);
        }

        /// <summary>값 칸 옆의 "받은 값 넣기"를 눌러 열린 메뉴.</summary>
        private static ContextMenu ReceivedMenu(ScenarioPanel pane, string label)
        {
            WpfThread.Settle();
            var list = Part<ItemsControl>(pane, "ValueList");
            var line = (ContentPresenter)list.ItemContainerGenerator.ContainerFromItem(Value(pane, label));
            var button = ((Grid)System.Windows.Media.VisualTreeHelper.GetChild(line, 0)).Children.OfType<Button>().Single();
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var menu = button.ContextMenu!;
            menu.IsOpen = false;
            return menu;
        }

        private static ScenarioValueRow Value(ScenarioPanel pane, string label) =>
            Part<ItemsControl>(pane, "ValueList").Items.Cast<ScenarioValueRow>().Single(r => r.Label == label);
    }
}
