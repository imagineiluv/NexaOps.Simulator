using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using static NexaTestBench.Desktop.ProcessMap;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        internal string MonitorFolder=>Path.Combine(_dataFolder,"process-monitor");
        internal IEnumerable<LinkLogEntry> MonitorLog(Profile profile)=>_desk.LogOf(profile).Take(500);
        internal LinkItem[] MonitorLinks(ScenarioPlan plan)=>RunLinks(plan);
        internal ScenarioPlan? MonitorPlan=>_run?.Plan??Plan;
    }

    public sealed class ProcessMonitorWindow : Window
    {
        readonly BenchViewModel model;
        readonly ProcessMap map=new();
        readonly Grid stage=new();
        readonly Button view;
        RealityLineScene? scene;
        bool show3D=true;
        void DisplayScene()
        {
            bool visible=show3D && sample!=null && !map.Editing;
            view.IsEnabled=sample!=null && !map.Editing;
            view.Content=visible?"2D 배치도":"3D 공정";
            stage.Children[0].Visibility=visible?Visibility.Collapsed:Visibility.Visible;
            if(visible && scene==null)
            {
                scene=new RealityLineScene();
                scene.DeviceSelected+=id=>{selected=id;Inspect();};
                stage.Children.Add(scene);
                foreach(var item in line.Events)scene.Observe(item,false);
            }
            if(scene==null)return;
            scene.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            if(visible){scene.SelectDevice(selected);scene.ResetView();scene.Zoom(zoom.Value);}
        }
        readonly RealityLineState line=new();
        readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromMilliseconds(350)};
        readonly ComboBox repeat=new(){Width=74,ItemsSource=new[]{"1회","3회","5회","10회"},SelectedIndex=0};
        readonly ComboBox source=new(){Width=170}, test=new(){Width=142}, filter=new(){Width=108};
        readonly TextBox second=new(){Width=112,MaxLength=128}, trigger=new(){Width=142,MaxLength=256}, search=new(){Width=175};
        readonly TextBox log=new(){IsReadOnly=true,FontFamily=new FontFamily("Consolas"),FontSize=12,AcceptsReturn=true,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
        readonly TextBlock state=Text(16),counts=Text(18),link=Text(13),detail=Text(13),hint=Text(12),title=Text(17);
        readonly ProgressBar progress=new(){Height=5,Minimum=0,Maximum=1};
        readonly Slider zoom=new(){Minimum=0.5,Maximum=1.75,Value=1,Width=100,VerticalAlignment=VerticalAlignment.Center};
        readonly WrapPanel inputs=new(),editing=new();
        readonly StackPanel prints=new();
        readonly List<string> entries=new();
        readonly Dictionary<string,TextBlock> verdicts=new();
        readonly Dictionary<string,string> attributes=new();
        readonly Button start,stop,edit;
        CancellationTokenSource? running;
        ScenarioPlan? current;
        Profile? sample;
        bool dark;
        string selected="",layoutFile="",lastLog="";
        static TextBlock Text(double size)=>new(){FontSize=size,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5)};
        static TextBlock Caption(string label)
        {
            var t=Text(12);t.Text=label;t.SetResourceReference(TextBlock.ForegroundProperty,"Nx.TextMuted");return t;
        }
        static Border Card(UIElement child)
        {
            var card=new Border {Child=child,CornerRadius=new CornerRadius(9),Padding=new Thickness(10),Margin=new Thickness(4),BorderThickness=new Thickness(1)};
            card.SetResourceReference(Border.BackgroundProperty,"Nx.Surface");card.SetResourceReference(Border.BorderBrushProperty,"Nx.Border");return card;
        }
        public void SetDark(bool value) {dark=value;BenchTheme.Apply(this,value);}
        public ProcessMonitorWindow(BenchViewModel model,bool dark=false)
        {
            this.model=model;Title="NexaTestBench   /   공정 모니터";Width=1280;Height=890;MinWidth=740;MinHeight=540;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            SetDark(dark);SetResourceReference(BackgroundProperty,"Nx.Window");
            var root=new DockPanel {Margin=new Thickness(12)};
            Content=root;
            void Top(FrameworkElement item){DockPanel.SetDock(item,Dock.Top);root.Children.Add(item);}
            Button Command(Panel panel,string label,Action action)
            {
                var button=new Button{Content=label,Margin=new Thickness(3),Padding=new Thickness(10,5,10,5)};
                button.Click+=(_,__)=>{try{action();}catch(Exception ex){hint.Text=ex.Message;}};
                panel.Children.Add(button);return button;
            }
            var bar=new WrapPanel();
            var heading=Text(20);heading.Text="공정 모니터";heading.FontWeight=FontWeights.Bold;bar.Children.Add(heading);
            bar.Children.Add(source);bar.Children.Add(test);
            start=Command(bar,"▶  시작   F5",()=>Run());
            stop=Command(bar,"■  중지",()=>running?.Cancel());stop.IsEnabled=false;
            view=Command(bar,"2D 배치도",()=>{show3D=!show3D;DisplayScene();});
            edit=Command(bar,"배치 편집",Toggle);
            Command(bar,"새로고침",Reload);
            Command(bar,"◐  테마",()=>SetDark(!this.dark));
            Command(bar,"이력",History);
            bar.Children.Add(Caption("확대"));bar.Children.Add(zoom);
            Top(bar);
            var metrics=new System.Windows.Controls.Primitives.UniformGrid {Columns=3};
            foreach(var t in new[]{state,counts,link}){t.FontWeight=FontWeights.SemiBold;metrics.Children.Add(Card(t));}
            Top(metrics);Top(progress);
            inputs.Children.Add(Caption("두 번째 제품"));inputs.Children.Add(second);
            inputs.Children.Add(Caption("판독 트리거"));inputs.Children.Add(trigger);
            inputs.Children.Add(Caption("반복 시험"));inputs.Children.Add(repeat);
            Command(editing,"배치 저장",Save);Command(editing,"불러오기",Load);Command(editing,"초기화",map.Reset);
            inputs.Children.Add(editing);Top(inputs);Top(hint);
            var body=new Grid();
            body.RowDefinitions.Add(new RowDefinition {Height=new GridLength(2.4,GridUnitType.Star)});
            body.RowDefinitions.Add(new RowDefinition {Height=new GridLength(1,GridUnitType.Star),MinHeight=100});
            var main=new Grid();
            main.ColumnDefinitions.Add(new ColumnDefinition());
            main.ColumnDefinitions.Add(new ColumnDefinition {Width=new GridLength(296)});
            var scroll=new ScrollViewer{Content=map,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
            stage.Children.Add(scroll);main.Children.Add(Card(stage));
            var inspector=new StackPanel();
            inspector.Children.Add(Caption("장비 상세"));inspector.Children.Add(title);inspector.Children.Add(detail);inspector.Children.Add(prints);
            var side=Card(new ScrollViewer{Content=inspector,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            Grid.SetColumn(side,1);main.Children.Add(side);body.Children.Add(main);
            var timeline=new DockPanel();
            var toolbar=new WrapPanel();
            toolbar.Children.Add(Caption("통합 타임라인"));toolbar.Children.Add(filter);toolbar.Children.Add(Caption("검색"));toolbar.Children.Add(search);
            Command(toolbar,"복사",()=>Clipboard.SetText(log.SelectedText.Length>0?log.SelectedText:log.Text));
            DockPanel.SetDock(toolbar,Dock.Top);timeline.Children.Add(toolbar);timeline.Children.Add(log);
            var footer=Card(timeline);Grid.SetRow(footer,1);body.Children.Add(footer);
            root.Children.Add(body);
            source.ItemsSource=new[]{"라벨 공정 · 모의","선택 프로필 · 관찰","라벨 프로필 · 모의"};
            test.ItemsSource=new[]{"정상 판독","오판독","리더 재접속","센서 재시도","센서 재시도 + NG","센서 재시도 + 재접속"};
            filter.ItemsSource=new[]{"전체","PLC","SECS","ZPL","DMCC","모의","NG","오류"};
            filter.SelectedIndex=test.SelectedIndex=0;
            zoom.ValueChanged+=(_,__)=>{map.LayoutTransform=new ScaleTransform(zoom.Value,zoom.Value);scene?.ResetView();scene?.Zoom(zoom.Value);};
            map.Selected+=id=>{selected=id;Inspect();};map.Hint+=message=>hint.Text=message;
            filter.SelectionChanged+=(_,__)=>RefreshLog();search.TextChanged+=(_,__)=>RefreshLog();
            source.SelectionChanged+=(_,__)=>Reload();
            timer.Tick+=(_,__)=>Observe();
            Closed+=(_,__)=>{timer.Stop();running?.Cancel();};
            PreviewKeyDown+=(_,e)=>e.Handled=Shortcut(e.Key,Keyboard.Modifiers);
            source.SelectedIndex=0;timer.Start();
        }
        internal bool Shortcut(Key key,ModifierKeys modifiers)
        {
            if(key==Key.F5 && modifiers==ModifierKeys.None) Run();
            else if(key==Key.F5 && modifiers==ModifierKeys.Shift) running?.Cancel();
            else if(key==Key.S && modifiers==ModifierKeys.Control && map.Editing) Save();
            else if(key==Key.F && modifiers==ModifierKeys.Control) search.Focus();
            else return false;
            return true;
        }
        void Toggle()
        {
            map.Editing=!map.Editing;editing.Visibility=map.Editing?Visibility.Visible:Visibility.Collapsed;
            edit.Content=map.Editing?"모니터링":"배치 편집";
            start.IsEnabled=!map.Editing && sample!=null;DisplayScene();
            hint.Text=map.Editing?"카드 상단을 끌어 이동 • 선 우클릭으로 해제 • 출발과 도착 장비를 차례로 클릭 • Ctrl+S 저장":
                "장비를 선택하면 상세 정보가 표시됩니다.  Ctrl+F 검색  ·  Shift+F5 중지";
        }
        void Reload()
        {
            if(running!=null)return;
            current=model.MonitorPlan;
            bool observe=source.SelectedIndex==1;
            sample=source.SelectedIndex==0?ProfileFile.Read(LabelProject.Sample(LabelTemplate.Combined)).Profile:
                !observe && model.Profile?.Profile is Profile activeProfile && ProcessLibrary.Matches(activeProfile.Id, LabelTemplate.Combined)?activeProfile:null;
            attributes.Clear();entries.Clear();prints.Children.Clear();verdicts.Clear();line.Reset();scene?.Reset();lastLog="";
            map.Editing=true;Toggle();
            repeat.IsEnabled=test.IsEnabled=second.IsEnabled=trigger.IsEnabled=sample!=null;
            second.Text="";trigger.Text="";
            var nodes=new List<Device>();var routes=new List<Route>();
            if(sample!=null)
            {
                string[] icons={"\uE7F8","\uE957","\uE7B8","\uE870","\uE950","\uE749","\uE8FE"};
                foreach(var id in RealityLineState.DeviceIds)
                {
                    string protocol=id=="printer"?"ZPL / TCP":id=="reader"?"DMCC / TCP":"MOCK";
                    attributes[id]=protocol+(protocol=="MOCK"?"  ·  모의 신호":"  ·  127.0.0.1 임시 포트");
                    nodes.Add(new Device(id,RealityLineState.Title(id),protocol,icons[nodes.Count]));
                }
                for(int i=1;i<nodes.Count;i++)routes.Add(new Route(nodes[i-1].Id,nodes[i].Id));
                routes.Add(new Route("reader","plc-mock"));
                state.Text="○  시험 대기";link.Text="모의 전용  ·  연결 전";Counts();
            }
            else if(observe && current!=null)
            {
                foreach(var item in model.MonitorLinks(current))
                {
                    var setup=item.Setup;
                    var l=setup.Link;
                    foreach(var id in new[]{l.Client,l.Server})
                    {
                        if(!attributes.ContainsKey(id)){nodes.Add(new Device(id,id,l.Kind??"—","\uE968"));attributes[id]="";}
                        attributes[id]+=l.Name+"  "+l.Kind+"  "+setup.Role+"  "+(item.OpenedAddress??setup.Address)+"\n";
                    }
                    routes.Add(new Route(l.Client,l.Server));
                }
                hint.Text="읽기 전용 관찰 • "+current.Profile.Name+" / "+current.Mode.Name+" / "+current.Scenario.Id;
            }
            else {state.Text="프로필 선택 필요";link.Text="미연결";counts.Text="—";progress.Value=0;hint.Text=observe?"메인 화면에서 시나리오를 선택하세요.":"통합 라벨 프로필을 선택하거나 기본 샘플을 사용하세요.";}
            map.Build(nodes.ToArray(),routes);selected=nodes.FirstOrDefault()?.Id??"";
            string key=source.SelectedIndex==0?"sample":(model.Profile?.Path??"")+"|"+source.SelectedIndex+"|"+current?.Mode.Id+"|"+current?.Scenario.Id;
            using var sha=System.Security.Cryptography.SHA256.Create();
            layoutFile=Path.Combine(model.MonitorFolder,BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","")+".json");
            if(File.Exists(layoutFile))Load();else zoom.Value=1;
            Inspect();RefreshLog();Observe();
        }
        void Record(LabelSuite.LineEvent e)
        {
            if(!line.Observe(e))throw new InvalidDataException("작업 ID 또는 판독 순서가 일치하지 않습니다.");
            scene?.Observe(e);var text=RealityLineState.StateText(e.State);
            map.Status(e.Device,text+"  "+e.Product,RealityLineState.Level(e.State));
            state.Text="●  "+RealityLineState.Title(e.Device)+"  ·  "+text;
            if(e.Device=="reader")link.Text=e.State=="연결 해제"?"모의 리더 연결 해제":"모의 TCP  ·  연결됨";
            if(e.Code128!=null)
            {
                var row=e.Code128.Select(c=>c=='1'?(byte)0:(byte)255).ToArray();
                var image=new Image {Source=BitmapSource.Create(row.Length,1,96,96,PixelFormats.Gray8,null,row,row.Length),Stretch=Stretch.Fill,Height=46};
                RenderOptions.SetBitmapScalingMode(image,BitmapScalingMode.NearestNeighbor);
                prints.Children.Add(Caption("CODE 128   /   "+e.Product));
                prints.Children.Add(new Border{Background=Brushes.White,Padding=new Thickness(4),Child=image});
                var verdict=Text(13);verdict.Text="판독 대기";prints.Children.Add(verdict);verdicts[e.Job]=verdict;
            }
            if(e.Device=="reader" && e.Value!=null && verdicts.TryGetValue(e.Job,out var read))
            {
                map.Status("printer","인쇄 완료  "+e.Product,"success",false);
                read.Text=(e.Product==e.Value?"✓ 일치":"! 불일치")+"   ·   Cognex  "+e.Value;
                read.SetResourceReference(TextBlock.ForegroundProperty,e.Product==e.Value?"Nx.Success":"Nx.Danger");
            }
            string protocol=e.Device=="reader"?"DMCC":e.Device=="printer"?"ZPL":e.Device=="plc-mock"?"PLC":"모의";
            entries.Add($"{e.Time.ToLocalTime():HH:mm:ss.fff}  {protocol,-6}  {e.Job}  {e.Product}  {RealityLineState.Title(e.Device)}  {text}  {e.Value}");
            Counts();Inspect();RefreshLog();
        }
        internal Task ExecuteAsync()
        {
            if(running!=null || sample==null || map.Editing || !map.Complete || repeat.SelectedIndex<=0)
                return ExecuteBatchAsync(1,null);
            int count=new[]{1,3,5,10}[repeat.SelectedIndex];
            var save=new Microsoft.Win32.SaveFileDialog
            {
                Title="반복 시험 기록 저장 • NexaCoder 연동 시 TestBench 프로젝트 폴더 선택",
                FileName=$"cycle-{DateTime.Now:yyyyMMdd-HHmmss}.json",Filter="반복 시험 기록|*.json",DefaultExt=".json"
            };
            if(save.ShowDialog(this)!=true)return Task.CompletedTask;
            if(File.Exists(save.FileName)){hint.Text="기존 기록을 보호하려면 새 파일명을 선택하세요.";return Task.CompletedTask;}
            return ExecuteBatchAsync(count,save.FileName);
        }

        internal async Task ExecuteBatchAsync(int count,string? output)
        {
            if(running!=null||sample==null||map.Editing)return;
            if(!map.Complete){hint.Text="끊어진 연결을 복구하세요.";return;}
            using var cts=new CancellationTokenSource();
            running=cts;
            start.IsEnabled=edit.IsEnabled=inputs.IsEnabled=test.IsEnabled=source.IsEnabled=false;
            stop.IsEnabled=true;
            entries.Clear();line.Reset();scene?.Reset();prints.Children.Clear();verdicts.Clear();Counts();RefreshLog();
            foreach(string id in attributes.Keys)map.Status(id,"대기","idle",false);
            var selection=test.SelectedIndex;
            var idCase=selection is 1 or 4?"line-misread":selection is 2 or 5?"line-reconnect":"line-normal";
            string? code=second.Text.Length==0?null:second.Text;
            string? command=trigger.Text.Length==0?null:trigger.Text;
            link.Text="모의 TCP  ·  준비 중";state.Text="시작 중";
            selected="reader";Inspect();hint.Text="실제 설비 제어 없음  ·  루프백 시험";
            try
            {
                var suite=new LabelSuite(sample);
                var traces=new List<CycleTrace>();
                string feed=selection>=3?"sensor-retry":"normal";
                for(int round=1;round<=count;round++)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    if(round>1)
                    {
                        line.Reset();scene?.Reset();prints.Children.Clear();verdicts.Clear();Counts();
                        foreach(string id in attributes.Keys)map.Status(id,"대기","idle",false);
                    }
                    if(count>1)entries.Add($"반복 시험 {round}/{count}");
                    int index=round;
                    await Task.Run(()=>suite.RunLineAsync(idCase,cts.Token,e=>Dispatcher.Invoke(()=>{
                        Record(e);
                        if(count>1)state.Text=$"{index}/{count}  ·  "+e.State;
                    }),code,command,feed,(protocol,value)=>Dispatcher.Invoke(()=>{
                        entries.Add($"{DateTime.Now:HH:mm:ss.fff}  {protocol}  {value}");RefreshLog();
                    }),traces.Add));
                    if(line.Good+line.Rejected!=2 || traces.Count!=round ||
                        (line.Rejected==0)!=(traces.Last().Verdict=="Pass"))throw new InvalidDataException("회신 수량 또는 판정 불일치");
                }
                cts.Token.ThrowIfCancellationRequested();
                int failures=traces.Count(t=>t.Verdict!="Pass");
                state.Text=failures>0?"!  불일치 발생":"✓  정상 완료";
                if(output!=null)
                {
                    using var sha=System.Security.Cryptography.SHA256.Create();
                    var steps=sample.Scenarios.Single().Steps;
                    var input=JsonSerializer.SerializeToUtf8Bytes(new {sample.Id,zpl=steps[0].Text,code,trigger=command??steps[2].Text,feed});
                    string inputId=BitConverter.ToString(sha.ComputeHash(input)).Replace("-","");
                    string version=sample.Version??"";
                    if(version.Length is 0 or >96 || !version.All(c=>char.IsLetterOrDigit(c)||c is '-' or '_' or '.'))
                        version="build-"+typeof(ProcessMonitorWindow).Assembly.GetName().Version;
                    var batch=new CycleBatch("nexa-cycle-batch/1",version,
                        new CycleConditions(idCase,inputId,0,2,count,"median"),failures==0,traces.ToArray());
                    var options=new JsonSerializerOptions {PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
                    string temp=output+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try
                    {
                        File.WriteAllBytes(temp,JsonSerializer.SerializeToUtf8Bytes(batch,options));
                        File.Move(temp,output);
                    }
                    finally { if(File.Exists(temp))File.Delete(temp); }
                    hint.Text=$"{count}회 완료  ·  불일치 {failures}회  ·  {output}";
                    entries.Add(hint.Text);
                }
            }
            catch(OperationCanceledException){state.Text="■  중지됨";}
            catch(Exception ex){state.Text="!  시험 오류";hint.Text=ex.Message;entries.Add("오류  "+ex.Message);}
            finally
            {
                running=null;
                start.IsEnabled=edit.IsEnabled=inputs.IsEnabled=test.IsEnabled=source.IsEnabled=true;
                stop.IsEnabled=false;link.Text="모의 전용  ·  연결 종료";
                entries.Add(DateTime.Now.ToString("HH:mm:ss.fff")+"  "+state.Text+"  "+counts.Text);
                RefreshLog();
                try
                {
                    Directory.CreateDirectory(model.MonitorFolder);
                    File.WriteAllLines(Path.Combine(model.MonitorFolder,$"run-{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid():N}.log"),entries);
                }
                catch(Exception ex){hint.Text="이력 저장 실패 • "+ex.Message;}
            }
        }
        async void Run()=>await ExecuteAsync();
        void History()
        {
            Directory.CreateDirectory(model.MonitorFolder);
            var files=Directory.GetFiles(model.MonitorFolder,"run-*.log").OrderByDescending(x=>x).Take(100).ToArray();
            var list=new ComboBox{ItemsSource=files.Select(x=>Path.GetFileName(x)).ToList()};
            var text=new TextBox {IsReadOnly=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto};
            var panel=new DockPanel();DockPanel.SetDock(list,Dock.Top);panel.Children.Add(list);panel.Children.Add(text);
            var window=new Window{Owner=this,Title="모의 공정 이력 • 최근 100회",Width=900,Height=540,Content=panel};
            BenchTheme.Apply(window,dark);
            list.SelectionChanged+=(_,__)=>{try{text.Text=File.ReadAllText(files[list.SelectedIndex]);}catch(Exception ex){text.Text=ex.Message;}};
            if(files.Length>0)list.SelectedIndex=0;else text.Text="저장된 이력이 없습니다.";
            window.ShowDialog();
        }
        sealed class Layout
        {
            public Layout(){}
            public Dictionary<string,double[]> Positions {get;set;}=new();
            public double Zoom {get;set;}
            public string Product {get;set;}="";
            public string Trigger {get;set;}="";
            public int Case {get;set;}
        }
        void Save()
        {
            try
            {
                if(!map.Complete)throw new InvalidOperationException("모든 연결을 복구한 후 저장하세요.");
                Directory.CreateDirectory(model.MonitorFolder);
                var temp=layoutFile+"."+Guid.NewGuid().ToString("N")+".tmp";
                File.WriteAllText(temp,JsonSerializer.Serialize(new Layout{Positions=map.Positions(),Zoom=zoom.Value,Product=second.Text,Trigger=trigger.Text,Case=test.SelectedIndex}));
                if(File.Exists(layoutFile))File.Replace(temp,layoutFile,null);else File.Move(temp,layoutFile);
                hint.Text="배치와 시험 설정을 저장했습니다.";
            }
            catch(Exception ex){hint.Text=ex.Message;}
        }
        void Load()
        {
            try
            {
                var data=JsonSerializer.Deserialize<Layout>(File.ReadAllText(layoutFile))!;
                if(data.Case<0||data.Case>=test.Items.Count||data.Zoom<0.5||data.Zoom>1.75)throw new InvalidDataException("배치 설정 오류");
                map.Restore(data.Positions);map.Reconnect();zoom.Value=data.Zoom;second.Text=data.Product;trigger.Text=data.Trigger;test.SelectedIndex=data.Case;
                hint.Text="저장된 배치와 설정을 불러왔습니다.";
            }
            catch(Exception ex){hint.Text=ex.Message;}
        }
        void Inspect()
        {
            scene?.SelectDevice(selected);
            title.Text=sample==null?selected:RealityLineState.Title(selected);
            detail.Text=attributes.TryGetValue(selected,out var value)?value:"";
            if(source.SelectedIndex==1 && current!=null)
            {
                var names=current.Links.Where(l=>l.Client==selected||l.Server==selected).Select(l=>l.Name).ToArray();
                detail.Text+=string.Join("\n",model.MonitorLog(current.Profile).Where(row=>names.Contains(row.Who)).Take(3).Select(row=>row.Text));
                return;
            }
            if(!line.Devices.TryGetValue(selected,out var e))return;
            detail.Text+="\n\n"+RealityLineState.StateText(e.State)+"  ·  "+e.Time.ToLocalTime().ToString("HH:mm:ss.fff")+
                "\n기대값   "+e.Product+"\n실제값   "+(e.Value??"—")+"\n작업   "+e.Job;
            if(RealityLineState.Level(e.State)=="danger")detail.Text+="\n제품 코드 및 센서 감지 이력을 확인한 뒤 다시 시험하세요.";
        }
        void Counts()
        {
            int n=line.Good+line.Rejected;
            counts.Text=$"처리  {n}/2     OK  {line.Good}     NG  {line.Rejected}";
            progress.Value=n/2d;progress.SetResourceReference(Control.ForegroundProperty,line.Rejected>0?"Nx.Danger":"Nx.Success");
        }
        void RefreshLog()
        {
            string protocol=filter.SelectedIndex>0?(string)filter.SelectedItem:"";
            log.Text=string.Join("\r\n",entries.Where(x=>x.IndexOf(protocol,StringComparison.OrdinalIgnoreCase)>=0 &&
                x.IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0));
            log.ScrollToEnd();
        }
        void Observe()
        {
            if(source.SelectedIndex!=1)return;
            var plan=model.MonitorPlan;
            if(!ReferenceEquals(current,plan)){Reload();return;}
            if(plan==null)return;
            var snap=model.CaptureRunMonitor();
            state.Text=snap.State;link.Text=model.ConnectionSummary;
            counts.Text=$"OK {snap.Succeeded}   NG {snap.Failed}   건너뜀 {snap.Skipped}";
            progress.Value=snap.Total==0?0:Math.Min(1,(double)snap.Completed/snap.Total);
            hint.Text=plan.Profile.Name+"  /  "+(plan.Scenario.Group??"그룹 없음")+"  /  "+plan.Scenario.Id+"   ·   "+snap.Current+"   ·   관찰 전용";
            foreach(var l in plan.Links)
            {
                string s=snap.Links.FirstOrDefault(item=>item.Name==l.Name)?.State??"미연결";
                foreach(string id in new[]{l.Client,l.Server})map.Status(id,s,s=="연결됨"?"success":s.Contains("실패")?"danger":"idle",false);
            }
            var recent=model.MonitorLog(plan.Profile).ToArray();
            var rows=recent.Reverse().Select(e=>{
                var kind=plan.Links.FirstOrDefault(l=>l.Name==e.Who)?.Kind?.ToUpperInvariant()??"";
                var protocol=kind.Contains("MC3E")?"PLC":kind.Contains("HSMS")?"SECS":kind;
                return $"{e.At:HH:mm:ss.fff}  {protocol}  {e.Who}  {e.Text}";
            }).ToList();
            if(rows.LastOrDefault()==lastLog)return;
            foreach(var l in plan.Links.Where(l=>l.Name==recent.FirstOrDefault()?.Who))map.Pulse(l.Client,l.Server);
            Inspect();
            entries.Clear();entries.AddRange(rows);lastLog=rows.LastOrDefault()??"";RefreshLog();
        }
    }
}
