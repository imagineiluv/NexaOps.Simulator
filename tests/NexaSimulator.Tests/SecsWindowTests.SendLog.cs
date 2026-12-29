using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexaGEM.Abstractions;
using NexaSimulator.Desktop;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using Xunit;

namespace NexaSimulator.Tests
{
    /// <summary>로그로 보내기 창: 로그를 넣으면 형식을 확인하고, 고른 것을 그대로 보낸다.</summary>
    public sealed partial class SecsWindowTests
    {
        [Fact]
        public void Sender_buttons_switch_both_directions_without_losing_edits() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S2F41 W <L 2 <A 5 'START'> <L 0 CPCOUNT>>\nRECV S1F1 W\nS1F3 W");
                var row = send.Rows[0];
                row.Fields[0].Value = "STOP";
                var host = (RadioButton)send.FindName("HostSender");
                Assert.True(host.IsEnabled);
                host.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, host));
                Assert.True(host.IsChecked);
                Assert.Equal("호스트", row.Sender);
                Assert.True(row.CanSend);
                Assert.Equal("장비", send.Rows[1].Sender);
                Assert.False(send.Rows[1].CanSend);
                Assert.Equal("호스트 (추정)", send.Rows[2].Sender); // 방향이 없는 줄은 단추와 관계없다.
                Assert.True(send.Rows[2].CanSend);
                Assert.Equal("STOP", row.Fields[0].Value);
                var equipment = (RadioButton)send.FindName("EquipmentSender");
                equipment.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, equipment));
                Assert.True(equipment.IsChecked);
                Assert.False(row.CanSend);
                Assert.Equal("호스트", send.Rows[1].Sender);
                Assert.True(send.Rows[1].CanSend);
                Assert.Equal("STOP", send.Rows[0].Fields[0].Value);
                Press(send, "ResetButton");
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Log_editor_keeps_named_parameter_list_and_edits_the_first_pair() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText(@"SEND S2F41 W
< L 2
  <A 5 RCMD 'START'>
  <L 5 CPCOUNT
    < L 2
      <A 5 CPNAME 'LOTID'>
      <A 6 CPVAL 'LOT001'>
    >
    <L 2 <A 4 'PPID'> <A 2 'P1'>>
    <L 2 <A 4 'MODE'> <A 4 'AUTO'>>
    <L 2 <A 4 'PORT'> <A 1 '1'>>
    <L 2 <A 4 'SLOT'> <A 1 '2'>>
  >
>");
                var row = Assert.Single(send.Rows);
                Assert.True(row.CanSend);
                Assert.Empty(row.Entry.Notes);
                row.Fields.Single(f => f.Name == "LOTID").Value = "LOT002";
                var parameters = row.Entry.Body!.Children[1];
                Assert.Equal("CPCOUNT", parameters.Name);
                Assert.Equal(5, parameters.Children.Count);
                Assert.Equal("LOT002", parameters.Children[0].Children[1].Item.GetString());
                Assert.Equal("LOT001", row.Original.Body!.Children[1].Children[0].Children[1].Item.GetString());
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Tagged_list_preserves_both_TID_fields_in_log_editor() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S1F3 W\n<L 2>\n<A 1 [TID] ‘1’ />\n<A 1 [TID] ‘1’ />\n</>");
                var row = Assert.Single(send.Rows);
                Assert.Null(row.Entry.Problem);
                Assert.Empty(row.Entry.Notes);
                Assert.True(row.CanSend);
                var children = row.Entry.Body!.Children;
                Assert.Equal(2, children.Count);
                Assert.All(children, item =>
                {
                    Assert.Equal("TID", item.Name);
                    Assert.Equal("1", item.Item.GetString());
                });
                row.Fields.Last().Value = "2";
                Assert.Equal(new[] { "1", "2" }, row.Entry.Body!.Children.Select(c => c.Item.GetString()));
                send.Close();
            }
            finally { window.Close(); }
        });

        /// <summary>시각·방향이 SxFy와 다른 줄에 있고 &lt;/L&gt;로 닫는 로그도 붙여 넣어 바로 고르고 고친다.</summary>
        [Fact]
        public void A_log_with_split_header_lines_is_ready_to_send() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                var send = window.CreateSendLog(false);
                send.LoadText(SecsLogTests.TaggedLog);
                ((RadioButton)send.FindName("HostSender")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(new[] { "S10F3 W True", "S10F4 False", "S2F41 W True", "S1F1 W False" }, send.Rows.Select(r => r.SxFy + " " + r.CanSend));
                Assert.Equal(new[] { "Terminal Display, Single", "OPCALL" }, new[] { send.Rows[0].Title, send.Rows[2].Title });
                send.Rows[2].Fields.Single(f => f.Name == "EQPID").Value = "EQ-02";
                Assert.Equal("EQ-02", send.Rows[2].Entry.Body!.Children[1].Children[0].Children[1].Item.GetString());
                Assert.Equal("OPCALL", send.Rows[2].Title);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Tagged_lists_validate_nested_counts_and_require_a_close()
        {
            var notes = new List<string>();
            var root = SmlText.Read("< L 2><L 2 CPCOUNT><A 2 [ID] 'X/' /></><L 0></></>", notes);
            Assert.Equal(2, root.Children.Count);
            Assert.Equal("X/", root.Children[0].Children.Single().Item.GetString());
            Assert.Contains("CPCOUNT", Assert.Single(notes));
            Assert.Throws<FormatException>(() => SmlText.Read("<L 2><A 1 [TID] ‘1’ />"));
            Assert.Equal(2, SmlText.Read("<L 2 <L 0> <A 'Y'>>").Children.Count);
        }

        [Fact]
        public void Named_lists_preserve_child_names_and_validate_declared_counts()
        {
            var notes = new List<string>();
            var list = SmlText.Read("<L 2 CPCOUNT\n< L 0 EMPTY>>", notes);
            Assert.Equal("EMPTY", Assert.Single(list.Children).Name);
            Assert.Contains("CPCOUNT", Assert.Single(notes));
            var unnamed = SmlText.Read("<L 1 LOTID=<A 'X'>>");
            Assert.Empty(unnamed.Name);
            Assert.Equal("LOTID", Assert.Single(unnamed.Children).Name);
            var hyphenated = SmlText.Read("<L 1 LOT-ID=<A 'X'>>");
            Assert.Empty(hyphenated.Name);
            Assert.Equal("LOT-ID", Assert.Single(hyphenated.Children).Name);
        }

        [Fact]
        public void Log_editor_separates_field_names_from_quoted_payloads() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S6F11 W\n< L 2\n<A 3 CEID ‘102’>\n<L 5\n" +
                    "<A 1 ID 'X'>\n<A 1 LOT_ID \"Y\">\n<A 1 Z “Q”>\n<A 3 ABC>\n<A 3 ‘A'B’>\n>\n>");
                var row = Assert.Single(send.Rows);
                var field = row.Fields.Single(f => f.Name == "CEID");
                Assert.Equal("102", field.Value);
                Assert.Equal("102", row.Original.Body!.Item.Items[0].GetString());
                Assert.Equal(new[] { "X", "Y", "Q", "3 ABC", "A'B" },
                    row.Entry.Body!.Item.Items[1].Items.Select(i => i.GetString()));
                field.Value = "103";
                Assert.Equal("103", row.Entry.Body!.Item.Items[0].GetString());
                Assert.True(row.CanSend);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Log_editor_reads_space_separated_counts_without_changing_values() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S2F41 W\n< L 2\n<A 1 \"X\">\n<L 5\n" +
                    "<A 1>\n<U4 1 7>\n<A 3 'ABC'>\n<L 0>\n<A 1 X>\n>\n>");
                var row = Assert.Single(send.Rows);
                Assert.Null(row.Entry.Problem);
                var items = row.Entry.Body!.Item.Items;
                Assert.Equal("X", items[0].GetString());
                var nested = items[1].Items;
                Assert.Equal(5, nested.Count);
                Assert.Equal("1", nested[0].GetString());
                Assert.Equal("1 7", SmlText.ValueOf(nested[1]));
                Assert.Equal("ABC", nested[2].GetString());
                Assert.Empty(nested[3].Items);
                Assert.Equal("1 X", nested[4].GetString());
                Assert.True(row.CanSend);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Log_editor_keeps_original_and_matches_parameters_by_name() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                window.AskOverride = _ => MessageBoxResult.Yes;
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S2F41 W <L <A 'START'> <L <L <A 'LOTID'> <A 'LOT001'>>>>\n" +
                    "SEND S2F41 W <L <A 'START'> <L <L <A 'PPID'> <A 'LOT001'>> <L <A 'LOTID'> <A 'LOT101'>>>>");
                var row = send.Rows[0];
                var field = row.Fields.Single(f => f.Name == "LOTID");
                ((DataGrid)send.FindName("FieldGrid")).SelectedItem = field;
                field.Value = "LOT002";
                Assert.Equal("LOT001", row.Original.Body!.Item.Items[1].Items[0].Items[1].GetString());
                Assert.Equal("LOT002", row.Entry.Body!.Item.Items[1].Items[0].Items[1].GetString());
                Press(send, "ApplyButton");
                Assert.Equal("LOT002", send.Rows[1].Fields.Single(f => f.Name == "LOTID").Value);
                Assert.Equal("LOT001", send.Rows[1].Fields.Single(f => f.Name == "PPID").Value);
                field.Value = "한글";
                Assert.False(row.CanSend);
                Assert.NotNull(field.Error);
                Press(send, "ResetButton");
                Assert.Same(row.Original, row.Entry);
                Assert.True(row.CanSend);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Invalid_values_and_reparsing_never_expand_the_selection() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S6F11 W <L <U4 1> <U4 2> <L>>\nSEND S9F7 <B 1>\nS1F1 W\nRECV S1F1 W");
                Assert.Equal(new[] { true, false, true, false }, send.Rows.Select(r => r.CanSend)); // 방향이 없는 S1F1은 보낼 수 있다.
                var field = send.Rows[0].Fields[1];
                foreach (var bad in new[] { "-1", "4294967296", "1 2", "" })
                {
                    field.Value = bad;
                    Assert.False(send.Rows[0].CanSend);
                    Assert.False(send.Rows[0].IsPicked);
                }
                field.Value = field.Original;
                send.Rows[0].IsPicked = false;
                ((TextBox)send.Input.FindName("LogBox")).Text = "SEND S1F1 W\nSEND S1F3 W";
                send.Input.Flush();
                Assert.All(send.Rows, r => Assert.False(r.IsPicked));
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public async Task Vendor_log_replays_edited_lots_and_stops_on_rejection()
        {
            var port = FreePort();
            SecsWindow window = null!;
            SendLogWindow send = null!;
            var received = new List<string>();
            string? question = null;
            _wpf.Run(() =>
            {
                window = Open();
                window.AskOverride = text => { question = text; return MessageBoxResult.Yes; };
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                send = window.CreateSendLog(false);
                Assert.True(send.Input.LoadFile(TestSupport.Sample("secs", "example-vendor.log")));
                Assert.Equal("S2F41 W", send.Rows.Single(r => r.IsPicked).SxFy);
                send.Rows[2].Fields.Single(f => f.Name == "LOTID").Value = "LOT007";
                Box(send, "RepeatBox").Text = "3";
                ((CheckBox)send.FindName("IncrementBox")).IsChecked = true;
                Press(send, "ConnectButton");
            });
            var equipment = new SecsSession(new SecsSessionSettings
            {
                Role = EquipmentRole.Equipment, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 3, T5 = 1
            })
            {
                ReplyPicker = request =>
                {
                    if (request.Stream != 2 || request.Function != 41) return Task.FromResult<SecsMessage?>(null);
                    lock (received)
                    {
                        received.Add(request.Root!.Items[1].Items[0].Items[1].GetString());
                        return Task.FromResult<SecsMessage?>(request.CreateReply(Item.L(Item.B((byte)(received.Count == 1 ? 0 : 1)), Item.L())));
                    }
                }
            };
            try
            {
                equipment.Start();
                await TestSupport.EventuallyAsync(() => On(() => window.IsConnected), "호스트 연결 실패", 15000);
                Task run = Task.CompletedTask;
                _wpf.Run(() => run = send.SendPickedAsync());
                await Within(run);
                lock (received) Assert.Equal(new[] { "LOT007", "LOT008" }, received);
                Assert.Contains("총 3건", question);
                _wpf.Run(() =>
                {
                    Assert.Equal("HCACK 1", send.Rows[2].ResultText);
                    Assert.Equal(2, send.History.Count);
                    Assert.Contains("LOT008", send.History[1].Detail);
                    Assert.Contains("HCACK 1", TransmissionRecord.Report(send.History));
                    Assert.Contains("응답 본문 다름", Box(send, "ReplyBox").Text);
                    Assert.Equal("LOT007", send.Rows[2].Fields[1].Value);
                });
            }
            finally
            {
                await Within(equipment.DisposeAsync().AsTask());
                _wpf.Run(() => { window.StopSession(); send.Close(); window.Close(); });
            }
        }

        [Fact]
        public void Selecting_a_reply_loads_only_its_request_and_keeps_the_recorded_reply() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                ((TabControl)window.FindName("Tabs")).SelectedItem = window.FindName("ViewerTab");
                Assert.True(window.OpenLog(TestSupport.Sample("secs", "example-vendor.log")));
                Grid(window, "ViewerGrid").SelectedIndex = 3;
                Press(window, "EditViewerButton");
                var send = window.CreateSendLog(false);
                var row = Assert.Single(send.Rows);
                Assert.Equal("S2F41 W", row.SxFy);
                Assert.True(row.IsPicked);
                Assert.Equal("S2F42", row.Recorded!.SxFy);
                Assert.Contains("S2F42", Box(send, "ReplyBox").Text);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Writer_switch_preserves_choices() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S1F1 W\nSEND S1F3 W\nRECV S1F13 W");
                send.Rows[1].IsPicked = false;
                Box(send, "RepeatBox").Text = "5";
                var writer = (ComboBox)send.Input.FindName("WriterBox");
                writer.SelectedIndex = 1;
                writer.SelectedIndex = 0;
                Assert.Equal("S1F1 W", send.Rows.Single(r => r.IsPicked).SxFy);
                Assert.Equal("5", Box(send, "RepeatBox").Text);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Batch_edits_are_undoable_and_recovery_requires_reselection() => _wpf.Run(() =>
        {
            var path = System.IO.Path.GetTempFileName();
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.DraftPath = path;
                send.LoadText("SEND S6F11 W <L <U4 1> <U4 2> <L>>");
                Box(send, "VariablesBox").Text = "EVENT=5023";
                send.PasteFields("DATAID\t{SEQ:000}\r\nCEID\t{EVENT}");
                Assert.Equal(5023u, send.Rows[0].Entry.Body!.Item.Items[1].GetValue<uint>());
                Press(send, "UndoButton");
                Assert.Equal(0, send.Rows[0].Changes);
                Press(send, "RedoButton");
                Assert.Equal(2, send.Rows[0].Changes);
                send.Close();
                var next = window.CreateSendLog(false);
                next.DraftPath = path;
                next.Recover();
                Assert.Equal(5023u, next.Rows[0].Entry.Body!.Item.Items[1].GetValue<uint>());
                Assert.False(next.Rows[0].IsPicked);
                Assert.Equal("{SEQ:000}", next.Rows[0].Fields[0].Value);
                next.Close();
            }
            finally { window.Close(); System.IO.File.Delete(path); }
        });

        [Theory]
        [InlineData(6,12,"ACKC6")]
        [InlineData(5,2,"ACKC5")]
        [InlineData(10,4,"ACKC10")]
        public void Negative_acknowledgements_are_warnings(byte stream, byte function, string name)
        {
            var result = SendOutcome.FromReply(new SecsMessage(stream, function, false, Item.B(1)), "");
            Assert.Equal("warning", result.Tone);
            Assert.Contains(name, result.Text);
        }

        [Theory]
        [InlineData(1,14)]
        [InlineData(2,42)]
        public void Recovery_incomplete_ack_list_is_not_success(byte stream, byte function)
        {
            var result = SendOutcome.FromReply(new SecsMessage(stream, function, false, Item.L(Item.B(0))), "");
            Assert.Equal("warning", result.Tone);
        }

        [Fact]
        public void Recovery_inferred_response_is_not_verified()
        {
            var entries = SecsLog.Read("SEND S6F11 W <U4 1>\nRECV S6F12 <B 0>");
            var smd = SmdFromLog.Build(entries, EquipmentRole.Equipment).File;
            var step = Assert.Single(NexaSimulator.Scenarios.ScenarioFromMessages.Build(entries, entries,
                EquipmentRole.Equipment, smd, _ => null, verify: true));
            Assert.False(step.Values);
            Assert.Null(step.Reply);
        }

        [Fact]
        public void Recovery_wrong_ack_parameters_and_reserved_ack_are_not_success()
        {
            Assert.Equal("warning", SendOutcome.FromReply(new SecsMessage(2, 42, false, Item.L(Item.B(0), Item.L(Item.L(Item.B(6), Item.B(1))))), "").Tone);
            Assert.Equal("warning", SendOutcome.FromReply(new SecsMessage(6, 12, false, Item.B(255)), "").Tone);
            Assert.Equal("warning", SendOutcome.FromReply(new SecsMessage(6, 12, true, Item.B(0)), "").Tone);
        }

        [Fact]
        public async Task Recovery_closing_and_reopening_does_not_resend_an_active_request()
        {
            var port = FreePort();
            SecsWindow window = null!;
            SendLogWindow oldWindow = null!;
            SendLogWindow nextWindow = null!;
            var received = 0;
            var observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _wpf.Run(() =>
            {
                window = Open();
                window.AskOverride = _ => MessageBoxResult.Yes;
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                oldWindow = window.CreateSendLog(false);
                Assert.True(oldWindow.Input.LoadFile(TestSupport.Sample("secs", "example-vendor.log")));
                Assert.Single(oldWindow.Rows.Where(r => r.IsPicked));
                Press(oldWindow, "ConnectButton");
            });
            await using var equipment = new SecsSession(new SecsSessionSettings
            {
                Role = EquipmentRole.Equipment, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 5, T5 = 1
            })
            {
                ReplyPicker = async request =>
                {
                    if (request.Stream != 2 || request.Function != 41) return null;
                    System.Threading.Interlocked.Increment(ref received);
                    observed.TrySetResult(true);
                    await release.Task;
                    return request.CreateReply(Item.L(Item.B(0), Item.L()));
                }
            };
            try
            {
                equipment.Start();
                await TestSupport.EventuallyAsync(() => On(() => window.IsConnected), "connect");
                Task send = Task.CompletedTask;
                _wpf.Run(() => send = oldWindow.SendPickedAsync());
                await Within(observed.Task);
                _wpf.Run(() => oldWindow.Close());
                await Within(send);
                Guid operation = Guid.Empty;
                _wpf.Run(() =>
                {
                    operation = Assert.Single(oldWindow.History).OperationId;
                    nextWindow = window.CreateSendLog(false);
                    Assert.True(nextWindow.Input.LoadFile(TestSupport.Sample("secs", "example-vendor.log")));
                    Assert.Single(nextWindow.Rows.Where(r => r.IsPicked));
                    send = nextWindow.SendPickedAsync();
                });
                await Within(send);
                Assert.Equal(1, received);
                release.TrySetResult(true);
                await TestSupport.EventuallyAsync(() => On(() => oldWindow.History.Single().Status.Contains("S2F42")), "late receipt");
                _wpf.Run(() => Assert.Equal(operation, oldWindow.History.Single().OperationId));
                Assert.Equal(1, received);
            }
            finally
            {
                release.TrySetResult(true);
                _wpf.Run(() => { window.StopSession(); nextWindow?.Close(); window.Close(); });
            }
        }

        [Fact]
        public async Task Commercial_late_ack_after_t3_updates_original_history_without_rewriting_timeout()
        {
            var port = FreePort();
            SecsWindow window = null!;
            SendLogWindow sendWindow = null!;
            var received = 0;
            var observed = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _wpf.Run(() =>
            {
                window = Open();
                window.AskOverride = _ => MessageBoxResult.Yes;
                ((ComboBox)window.FindName("RoleBox")).SelectedIndex = 1;
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                Box(window, "T3Box").Text = "1";
                sendWindow = window.CreateSendLog(false);
                Assert.True(sendWindow.Input.LoadFile(TestSupport.Sample("secs", "example-vendor.log")));
                Assert.Single(sendWindow.Rows.Where(r => r.IsPicked));
                Press(sendWindow, "ConnectButton");
            });
            await using var equipment = new SecsSession(new SecsSessionSettings
            {
                Role = EquipmentRole.Equipment, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 5, T5 = 1
            })
            {
                ReplyPicker = async request =>
                {
                    if (request.Stream != 2 || request.Function != 41) return null;
                    System.Threading.Interlocked.Increment(ref received);
                    observed.TrySetResult(true);
                    await release.Task;
                    return request.CreateReply(Item.L(Item.B(0), Item.L()));
                }
            };
            try
            {
                equipment.Start();
                await TestSupport.EventuallyAsync(() => On(() => window.IsConnected), "connect");
                Task send = Task.CompletedTask;
                _wpf.Run(() => send = sendWindow.SendPickedAsync());
                await Within(observed.Task);
                await Within(send);
                Guid operation = Guid.Empty;
                string duration = "";
                _wpf.Run(() =>
                {
                    var timedOut = Assert.Single(sendWindow.History);
                    Assert.Contains("답 없음", timedOut.Status);
                    operation = timedOut.OperationId;
                    duration = timedOut.Duration;
                });
                release.TrySetResult(true);
                await TestSupport.EventuallyAsync(() => On(() => sendWindow.History.Single().Status.Contains("지연 응답")), "late durable receipt reflected", 4000);
                _wpf.Run(() =>
                {
                    var late = Assert.Single(sendWindow.History);
                    Assert.Equal(operation, late.OperationId);
                    Assert.Equal(duration, late.Duration);
                    Assert.Contains("답 없음", late.Status);
                    Assert.Contains("지연 응답", late.Status);
                });
                Assert.Equal(1, received);
            }
            finally
            {
                release.TrySetResult(true);
                _wpf.Run(() => { window.StopSession(); sendWindow.Close(); window.Close(); });
            }
        }

        [Fact]
        public void New_format_can_be_previewed_and_round_tripped() => _wpf.Run(() =>
        {
            var sample = System.IO.File.ReadAllText(TestSupport.Sample("secs", "example-vendor.log"));
            var wizard = new LogFormatWindow(sample, new[] { LogFormat.Auto });
            try
            {
                Assert.Contains("인식 4건", TextOf(wizard, "Status"));
                Assert.Contains("S2F41 W", Box(wizard, "PreviewText").Text);
                var format = new LogFormat("test", Box(wizard, "HeaderRule").Text, Box(wizard, "Tx").Text,
                    Box(wizard, "Rx").Text, Box(wizard, "Prefix").Text, false);
                var parsed = SecsLog.Read(sample, LogFormat.Parse(format.ToJson()));
                Assert.Equal(LogDirection.Received, parsed[2].Direction);
                Assert.Equal(12u, parsed[2].SystemBytes);
            }
            finally { wizard.Close(); }
        });

        [Fact]
        public void Scenario_checks_recorded_ack_and_does_not_pair_after_reconnect()
        {
            var entries = SecsLog.Read("SEND S6F11 W SB=5 <U4 1>\nRECV S6F12 SB=5 <B 0>\n" +
                "SEND S6F11 W SB=6 <U4 2>\nDISCONNECTED\nRECV S6F12 SB=6 <B 1>");
            var smd = SmdFromLog.Build(entries, EquipmentRole.Equipment, null).File;
            List<NexaSimulator.Scenarios.SecsStep> Make(System.Func<LogEntry, SmdMessage?> define) => NexaSimulator.Scenarios.ScenarioFromMessages.Build(
                entries.Take(3).ToArray(), entries, EquipmentRole.Equipment, smd, define, true);

            // 로그로 만든 SMD에는 S6F12라는 이름뿐이다. 단계에서는 번호로 읽히므로 이름을 갖춘 정의가 없으면 번호만 확인한다.
            var numbered = Make(_ => null);
            Assert.Equal("S6F12", numbered[0].Reply);
            Assert.False(numbered[0].Values);

            var asked = 0;
            SmdMessage? Define(LogEntry entry)
            {
                asked++;
                return smd.AddCopy(SmdFromLog.Build(new[] { entry }, EquipmentRole.Equipment).File.Messages[0], "S6F12_Ack");
            }

            for (var i = 0; i < 2; i++) // 다시 만들어도 같은 정의를 또 넣지 않는다.
            {
                var steps = Make(Define);
                Assert.Equal(2, steps.Count);
                Assert.True(steps[0].Values);
                Assert.Equal("S6F12_Ack", steps[0].Reply);
                Assert.Null(steps[1].Reply);
                var scenario = new NexaSimulator.Scenarios.Scenario { Steps = steps };
                scenario.Validate();
                Assert.Empty(scenario.Problems(smd));
            }

            Assert.Equal(1, asked);
        }

        [Fact]
        public void Named_sequence_time_and_random_variables_expand_before_sending() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                send.LoadText("SEND S2F41 W <L <A 'START'> <L <L <A 'LOTID'> <A 'LOT001'>>>>");
                var row = send.Rows[0];
                row.Fields[1].Value = "{PREFIX}{SEQ:0000}";
                Assert.False(row.CanSend);
                Box(send, "VariablesBox").Text = "PREFIX=ABC";
                Assert.Equal("ABC0001", row.Entry.Body!.Item.Items[1].Items[0].Items[1].GetString());
                Assert.True(row.CanSend);
                row.Fields[1].Value = "{NOW:yyyyMMdd}";
                Assert.Matches("^[0-9]{8}$", row.Entry.Body!.Item.Items[1].Items[0].Items[1].GetString());
                row.Fields[1].Value = "{RAND:100}";
                Assert.InRange(int.Parse(row.Entry.Body!.Item.Items[1].Items[0].Items[1].GetString()), 0, 99);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Practice_previews_three_lots_without_enabling_a_live_send() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = SendLogWindow.CreatePractice(window);
                Assert.True(send.Input.IsLocked);
                Assert.Equal(Visibility.Collapsed, ((Button)send.FindName("ConnectButton")).Visibility);
                Assert.Equal(Visibility.Collapsed, ((Button)send.FindName("SendButton")).Visibility);
                send.Rows[0].Fields.Single(f => f.Name == "LOTID").Value = "LOT010";
                var preview = send.CreatePreview()!;
                Assert.NotNull(preview);
                var rows = ((DataGrid)preview.FindName("GridRows")).Items.Cast<TransmissionRecord>().ToArray();
                Assert.All(rows, row => Assert.Equal("미전송", row.Status));
                Assert.Equal(3, rows.Length);
                Assert.Contains("LOT012", rows[2].Detail);
                Assert.Equal(Visibility.Collapsed, ((Button)preview.FindName("Proceed")).Visibility);
                preview.Close();
                Assert.True(send.SendPickedAsync().IsCompleted);
                Assert.Empty(send.History);
                Assert.False(window.IsStarted);
                send.Close();
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Offline_preview_locates_a_blocking_error_in_another_request() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                var send = window.CreateSendLog(false);
                Assert.Equal(Visibility.Visible, ((Border)send.FindName("Welcome")).Visibility);
                send.LoadText("SEND S6F11 W <L <U4 1> <U4 2> <L>>\nSEND S1F1 W");
                var grid = (DataGrid)send.FindName("RowGrid");
                send.Rows[0].Fields[1].Value = "-1";
                grid.SelectedIndex = 1;
                Assert.Null(send.CreatePreview());
                Press(send, "LocateButton");
                Assert.Equal(0, grid.SelectedIndex);
                Assert.Equal(1, ((DataGrid)send.FindName("FieldGrid")).SelectedIndex);
                send.Rows[0].Fields[1].Value = "3";
                var preview = send.CreatePreview();
                Assert.NotNull(preview);
                preview!.Close();
                Assert.Empty(send.History);
                send.Close();
            }
            finally { window.Close(); }
        });

        private const string MixedLog =
            "10:00:00 SEND S5F1 W <L <B 0x81> <U4 1001> <A \"PRESSURE\">>\n" + // 정의와 같다
            "10:00:01 RECV S5F2 <B 0x00>\n" +                                // 상대가 보낸 것
            "10:00:02 SEND S5F1 W <L <B 0x81> <U4 1001>>\n" +               // 항목 하나가 모자란다
            "10:00:03 SEND S5F1 W <L <B 0x81> <U4 10\n" +                   // 잘렸다
            "10:00:04 SEND S7F19 W\n" +                                      // SMD에 없다
            "10:00:05 SEND S2F18 <A \"2026010112000000\">\n";               // 응답. SMD에는 호스트가 보내는 것으로 있다

        private static string TextOf(FrameworkElement window, string name) => ((TextBlock)window.FindName(name)).Text;

        /// <summary>형식이 맞고 이쪽이 보낸 요청만 골라 둔다. 읽지 못한 것은 고를 수 없다.</summary>
        [Fact]
        public void A_pasted_log_is_checked_and_only_good_requests_are_picked() => _wpf.Run(() =>
        {
            var window = Open();
            try
            {
                Assert.True(window.OpenSmd(SampleSmd()));
                var send = window.CreateSendLog(fromViewer: false);
                Assert.Same(send, window.CreateSendLog(fromViewer: false)); // 하나만 둔다.
                Assert.Empty(send.Rows);
                Assert.Contains("형식 확인", TextOf(send, "EmptyText"));

                send.LoadText(MixedLog);
                Assert.Equal(new[] { "S5F1 W", "S5F2", "S5F1 W", "S5F1 W", "S7F19 W", "S2F18" }, send.Rows.Select(r => r.SxFy));
                Assert.Equal(
                    new[] { SecsCheck.Same, SecsCheck.Same, SecsCheck.Different, SecsCheck.Unreadable, SecsCheck.Unknown, SecsCheck.Unknown },
                    send.Rows.Select(r => r.Format));
                Assert.Equal(new[] { true, false, false, false, true, false }, send.Rows.Select(r => r.IsPicked));
                Assert.StartsWith("로그 6건 중 2건 선택 (제외: 상대가 보낸 것 1, 형식 다름 1, 읽지 못함 1, 응답 1)", TextOf(send, "NotesText"));
                Assert.Equal("보내기 (2건)", TextOf(send, "SendButtonText"));
                Assert.False(((Button)send.FindName("SendButton")).IsEnabled); // 연결하지 않았다.
                Assert.Equal("레시피 목록", send.Rows[4].Title);

                // 고른 줄의 다른 점이 본문 위에 나온다.
                ((DataGrid)send.FindName("RowGrid")).SelectedIndex = 2;
                Assert.StartsWith("! ", Box(send, "BodyBox").Text);

                // 읽지 못한 행은 직접 체크해도 전송하지 않는다. SMD 정의와 모양만 다른 행은 직접 체크하면 전송한다.
                Assert.Contains("형식 다른 1건은 체크하면 그대로 전송", TextOf(send, "NotesText"));
                Assert.StartsWith("형식 다름 · 체크하면 그대로 전송", TextOf(send, "EditHint"));
                send.Rows[2].IsPicked = true;
                send.Rows[3].IsPicked = true;
                Assert.True(send.Rows[2].IsPicked);
                Assert.False(send.Rows[3].IsPicked);
                Assert.Equal("보내기 (3건)", TextOf(send, "SendButtonText"));
                Assert.StartsWith("형식 다른 채로 전송", TextOf(send, "EditHint"));
                send.Rows[2].IsPicked = false;

                // 호스트가 남긴 로그면 보낸 쪽이 뒤집힌다.
                ((ComboBox)send.Input.FindName("WriterBox")).SelectedIndex = 1;
                Assert.Equal("상대가 보낸 것", send.Rows[4].LeftOut);
                ((ComboBox)send.Input.FindName("WriterBox")).SelectedIndex = 0;

                // SMD가 바뀌면 다시 확인한다. 사람이 끈 것은 그대로 둔다.
                send.Rows[0].IsPicked = false;
                window.Smd.AddCopy(SmdFromLog.Build(new[] { send.Rows[4].Entry }, EquipmentRole.Equipment, null).File.Messages[0], "S7F19_List");
                send.SmdChanged();
                send.Recheck();
                Assert.Equal(SecsCheck.Same, send.Rows[4].Format);
                Assert.Equal("S7F19_List", send.Rows[4].Title);
                Assert.False(send.Rows[0].IsPicked);
                Assert.True(send.Rows[4].IsPicked);

                // 한글은 A 항목에 담기지 않아 ?로 나간다. 형식이 맞아도 고르지 않고 까닭을 보인다.
                send.LoadText("SEND S5F1 W <L <B 0x81> <U4 1001> <A \"압력\">>");
                Assert.Equal(SecsCheck.Different, send.Rows[0].Format);
                Assert.Equal("다름 1", send.Rows[0].CheckText);
                Assert.False(send.Rows[0].IsPicked);
                Assert.Equal("본문 오류", send.Rows[0].LeftOut);
                Assert.False(send.Rows[0].CanSend);
                Assert.Contains("?로 바뀌어", Box(send, "BodyBox").Text);

                // 하나만 넣어도 응답은 제외한다.
                send.LoadText("S2F18 <A \"2026010112000000\">");
                Assert.False(Assert.Single(send.Rows).IsPicked);
                send.Close();
                Assert.NotSame(send, window.CreateSendLog(fromViewer: false));
            }
            finally
            {
                window.AskOverride = _ => MessageBoxResult.No;
                window.Close();
            }
        });

        /// <summary>SMD 없이도 로그에 적힌 그대로 순서대로 나가고, 줄마다 답이 표시된다. 중지하면 남은 것을 보내지 않는다.</summary>
        [Fact]
        public async Task Messages_of_a_pasted_log_go_out_as_written()
        {
            var port = FreePort();
            SecsWindow window = null!;
            SendLogWindow send = null!;
            _wpf.Run(() =>
            {
                window = Open();
                window.AskOverride = _ => MessageBoxResult.Yes;
                Box(window, "PortBox").Text = port.ToString();
                Box(window, "DeviceIdBox").Text = "3";
                Box(window, "T3Box").Text = "20";
                ((ComboBox)window.FindName("AutoReplyBox")).SelectedIndex = 2;
                send = window.CreateSendLog(fromViewer: false);
                send.LoadText(
                    "10:00:00 SEND S6F11 W <L [3] <U4 1> <U4 100> <L [1] <L [2] <U4 10> <L [2] <A \"LOT001\"> <F4 23.5>>>>>\n" +
                    "10:00:01 SEND S5F1 <L [3] <B 0x81> <U4 7> <A \"HOT\">>\n" +
                    "10:00:02 SEND S5F1 <L [3] <B 0x81> <U4 7>>\n"); // 적힌 개수와 다르다
                Assert.Equal(new[] { "SMD 없음", "SMD 없음", "다름 1" }, send.Rows.Select(r => r.CheckText));
                Assert.Equal(new[] { true, true, false }, send.Rows.Select(r => r.IsPicked));
                Assert.Equal(Visibility.Visible, ((Button)send.FindName("ConnectButton")).Visibility);
                send.Rows[0].Fields[1].Value = "5001";
                Assert.Equal("100", send.Rows[0].Fields[1].Original);
                Press(send, "ConnectButton");
                Assert.True(window.IsStarted);
                Assert.Equal(Visibility.Collapsed, ((Button)send.FindName("ConnectButton")).Visibility);
            });

            var received = new List<SecsMessage>();
            var host = new SecsSession(new SecsSessionSettings { Role = EquipmentRole.Host, Mode = ConnectionMode.Active, Port = port, DeviceId = 3, T3 = 3, T5 = 1 })
            {
                // S1F1에는 답하지 않는다.
                ReplyPicker = request =>
                {
                    lock (received) received.Add(request);
                    return Task.FromResult(request.Stream == 6 ? request.CreateReply(Item.B(0)) : null);
                },
            };
            try
            {
                host.Start();
                await TestSupport.EventuallyAsync(() => On(() => ((Button)send.FindName("SendButton")).IsEnabled), "연결돼도 보내기가 켜지지 않는다", 15000);
                _wpf.Run(() =>
                {
                    send.Rows[0].Fields[1].Value = "-1";
                    Assert.False(((Button)send.FindName("SendButton")).IsEnabled);
                    Assert.True(send.SendPickedAsync().IsCompleted);
                    Assert.Empty(send.History);
                    send.Rows[0].Fields[1].Value = "5001";
                });
                Task run = Task.CompletedTask;
                _wpf.Run(() => run = send.SendPickedAsync());
                await Within(run);
                _wpf.Run(() =>
                {
                    Assert.StartsWith("S6F12 받음", send.Rows[0].ResultText);
                    Assert.Equal("보냄", send.Rows[1].ResultText);
                    Assert.Equal(string.Empty, send.Rows[2].ResultText);
                    Assert.Contains("2건 보내기 끝", TextOf(send, "StateText"));
                    Assert.True(send.Input.IsLocked); // 편집 중에는 원문 보호
                    lock (received) Assert.Equal(5001u, received.Single(m => m.Stream == 6).Root!.Items[1].GetValue<uint>());
                });
                await TestSupport.EventuallyAsync(() => On(() => window.LiveCount) == 3, "보낸 메시지가 메인 창에 보이지 않는다");
                _wpf.Run(() =>
                {
                    var sent = Grid(window, "LiveGrid").Items.Cast<SecsLogRow>().Where(r => r.IsSent).ToArray();
                    Assert.Equal(send.Rows.Take(2).Select(r => r.Entry.Body!.Item), sent.Select(r => r.Entry.Body!.Item));

                    Press(send, "ResetButton");
                    Assert.False(send.Input.IsLocked);
                    // 응답은 실제 대기 요청을 임의로 소모하지 않는다.
                    send.LoadText("S2F18 <A \"2026010112000000\">");
                    run = send.SendPickedAsync();
                });
                await Within(run);
                _wpf.Run(() =>
                {
                    Assert.False(send.Rows[0].CanSend);
                    Assert.Empty(send.Rows[0].ResultText);

                    // 답을 기다리는 중에 중지한다. T3(20초)을 기다리지 않고 다음 것도 보내지 않는다.
                    send.LoadText("SEND S1F1 W\nSEND S5F1 <L <B 1> <U4 9> <A \"NO\">>\n");
                    Assert.True(send.HandleKey(Key.F5, ModifierKeys.None));
                    Assert.True(send.IsSending);
                    Assert.True(send.Input.IsLocked);
                    Assert.False(((Button)send.FindName("SendButton")).IsEnabled);
                });
                await TestSupport.EventuallyAsync(() =>
                {
                    lock (received) return received.Any(m => m.Stream == 1 && m.Function == 1);
                }, "S1F1이 가지 않았다");
                _wpf.Run(() => Press(send, "StopButton"));
                await TestSupport.EventuallyAsync(() => On(() => !send.IsSending), "중지되지 않는다");
                _wpf.Run(() =>
                {
                    Assert.Equal(new[] { "중지", string.Empty }, send.Rows.Select(r => r.ResultText));
                    Assert.Contains("2건 중 1건에서 멈춤", TextOf(send, "StateText"));
                });
            }
            finally
            {
                await Within(host.DisposeAsync().AsTask());
                _wpf.Run(() =>
                {
                    window.StopSession();
                    send.Close();
                    window.Close();
                });
            }

            lock (received) Assert.DoesNotContain(received, m => m.Stream == 5 && m.Root!.ToString()!.Contains("NO"));
        }
    }
}
