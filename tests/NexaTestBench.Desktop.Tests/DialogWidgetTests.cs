using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>주 창에서 따로 뜨는 창들. 화면에 띄우지 않고 배치해 본다.</summary>
    public sealed class DialogWidgetTests
    {
        private const string StartText="대상 127.0.0.1:57930 (이 PC)\n시험 방식 클라이언트 상대\n시나리오 H01 정상 반송, 12단계\n켜는 신호 StartRequest, SendAble";

        [Fact]
        public void Notice_copy_all_and_selected_text_use_window_commands_and_context_menu()=>PreviewTests.OnSta(()=>
        {
            var copied=new List<string>();
            BenchDialogs.Tell(null,"알람","12:00:01 NG\nPLC 주소 오류",VisualTone.Danger,show:notice=>
            {
                notice.Detail.Select(0,8);
                Assert.True(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null,notice));
                System.Windows.Input.ApplicationCommands.Copy.Execute(null,notice);
                Assert.Equal("12:00:01",Assert.Single(copied));
                notice.CopyAllButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal("알람"+Environment.NewLine+"12:00:01 NG\nPLC 주소 오류",copied.Last());
                var menu=Assert.IsType<ContextMenu>(notice.Detail.ContextMenu);
                notice.Detail.Select(0,8);
                var copy=menu.Items.OfType<MenuItem>().First();
                copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.Equal("12:00:01",copied.Last());notice.Close();
            }
            ,copy:copied.Add);
        });
        [Fact]
        public void Connection_log_copies_selected_rows_or_all_visible_rows_with_exact_timestamp()=>PreviewTests.OnSta(()=>
        {
            var copied=new List<string>();var page=new LinkPage{WriteClipboard=copied.Add};
            var table=Assert.IsType<DataGrid>(page.FindName("LogList"));
            var at=new DateTime(2026,12,31,12,0,0,DateTimeKind.Utc);
            var entries=new[]{
                new NexaTestBench.Links.LinkLogEntry(at,"demo","PLC","NG: 주소 오류"),
                new NexaTestBench.Links.LinkLogEntry(at.AddSeconds(1),"demo","SECS","S6F11"),
                new NexaTestBench.Links.LinkLogEntry(at.AddSeconds(2),"demo","PLC","연결 실패")
            };
            table.ItemsSource=entries;table.SelectedItems.Add(entries[0]);table.SelectedItems.Add(entries[2]);
            Assert.True(System.Windows.Input.ApplicationCommands.Copy.CanExecute(null,table));
            System.Windows.Input.ApplicationCommands.Copy.Execute(null,table);
            Assert.Contains(at.ToString("O"),Assert.Single(copied));Assert.Contains("연결 실패",copied[0]);Assert.DoesNotContain("S6F11",copied[0]);
            var all=table.ContextMenu.Items.OfType<MenuItem>().Last();all.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Assert.Contains("S6F11",copied.Last());Assert.Contains(at.AddSeconds(2).ToString("O"),copied.Last());
        });
        public static TheoryData<string,int,int> Windows=>new()
        {
            {"confirm",620,300},{"start",620,560},{"batchstart",620,520},{"prompt",380,170},{"repeat",340,190},{"profile",1040,760},{"profile-narrow",760,510},{"profile-기본",1040,760},{"profile-시험 방식",1040,760},{"profile-연결",1040,760},{"profile-메시지",1040,760},{"profile-시나리오",1040,760},{"rehearsal",1080,680},{"rehearsal-narrow",680,420},
            {"compare",1000,680},{"compare-empty",700,420},{"replay",1080,640},{"import",830,720},{"evidence",1160,780},{"flow",1020,740},{"link",420,620},{"link-short",420,440},{"session",900,520},{"session-narrow",640,360},{"help",520,660},{"helpng",520,700},{"batch",760,480},{"batch-narrow",520,320},{"notice",480,300},{"group",420,250},
        };

        [Theory]
        [MemberData(nameof(Windows))]
        public void Every_button_is_a_widget_and_icon_buttons_say_what_they_do(string name,int width,int height)=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Create(name,folder.Path);
            try
            {
                var root=Assert.IsAssignableFrom<FrameworkElement>(window.Content);
                foreach(bool dark in new[]{false,true})
                {
                    BenchTheme.Apply(window,dark);
                    EmulatorShellTests.Arrange(root,width,height);
                    window.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
                    EmulatorShellTests.Arrange(root,width,height);
                    // 표와 콤보상자가 자기 모양 안에 두는 버튼은 뺀다.
                    var buttons=OnScreen(root).OfType<Button>().Where(b=>b.TemplatedParent is null).ToArray();
                    Assert.NotEmpty(buttons);
                    // 시간의 단위는 어디서나 "초"로 적는다.
                    Assert.DoesNotContain(OnScreen(root).OfType<TextBlock>().Select(text=>text.Text),text=>Regex.IsMatch(text??"",@"\d ?s\b|\(s\)"));
                    Assert.All(buttons,b=>
                    {
                        var widget=Assert.IsType<ButtonWidget>(b);
                        if(widget.Content is null or "")
                        {
                            Assert.NotNull(widget.Icon);
                            Assert.False(string.IsNullOrWhiteSpace(widget.ToolTip as string)||string.IsNullOrWhiteSpace(AutomationProperties.GetName(widget)));
                        }
                        var right=widget.TranslatePoint(new Point(widget.ActualWidth,widget.ActualHeight),root);
                        // 스크롤하는 자리 안의 버튼은 아래에 있어도 된다.
                        Assert.True(widget.ActualWidth==0||right.X<=width+1&&(right.Y<=height+1||Scrolls(widget)),$"{widget.Content??widget.ToolTip}: {right} / {width}x{height}");
                    });
                    Capture(window,root,$"{name}-{(dark?"dark":"light")}",width,height);
                }
            }
            finally{window.Close();}
        });

        [Fact]
        public void Confirmation_needs_the_check_and_enter_cancels()=>PreviewTests.OnSta(()=>
        {
            var dialog=new ConfirmDialog("시험 시작 확인",StartText);
            Assert.False(dialog.AcceptButton.IsEnabled);
            Assert.True(dialog.CancelButton.IsDefault&&dialog.CancelButton.IsCancel);
            Assert.False(dialog.AcceptButton.IsDefault);
            dialog.ReadCheck.IsChecked=true;Assert.True(dialog.AcceptButton.IsEnabled);
            dialog.ReadCheck.IsChecked=false;Assert.False(dialog.AcceptButton.IsEnabled);
            dialog.Close();
        });

        [Fact]
        public void Link_settings_write_only_what_was_typed()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var bench=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder.Path,post:action=>action());
            Assert.True(bench.Open(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.json")));
            var row=bench.Links.First(one=>one.CanEdit);string host=row.Item.Setup.Host;string[] options=row.Item.Setup.Options.Select(option=>option.Value).ToArray();
            var window=new LinkSettingsDialog(bench,row);EmulatorShellTests.Arrange((FrameworkElement)window.Content,420,620);
            TextBox Named(string name)=>OnScreen((FrameworkElement)window.Content).OfType<TextBox>().Single(box=>AutomationProperties.GetName(box)==name);
            Assert.Equal(host,Named("주소").Text);
            Named("포트").Text="15999";
            // 저장을 누르기 전에는 연결에 쓰지 않는다.
            Assert.NotEqual("15999",row.Item.Setup.Port);
            Assert.True(window.Apply());
            Assert.Equal("15999",row.Item.Setup.Port);Assert.Equal(host,row.Item.Setup.Host);Assert.Equal(options,row.Item.Setup.Options.Select(option=>option.Value));
            window.Close();
        });

        [Fact]
        public void Record_compare_puts_what_changed_in_a_table_with_badges()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Assert.IsType<SessionCompareWindow>(Create("session",folder.Path));
            EmulatorShellTests.Arrange((FrameworkElement)window.Content,900,520);
            var rows=window.Table.Items.Cast<SessionChangeRow>().ToArray();
            Assert.Equal(new[] { "고쳐짐","새로 시험" },rows.Select(row=>row.KindText));
            Assert.Equal(("NG",NexaFramework.Design.VisualTone.Danger,"OK",NexaFramework.Design.VisualTone.Success),(rows[0].BeforeText,rows[0].BeforeTone,rows[0].NowText,rows[0].NowTone));
            // 시험하지 않은 앞 기록은 통과로도 NG로도 보이지 않는다.
            Assert.Equal(NexaFramework.Design.VisualTone.Neutral,rows[1].BeforeTone);
            Assert.Equal(6,OnScreen(window.Table).OfType<StatusBadgeWidget>().Count());
            Assert.Contains("설비 번호가 다릅니다",window.Differences);
            window.Close();
        });

        [Fact]
        public void Record_compare_is_saved_as_a_report_and_as_csv_that_excel_can_read()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Assert.IsType<SessionCompareWindow>(Create("session",folder.Path));
            string? asked=null;bool cancel=true;
            BenchDialogs.PickSave=name=>{asked=name;return cancel?null:Path.Combine(folder.Path,name);};
            try
            {
                void Press(ButtonWidget button)=>button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Press(window.CsvButton);Assert.EndsWith(".csv",asked);Assert.Contains("-비교-",asked);Assert.Equal("",window.Saved.Text);Assert.False(File.Exists(Path.Combine(folder.Path,asked!)));
                cancel=false;Press(window.CsvButton);
                string csv=Path.Combine(folder.Path,asked!);Assert.Equal($"저장 완료: {asked}",window.Saved.Text);
                Assert.Equal(new byte[] { 0xEF,0xBB,0xBF },File.ReadAllBytes(csv).Take(3));Assert.StartsWith("\"변화\",\"시나리오\"",File.ReadAllText(csv));Assert.Contains("고쳐짐",File.ReadAllText(csv));
                Press(window.ReportButton);
                string html=File.ReadAllText(Path.Combine(folder.Path,asked!));Assert.EndsWith(".html",asked);
                Assert.Contains("<h1>시험 기록 비교</h1>",html);Assert.Contains("설비 번호가 다릅니다",html);Assert.Contains("고쳐짐",html);
            }
            finally{BenchDialogs.PickSave=null;}
            window.Close();
        });

        [Fact]
        public void Batch_table_keeps_skip_stop_and_not_tried_apart()=>PreviewTests.OnSta(()=>
        {
            var window=new BatchSummaryWindow(Batch,id=>id=="A4"?null:$"시나리오 {id}");
            var rows=window.Table.Items.Cast<BatchRow>().ToArray();
            Assert.Equal(new[] { "A1 시나리오 A1","A2 시나리오 A2","A3 시나리오 A3","A4" },rows.Select(row=>row.Scenario));
            Assert.Equal(new[] { "정상 완료","SKIP","중단","미시도" },rows.Select(row=>row.Result));
            // 초록은 정상 완료에만 쓴다. SKIP은 통과가 아니다.
            Assert.Equal(new[] { VisualTone.Success,VisualTone.Warning,VisualTone.Danger,VisualTone.Neutral },rows.Select(row=>row.Tone));
            Assert.Equal("판정 NG에서 중단",rows[2].Note);
            window.Close();
        });

        [Fact]
        public void Error_notice_falls_back_to_the_plain_box_and_never_gets_lost()=>PreviewTests.OnSta(()=>
        {
            string? shown=null,plain=null;
            BenchDialogs.Notice(null,"예상하지 못한 오류",ErrorText,VisualTone.Danger,window=>{shown=window.Detail.Text;window.Close();},text=>plain=text);
            Assert.Equal(ErrorText,shown);Assert.Null(plain);
            BenchDialogs.Notice(null,"예상하지 못한 오류",ErrorText,VisualTone.Danger,_=>throw new InvalidOperationException("창을 띄우지 못함"),text=>plain=text);
            Assert.Equal(ErrorText,plain);
        });

        [Fact]
        public void Group_name_that_cannot_be_used_stays_in_the_window_with_the_reason()=>PreviewTests.OnSta(()=>
        {
            var window=new GroupDialog("H01",null,new[] { "투입" });
            Assert.False(window.WholeGroup.IsEnabled);
            window.Input.Text=new string('가',GroupDialog.Longest+1);Assert.False(window.Accept());Assert.Equal("128자 이하 필요",window.Field.ErrorText);
            // 칸이 화면에 그려지면서 같은 글을 다시 알려도 사유는 남고, 글을 고치면 사라진다.
            EmulatorShellTests.Arrange((FrameworkElement)window.Content,420,250);Assert.True(window.Field.HasError);
            window.Input.Text="배출";Assert.False(window.Field.HasError);
            window.Input.Text="투입\t";Assert.False(window.Accept());
            window.Input.Text="배출";Assert.True(window.Accept());
            window.Input.Text="";Assert.True(window.Accept());
            window.Close();
        });

        [Fact]
        public void Prompt_shows_why_a_text_is_refused()=>PreviewTests.OnSta(()=>
        {
            var prompt=new TextPrompt("필드 추가","필드 이름","",text=>text.Length==0?"필드 이름 필요":text=="id"?"이미 있는 필드":null);
            Assert.False(prompt.Accept());Assert.Equal("필드 이름 필요",prompt.Field.ErrorText);
            prompt.Input.Text="id";Assert.False(prompt.Field.HasError);
            Assert.False(prompt.Accept());Assert.Equal("이미 있는 필드",prompt.Field.ErrorText);
            prompt.Input.Text=" note ";Assert.True(prompt.Accept());
            prompt.Close();
        });

        [Fact]
        public void A_window_takes_the_theme_and_the_title_bar_of_its_owner()=>PreviewTests.OnSta(()=>
        {
            var owner=new Window();BenchTheme.Apply(owner,true);
            var ownerHandle=new WindowInteropHelper(owner).EnsureHandle();
            var window=new TextPrompt("ID 변경","새 ID","a",_=>null);
            Assert.False(BenchTheme.IsDark(window));
            window.Owner=owner;
            // 창을 화면에 띄우지 않고 손잡이만 만든다.
            var handle=new WindowInteropHelper(window).EnsureHandle();
            Assert.True(BenchTheme.IsDark(window));
            foreach(var one in new[]{ownerHandle,handle})
            {
                Assert.Equal(0,DwmGetWindowAttribute(one,20,out int dark,sizeof(int)));
                Assert.Equal(1,dark);
            }
            window.Close();owner.Close();
        });

        [Fact]
        public void Compare_shows_verdicts_in_korean_with_a_tone_and_filters_them()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Assert.IsType<TraceCompareWindow>(Create("compare",folder.Path));
            var root=(FrameworkElement)window.Content;EmulatorShellTests.Arrange(root,1000,680);
            var rows=window.Table.Items.Cast<CompareRow>().ToArray();
            Assert.Contains(rows,row=>row.VerdictText=="NG"&&row.Tone==NexaFramework.Design.VisualTone.Danger);
            var badges=OnScreen(window.Table).OfType<StatusBadgeWidget>().Select(badge=>badge.Text).ToArray();
            Assert.Contains(OnScreen(root).OfType<TextBlock>(),text=>text.Text.Contains("가상 상위 TC(HSMS). 두 로그에 기록 없음"));
            Assert.Contains("NG",badges);Assert.DoesNotContain(badges,text=>text.Contains("Different"));

            // 나온 판정만 건수와 함께 고를 수 있다.
            string[] choices=window.ShownVerdict.Items.Cast<object>().Select(choice=>choice.ToString()!).Cast<string>().ToArray();
            Assert.Equal($"모두 {rows.Length}건",choices[0]);
            int wrong=rows.Count(row=>row.VerdictText=="NG");Assert.Equal($"NG {wrong}건",choices[1]);
            window.ShownVerdict.SelectedIndex=1;Assert.Equal(wrong,window.Table.Items.Count);
            window.ShownVerdict.SelectedIndex=0;Assert.Equal(rows.Length,window.Table.Items.Count);

            // 파일이 아닌 것을 놓으면 고른 로그가 그대로다.
            var before=window.Before.Value.Places;
            Assert.False(window.Before.TakeDrop(new DataObject(DataFormats.Text,"글자")));Assert.Equal(before,window.Before.Value.Places);
            window.Close();
        });

        [Fact]
        public void Timeline_tells_what_a_bar_is_and_a_click_goes_to_its_row()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Assert.IsType<UnifiedEvidenceWindow>(Create("evidence",folder.Path));
            var root=(FrameworkElement)window.Content;EmulatorShellTests.Arrange(root,1160,780);
            var line=window.Timeline;var rows=line.Rows;Assert.Equal(2,rows.Count);
            // 첫 기록은 SECS 줄의 왼쪽 끝, 1초 뒤의 신호는 PLC 줄의 오른쪽 끝에 있다.
            var secs=new Point(72,68);var plc=new Point(70+line.ActualWidth-95,34);
            Assert.Contains("S2F41",line.TextAt(secs));Assert.Contains("StartRequest",line.TextAt(plc));Assert.Contains("+1초",line.TextAt(plc));
            Assert.Null(line.TextAt(new Point(400,34)));Assert.Null(line.TextAt(new Point(72,140)));

            Assert.Equal("관측 기록 없음",TableAppearance.GetEmptyText(window.TrafficGrid));
            line.Pick(plc);
            Assert.Equal("StartRequest",Assert.IsType<EvidenceTraffic>(window.TrafficGrid.SelectedItem).Name);
            Assert.Same(window.TrafficGrid.SelectedItem,line.Selected);Assert.Contains("StartRequest",window.RawText);
            // 표에서 고르면 타임라인의 표시도 따라간다.
            window.TrafficGrid.SelectedItem=rows.Single(row=>row.Protocol=="SECS");
            Assert.Equal("SECS",line.Selected!.Protocol);

            // 겹친 막대는 누를 때마다 다음 기록으로 넘어간다.
            var again=rows.Single(row=>row.Protocol=="PLC") with { Line=99,Value="OFF" };
            line.Rows=rows.Append(again).ToArray();line.InvalidateVisual();EmulatorShellTests.Arrange(root,1160,780);line.UpdateLayout();
            Assert.Equal(2,line.RowsAt(plc).Count);Assert.Contains("1건 더 있음",line.TextAt(plc));
            line.Pick(plc);Assert.NotEqual(99,line.Selected!.Line);line.Pick(plc);Assert.Equal(99,line.Selected!.Line);
            Assert.Contains("밖의 기록",window.RawText);
            window.Close();
        });

        [Fact]
        public void Evidence_times_show_seconds_and_milliseconds()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Assert.IsType<UnifiedEvidenceWindow>(Create("evidence",folder.Path));
            var root=(FrameworkElement)window.Content;EmulatorShellTests.Arrange(root,1160,780);
            var texts=OnScreen(window.TrafficGrid).OfType<TextBlock>().Select(text=>text.Text).ToArray();
            Assert.Contains("2026-01-01 00:00:01.000 +00:00",texts);
            Assert.Contains("2026-01-01 00:00:02.000 +00:00",texts);
            window.Close();
        });

        [Fact]
        public void Profile_editor_marks_a_wrong_json_field_in_place_and_stops_saving()=>PreviewTests.OnSta(()=>
        {
            using var folder=new Folder();
            var window=Create("profile",folder.Path);
            var root=(FrameworkElement)window.Content;EmulatorShellTests.Arrange(root,1040,760);
            ButtonWidget Named(string name)=>OnScreen(root).OfType<ButtonWidget>().Single(b=>Equals(b.Content,name)||AutomationProperties.GetName(b)==name);
            var field=OnScreen(root).OfType<FormFieldWidget>().First(one=>one.Hint=="JSON");
            var input=Assert.IsType<TextBox>(field.Content);
            string before=input.Text;
            Assert.True(Named("저장").IsEnabled);
            input.Text=before+"{";Assert.Equal("JSON 형식 오류",field.ErrorText);Assert.False(Named("저장").IsEnabled);
            input.Text=before;Assert.False(field.HasError);Assert.True(Named("저장").IsEnabled);

            // '기본'에는 더하거나 지울 항목이 없다.
            var kind=OnScreen(root).OfType<ComboBox>().First(box=>box.Items.Contains("시나리오"));
            kind.SelectedItem="기본";EmulatorShellTests.Arrange(root,1040,760);
            Assert.False(Named("추가").IsEnabled);
            kind.SelectedItem="시나리오 단계";EmulatorShellTests.Arrange(root,1040,760);
            Assert.True(Named("추가").IsEnabled);Assert.False(Named("ID 변경").IsEnabled);
            window.Close();
        });

        internal static Window Create(string name,string folder)
        {
            string bundled=Path.Combine(AppContext.BaseDirectory,"profiles");
            var demo=ProfileFile.Open(Path.Combine(bundled,"client-plc-tc-demo.json")).Profile!;
            var plan=new ScenarioPlan(demo,demo.Modes[0],demo.Scenarios[0]);
            switch(name.Split('-')[0])
            {
                case "link":
                    var bench=new BenchViewModel(bundled,Path.Combine(folder,"bench"),post:action=>action());
                    Assert.True(bench.Open(Path.Combine(bundled,"client-plc-tc-demo.json")));
                    return new LinkSettingsDialog(bench,bench.Links.First(row=>row.CanEdit));
                case "session":
                    RunSession[] sessions=Sessions(folder);
                    return new SessionCompareWindow(sessions.Skip(1),other=>SessionComparison.Of(sessions[0],other));
                case "group":
                    var group=new GroupDialog("H01","투입",new[] { "투입","배출" });group.Input.Text=new string('가',GroupDialog.Longest+1);group.Accept();return group;
                case "help":return new HelpWindow(HelpTopic.Workflow);
                case "helpng":return new HelpWindow(HelpTopic.Results,TroubleHelp.Of("늦게 옴"));
                case "batch" or "batch-narrow":return new BatchSummaryWindow(Batch,id=>id=="A4"?null:$"시나리오 {id}");
                case "notice":return new NoticeWindow("예상하지 못한 오류",ErrorText,VisualTone.Danger);
                case "confirm":return new ConfirmDialog("시험 시작 확인",StartText);
                case "start":return new ConfirmDialog(new StartQuestion("설비가 실제로 움직일 수 있습니다.","H01 정상 반송","설비가 실제로 움직일 수 있습니다.",
                    new Desktop.StartGroup[] {new("연결 대상",new Desktop.StartItem[]{new("설비 신호","127.0.0.1:15000","이 PC"),new("설비 명령","192.0.2.20:7000","다른 PC",VisualTone.Warning)}),
                     new("보내는 순서",new Desktop.StartItem[]{new("StartRequest","반송 시작 요청","ON",VisualTone.Success),new("STAT","상태 요청 id=1 · mode=AUTO","메시지",VisualTone.Info),new("StartRequest","반송 시작 요청","OFF")}),
                     new("시험 전 준비",new Desktop.StartItem[] { new("캐리어를 투입구에 올려 두기") })},
                    new[]{"시험을 중지해도 이미 보낸 명령이나 신호를 되돌리지 못하며 설비가 물리적으로 멈추지 않습니다.","설비 주변 안전 및 시험 대상을 확인했다면 진행하세요."}));
                case "batchstart":return new ConfirmDialog(new StartQuestion("배치 실행 확인","my-cim / vendor · 그룹 전체: 투입",null,
                    new Desktop.StartGroup[]{new("실행 2개",new Desktop.StartItem[]{new("H01","정상 반송"),new("H03","연속 반송")}),new("SKIP 1개",new Desktop.StartItem[]{new("H02","비상 정지")})},
                    new[] { "실패, 중지, 미확인, 남은 신호, 기록 저장 실패 중 하나라도 나오면 즉시 종료합니다.","SKIP한 시나리오는 실행하거나 판정하지 않습니다. SKIP은 통과가 아닙니다." }));
                case "prompt":
                    var prompt=new TextPrompt("필드 추가","필드 이름","id",_=>"이미 있는 필드");prompt.Accept();return prompt;
                case "repeat":return new RepeatDialog(false);
                case "profile":
                    string source=Path.Combine(folder,"demo.json");File.WriteAllText(source,demo.Written);
                    var editor=new ProfileEditorWindow(new ProfileEditWorkspace(source,demo.Written,bundled,Path.Combine(folder,"drafts")));
                    OnScreenLater(editor).OfType<ComboBox>().First(box=>box.Items.Contains("시나리오")).SelectedItem=
                        name.Split('-') is { Length:2 } parts && parts[1]!="narrow"?parts[1]:"시나리오 단계";
                    return editor;
                case "rehearsal":
                    var rehearsal=new PlanRehearsalWindow(plan);rehearsal.Rehearsal.Step();rehearsal.Rehearsal.Step();
                    rehearsal.Rehearsal.ToggleBreakpoint(rehearsal.Rehearsal.Rows[3].Index);rehearsal.AdvancePlayback();return rehearsal;
                case "compare":
                    if(name=="compare-empty")return new TraceCompareWindow(demo,demo.Modes[0]);
                    return Compared(demo,folder);
                case "replay":return new ReplayWindow(demo,demo.Modes[0]);
                case "import":
                    var import=new NativeWorkflowImportWindow(_=>new NativeImportPreview("{draft}","단계 12개 변환. 지원하지 않는 노드 없음",true));
                    import.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return import;
                case "evidence":return Evidence(plan,folder);
                case "flow":
                    var flow=new BoundedFlowDraftWindow(BoundedFlowDraftWindowTests.Source,"yes","case");
                    flow.AddRepeatButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));flow.PreviewButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));return flow;
                default:throw new ArgumentException(name);
            }
        }

        private const string ErrorText="예상하지 못한 오류가 났습니다.\n\n설비에 켜 둔 신호가 있습니다: 투입 요청\n시나리오 화면에서 끄거나, 설비에서 직접 확인하고 끄세요.\n\n오류 내용: C:\\NexaTestBench\\errors\\error-20260101-120000-000.txt";
        /// <summary>정상 완료, SKIP, 중단, 미시도가 하나씩 있는 배치.</summary>
        private static readonly ScenarioBatchSummary Batch=new("demo / manual · 그룹 전체: 투입",new[]{"A1","A2","A3","A4"},new[] { "A2" },new[]{"A1","A3"},new[] { "A1" },"판정 NG에서 중단","A3");

        /// <summary>NG가 OK로 바뀐 시나리오와 새로 시험한 시나리오가 있는 기록 두 개.</summary>
        private static RunSession[] Sessions(string folder)
        {
            string path=Path.Combine(folder,"grouped.json");File.WriteAllText(path,WorkflowGroupTests.Grouped);
            var profile=ProfileFile.Open(path).Profile!;var mode=profile.Modes[0];
            var noon=new DateTimeOffset(2026,1,1,12,0,0,TimeSpan.Zero);
            RunRecord Run(int scenario,StepResult result,DateTimeOffset at)
            {
                var run=new RunRecord(new ScenarioPlan(profile,mode,profile.Scenarios[scenario]),at,Array.Empty<string>());
                run.Add(new StepRecord(0,result,1));run.Close(Array.Empty<string>(),Array.Empty<string>());return run;
            }
            var book=new RunBook();
            var before=book.Add(Run(0,StepResult.Fail,noon));
            var now=book.Start(profile,mode,noon.AddHours(1));now.Equipment="IDX-FIELD-02";
            book.Add(Run(0,StepResult.Pass,noon.AddHours(1)));book.Add(Run(2,StepResult.Pass,noon.AddHours(1)));
            return new[]{now,before};
        }

        /// <summary>시험 로그에 빠진 신호와 없던 신호가 있는 비교.</summary>
        private static TraceCompareWindow Compared(Profile demo,string folder)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            string Log(string name,params (int Second,string Signal,bool On)[] signals)
            {
                string path=Path.Combine(folder,name);
                File.WriteAllLines(path,new[] { $"{{\"kind\":\"record\",\"schema\":\"nexa-wire/0.1\",\"profile\":\"{demo.Id}\",\"mode\":\"{demo.Modes[0].Id}\",\"scenario\":\"{demo.Scenarios[0].Id}\"}}", "{\"kind\":\"begin\",\"at\":\"2026-01-01T00:00:00Z\"}" }.Concat(signals.Select(one=>$"{{\"kind\":\"signal\",\"at\":\"2026-01-01T00:00:{one.Second:00}Z\",\"link\":\"plc\",\"signal\":\"{one.Signal}\",\"on\":{(one.On?"true":"false")}}}")).ToArray());
                return path;
            }
            var window=new TraceCompareWindow(demo,demo.Modes[0]);
            window.Before.SetPaths(new[] { Log("before.jsonl",(1,"StartRequest",true),(2,"Ready",true),(3,"Done",true),(9,"StartRequest",false)) });
            Assert.True(window.After.TakeDrop(new DataObject(DataFormats.FileDrop,new[]{Log("after.jsonl",(1,"StartRequest",true),(3,"Done",true),(8,"StartRequest",false),(9,"Ready",true))})));
            window.CompareButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var until=DateTime.UtcNow.AddSeconds(20);
            while(window.CompareButton.IsLoading&&DateTime.UtcNow<until)window.Dispatcher.Invoke(()=>Thread.Sleep(5),DispatcherPriority.Background);
            Assert.False(window.CompareButton.IsLoading);
            return window;
        }

        private static UnifiedEvidenceWindow Evidence(ScenarioPlan plan,string folder)
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var run=new RunRecord(plan,DateTimeOffset.UtcNow,Array.Empty<string>());
            foreach(int index in plan.Visible.Take(3))run.Add(new StepRecord(index,StepResult.Pass,1.25));
            string wire=Path.Combine(folder,"wire.jsonl");
            File.WriteAllLines(wire,new[] {
                $"{{\"kind\":\"record\",\"schema\":\"nexa-wire/0.1\",\"profile\":\"{plan.Profile.Id}\",\"mode\":\"{plan.Mode.Id}\",\"scenario\":\"{plan.Scenario.Id}\"}}",
                "{\"kind\":\"begin\",\"at\":\"2026-01-01T00:00:00Z\"}",
                "{\"kind\":\"signal\",\"at\":\"2026-01-01T00:00:02Z\",\"link\":\"plc\",\"signal\":\"StartRequest\",\"on\":true}",
                "{\"kind\":\"secs\",\"at\":\"2026-01-01T00:00:01Z\",\"link\":\"tc\",\"sent\":true,\"code\":\"S2F41\",\"wait\":true,\"number\":7,\"body\":\"\"}"});
            var window=new UnifiedEvidenceWindow(run,wire);
            OnScreenLater(window).OfType<TabControl>().Single().SelectedIndex=1;
            Assert.Equal("통신 기록 읽기를 누르면 표시",TableAppearance.GetEmptyText(window.TrafficGrid));
            window.ReadButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.ReadButton.IsLoading);
            var until=DateTime.UtcNow.AddSeconds(20);
            while(window.ReadButton.IsLoading&&DateTime.UtcNow<until)
                window.Dispatcher.Invoke(()=>Thread.Sleep(5),DispatcherPriority.Background);
            Assert.False(window.ReadButton.IsLoading);Assert.True(window.ReadButton.IsEnabled);
            window.TrafficGrid.SelectedIndex=0;
            return window;
        }

        private static bool Scrolls(DependencyObject? part)
        {
            for(;part is not null;part=VisualTreeHelper.GetParent(part))if(part is ScrollViewer)return true;
            return false;
        }

        /// <summary>아직 배치하지 않은 창의 조각들.</summary>
        private static IEnumerable<DependencyObject> OnScreenLater(DependencyObject root)=>
            LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>().SelectMany(child=>OnScreenLater(child).Prepend(child));

        private static IEnumerable<DependencyObject> OnScreen(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);yield return child;
                foreach(var below in OnScreen(child))yield return below;
            }
        }

        private static void Capture(Window window,FrameworkElement root,string name,int width,int height)
        {
            if(Environment.GetEnvironmentVariable("NEXA_EMULATOR_SHELL_CAPTURE") is not {Length:>0} folder)return;
            Directory.CreateDirectory(folder);
            var back=new DrawingVisual();
            using(var drawing=back.RenderOpen())drawing.DrawRectangle(window.Background,null,new Rect(0,0,width,height));
            var picture=new RenderTargetBitmap(width*3/2,height*3/2,144,144,PixelFormats.Pbgra32);picture.Render(back);picture.Render(root);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(picture));
            using var file=File.Create(System.IO.Path.Combine(folder,$"dialog-{name}.png"));encoder.Save(file);
        }

        private sealed class Folder:IDisposable
        {
            public string Path{get;}=TestBcl.TempFolder("wpf-dialog-").FullName;
            public void Dispose()=>Directory.Delete(Path,true);
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr window,int attribute,out int value,int size);
    }
}
