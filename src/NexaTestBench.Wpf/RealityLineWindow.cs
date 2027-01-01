using System.Collections.ObjectModel;
using System.Collections.Concurrent;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Wpf
{
    internal sealed class RealityLineWindow : Window
    {
        private readonly Profile profile;
        private readonly RealityLineState state = new();
        private readonly RealityLineScene scene = new();
        private readonly ObservableCollection<LabelSuite.LineEvent> rows = new();
        private readonly ListBox devices = new();
        private readonly CheckBox filter = new(){Content="선택 장비 로그만"};
        private readonly TextBlock result = new();
        private readonly TextBlock good = new(), ng = new(), pending = new(), status = new();
        private readonly TextBlock deviceName = new(), deviceState = new(), product = new(), received = new(), sent = new();
        private readonly Image barcode = new(){Height=55,Stretch=Stretch.Uniform};
        private readonly TextBlock barcodeCaption = new();
        private readonly ComboBox cases = new(){ItemsSource=new[]{"리더 재접속 • 정상 2건","오판독 • 정상 1 / NG 1"},SelectedIndex=1,MinWidth=176};
        private readonly ComboBox feed = new(){ItemsSource=new[]{"모의 이송","모의 이송 • 센서 재시도","이송 없음"},SelectedIndex=1,MinWidth=162};
        private readonly TextBox second = new(){Text="LOT-204",MinWidth=100,MaxLength=128};
        private readonly TextBox trigger = new(){MinWidth=102,MaxLength=256};
        private readonly Button run = new(){Content="▶ 시험 실행",Padding=new Thickness(12,5,12,5)};
        private readonly Button stop = new(){Content="■ 시험 취소",Padding=new Thickness(10,5,10,5),IsEnabled=false};
        private readonly DataGrid log = new(){AutoGenerateColumns=false,IsReadOnly=true,SelectionMode=DataGridSelectionMode.Extended,
            ClipboardCopyMode=DataGridClipboardCopyMode.IncludeHeader,EnableRowVirtualization=true,EnableColumnVirtualization=true};
        private CancellationTokenSource? cancellation;
        private bool closeRequested;
        private string? selectedDevice;
        private readonly Dictionary<string,LabelSuite.LineEvent> printedByJob=new(StringComparer.Ordinal);
        private string? barcodeJob;
        private readonly ConcurrentQueue<LabelSuite.LineEvent> incoming=new();
        private const int MaxQueuedEvents=2000;
        private int incomingCount,pumpScheduled;
        private Exception? pumpFault;

        internal RealityLineWindow(Profile source,bool dark)
        {
            profile=source;
            Title="공정 모니터링 • Reality View";
            Width=Math.Min(1320,SystemParameters.WorkArea.Width);
            Height=Math.Min(860,SystemParameters.WorkArea.Height);
            MinWidth=Math.Min(780,SystemParameters.WorkArea.Width);
            MinHeight=Math.Min(510,SystemParameters.WorkArea.Height);
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            ShowInTaskbar=false;
            BenchTheme.Apply(this,dark);
            SetResourceReference(BackgroundProperty,"Nx.Window");
            RenderOptions.SetBitmapScalingMode(barcode,BitmapScalingMode.NearestNeighbor);
            AutomationProperties.SetName(scene,"공정 3D 모의 이송 및 장치 상태");
            AutomationProperties.SetName(devices,"장비 선택");
            AutomationProperties.SetName(log,"관측 통신 이벤트, Ctrl+C 복사");
            AutomationProperties.SetName(second,"두 번째 제품 코드");
            AutomationProperties.SetName(trigger,"판독 트리거, 비어 있으면 프로필 값");
            var root=new Grid{Margin=new Thickness(12)};
            root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(3.0,GridUnitType.Star),MinHeight=190});
            root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(6)});
            root.RowDefinitions.Add(new RowDefinition{Height=new GridLength(1,GridUnitType.Star),MinHeight=95});
            root.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            root.SetResourceReference(System.Windows.Controls.Panel.BackgroundProperty,"Nx.Window"); Content=root;
            var head=new DockPanel{Margin=new Thickness(0,0,0,7)};
            var badge=Text("●  LOOPBACK / 모의 시험",12,true,"Nx.Success");
            DockPanel.SetDock(badge,Dock.Right);head.Children.Add(badge);
            var title=new StackPanel();
            title.Children.Add(Text("공정 모니터링",23,true));
            title.Children.Add(Text("Reality View  •  PLC / ZPL / DMCC  •  모델 형상과 위치는 모의 표현",11,false,"Nx.TextMuted"));
            head.Children.Add(title);root.Children.Add(head);
            var header=new StackPanel();
            var tools=new WrapPanel{Margin=new Thickness(0,0,0,5)};
            void Field(string label,Control control)
            {
                var box=new StackPanel{Margin=new Thickness(0,0,8,3)};
                box.Children.Add(Text(label,10,false,"Nx.TextMuted"));
                box.Children.Add(control);tools.Children.Add(box);
            }
            Field("시험 케이스",cases);Field("이송 모드",feed);Field("두 번째 제품",second);Field("판독 트리거",trigger);
            var actions=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Bottom};
            actions.Children.Add(run);actions.Children.Add(stop);tools.Children.Add(actions);
            header.Children.Add(tools);
            var summary=new Grid{Margin=new Thickness(0,0,0,6)};
            for(int i=0;i<4;i++)summary.ColumnDefinitions.Add(new ColumnDefinition());
            void Kpi(int col,string caption,TextBlock value,string key)
            {
                var box=new StackPanel{Margin=new Thickness(9,4,9,4)};
                box.Children.Add(Text(caption,10,false,"Nx.TextMuted"));
                value.FontSize=19;value.FontWeight=FontWeights.SemiBold;value.SetResourceReference(TextBlock.ForegroundProperty,key);
                box.Children.Add(value);
                var panel=Panel(box);panel.Margin=new Thickness(col==0?0:4,0,col==3?0:4,0);
                Grid.SetColumn(panel,col);summary.Children.Add(panel);
            }
            Kpi(0,"실제 정상 응답",good,"Nx.Success");Kpi(1,"실제 불량 응답",ng,"Nx.Danger");
            Kpi(2,"응답 미확인",pending,"Nx.Warning");Kpi(3,"시험 상태",status,"Nx.Text");
            header.Children.Add(summary);Grid.SetRow(header,1);root.Children.Add(header);
            var body=new Grid();body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(1,GridUnitType.Star),MinWidth=380});
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(6)});
            body.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(285),MinWidth=225});
            var center=new Grid();
            center.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            center.RowDefinitions.Add(new RowDefinition());
            center.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var sceneBar=new DockPanel{Margin=new Thickness(7,3,7,3)};
            var zooms=new StackPanel{Orientation=Orientation.Horizontal};
            foreach(var name in new[]{"−","+","전체 보기"})
            {
                var button=new Button{Content=name,MinWidth=35};
                button.Click+=(_,_)=>{if(name=="전체 보기")scene.ResetView();else scene.Zoom(name=="+"?.85:1.18);};
                zooms.Children.Add(button);
            }
            var motion=new CheckBox{Content="동작 효과",IsChecked=scene.MotionEnabled,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,8,0)};
            motion.Checked+=(_,_)=>scene.MotionEnabled=true;motion.Unchecked+=(_,_)=>scene.MotionEnabled=false;zooms.Children.Insert(0,motion);
            DockPanel.SetDock(zooms,Dock.Right);sceneBar.Children.Add(zooms);
            sceneBar.Children.Add(Text("3D 공정 상태",14,true));center.Children.Add(sceneBar);
            Grid.SetRow(scene,1);center.Children.Add(scene);
            var caption=Text("장비 클릭: 상세 및 통신 기록  |  휠: 확대·축소  |  제품 이동은 관측 이벤트 기반 모의 표현",10,false,"Nx.TextMuted");
            caption.Margin=new Thickness(7,4,7,4);Grid.SetRow(caption,2);center.Children.Add(caption);
            body.Children.Add(Panel(center));
            var columnSplitter=new GridSplitter{Width=5,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Stretch};
            Grid.SetColumn(columnSplitter,1);body.Children.Add(columnSplitter);
            var details=new StackPanel{Margin=new Thickness(9,6,9,6)};
            details.Children.Add(Text("장비 및 판독 상세",15,true));
            foreach(var device in RealityLineState.DeviceIds)devices.Items.Add(new ListBoxItem{Content=RealityLineState.Title(device)+" · 미관측"});
            devices.SetResourceReference(BackgroundProperty,"Nx.SurfaceAlt");
            devices.MaxHeight=180;devices.MinHeight=70;details.Children.Add(devices);
            foreach(var value in new[]{deviceName,deviceState,product,sent,received})
            {value.TextWrapping=TextWrapping.Wrap;value.Margin=new Thickness(0,4,0,2);details.Children.Add(value);}
            deviceName.FontSize=15;deviceName.FontWeight=FontWeights.SemiBold;
            details.Children.Add(barcode);barcodeCaption.TextWrapping=TextWrapping.Wrap;details.Children.Add(barcodeCaption);
            var side=Panel(new ScrollViewer{Content=details,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
            Grid.SetColumn(side,2);body.Children.Add(side);
            Grid.SetRow(body,2);root.Children.Add(body);
            var splitter=new GridSplitter{Height=5,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center};
            Grid.SetRow(splitter,3);root.Children.Add(splitter);
            var trace=new DockPanel{Margin=new Thickness(5,3,5,3)};
            var traceHead=new DockPanel();
            DockPanel.SetDock(traceHead,Dock.Top);
            DockPanel.SetDock(filter,Dock.Right);traceHead.Children.Add(filter);
            traceHead.Children.Add(Text("실제 이벤트 타임라인  •  최신순  •  CTRL+C 복사",13,true));trace.Children.Add(traceHead);
            void Column(string header,string path,double min,DataGridLength? width=null)
            {
                log.Columns.Add(new DataGridTextColumn{Header=header,Binding=new Binding(path){StringFormat=path==nameof(LabelSuite.LineEvent.Time)?"{0:HH:mm:ss.fff}":null},MinWidth=min,Width=width??DataGridLength.Auto});
            }
            Column("#",nameof(LabelSuite.LineEvent.Sequence),52);
            Column("UTC 시각",nameof(LabelSuite.LineEvent.Time),150);
            Column("장비",nameof(LabelSuite.LineEvent.Device),138);
            Column("상태",nameof(LabelSuite.LineEvent.State),115);
            Column("기대/제품",nameof(LabelSuite.LineEvent.Product),105);
            Column("수신/관측값",nameof(LabelSuite.LineEvent.Value),130,new DataGridLength(1,DataGridLengthUnitType.Star));
            log.ItemsSource=rows;trace.Children.Add(log);var tracePanel=Panel(trace);Grid.SetRow(tracePanel,4);root.Children.Add(tracePanel);
            var footer=new DockPanel();
            var close=new Button{Content="닫기",MinWidth=65};close.Click+=(_,_)=>Close();
            DockPanel.SetDock(close,Dock.Right);footer.Children.Add(close);
            result.TextWrapping=TextWrapping.Wrap;result.VerticalAlignment=VerticalAlignment.Center;footer.Children.Add(result);
            Grid.SetRow(footer,5);root.Children.Add(footer);

            scene.DeviceSelected+=id=>devices.SelectedIndex=Array.IndexOf(RealityLineState.DeviceIds,id);
            devices.SelectionChanged+=(_,_)=>{
                selectedDevice=devices.SelectedIndex>=0?RealityLineState.DeviceIds[devices.SelectedIndex]:null;
                scene.SelectDevice(selectedDevice);ShowDetail();RefreshFilter();
            };
            filter.Checked+=(_,_)=>RefreshFilter();filter.Unchecked+=(_,_)=>RefreshFilter();
            run.Click+=async (_,_)=>await ExecuteAsync();
            stop.Click+=(_,_)=>cancellation?.Cancel();
            Closing+=ClosingDuringRun;
            devices.SelectedIndex=4;
            ResetDisplay();
            status.Text="대기";result.Text="실행을 누르기 전까지 장비 연결이나 송신은 하지 않습니다.";
        }

        private static TextBlock Text(string value,double size,bool bold=false,string color="Nx.Text")
        {
            var text=new TextBlock{Text=value,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,VerticalAlignment=VerticalAlignment.Center};
            text.SetResourceReference(TextBlock.ForegroundProperty,color);return text;
        }
        private static Border Panel(UIElement child)
        {
            var border=new Border{Child=child,BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(5)};
            border.SetResourceReference(Border.BackgroundProperty,"Nx.Surface");
            border.SetResourceReference(Border.BorderBrushProperty,"Nx.Border");return border;
        }
        private void RefreshFilter()
        {
            var view=CollectionViewSource.GetDefaultView(rows);
            view.Filter=filter.IsChecked==true && selectedDevice!=null
                ? item=>item is LabelSuite.LineEvent e && e.Device==selectedDevice : null;
            view.Refresh();
        }
        private void ResetDisplay()
        {
            state.Reset();scene.Reset();rows.Clear();printedByJob.Clear();barcodeJob=null;
            while(incoming.TryDequeue(out _))Interlocked.Decrement(ref incomingCount);Volatile.Write(ref pumpFault,null);
            for(int i=0;i<RealityLineState.DeviceIds.Length;i++){var entry=(ListBoxItem)devices.Items[i];entry.Content=RealityLineState.Title(RealityLineState.DeviceIds[i])+" · 미관측";entry.SetResourceReference(ForegroundProperty,"Nx.TextMuted");}
            good.Text=ng.Text=pending.Text="0";
            barcode.Source=null;barcodeCaption.Text="인쇄 아직 미관측";
            ShowDetail();
        }
        internal IReadOnlyList<LabelSuite.LineEvent> Observed => state.Events;
        internal int Good => state.Good;
        internal int Rejected => state.Rejected;
        internal int Pending => state.Pending;
        internal void ApplyEvent(LabelSuite.LineEvent item)
        {
            ApplyEventCore(item);RefreshProjection();
        }
        private void ApplyEventCore(LabelSuite.LineEvent item)
        {
            if(!state.Observe(item)) throw new InvalidDataException("공정 이벤트 순서·제품 식별·회신 불일치");
            scene.Observe(item,false);rows.Insert(0,item);
            if(item.Device=="printer" && item.Code128!=null)printedByJob[item.Job]=item;
        }
        private void RefreshProjection()
        {
            foreach(var item in state.Devices.Values)
            {
                var entry=(ListBoxItem)devices.Items[Array.IndexOf(RealityLineState.DeviceIds,item.Device)];
                var title=RealityLineState.Title(item.Device)+" · "+RealityLineState.StateText(item.State);
                if(!Equals(entry.Content,title)){entry.Content=title;entry.SetResourceReference(ForegroundProperty,RealityLineState.Level(item.State) switch {"danger"=>"Nx.Danger","success"=>"Nx.Success","idle"=>"Nx.TextMuted",_=>"Nx.Accent"});}
            }
            good.Text=state.Good.ToString();ng.Text=state.Rejected.ToString();pending.Text=state.Pending.ToString();
            scene.RefreshLabels();ShowDetail();
        }
        private void QueueEvent(LabelSuite.LineEvent item)
        {
            var problem=Volatile.Read(ref pumpFault);
            if(problem!=null)throw new InvalidDataException("UI evidence pump failed.",problem);
            if(Interlocked.Increment(ref incomingCount)>MaxQueuedEvents)
            {
                Interlocked.Decrement(ref incomingCount);
                throw new InvalidDataException("UI event backlog exceeded evidence limit; no successful verdict.");
            }
            incoming.Enqueue(item);SchedulePump();
        }
        private void SchedulePump()
        {
            if(Interlocked.CompareExchange(ref pumpScheduled,1,0)==0)
                Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,new Action(Pump));
        }
        private void Pump()
        {
            try{DrainPending(64);}
            catch(Exception error)
            {
                Volatile.Write(ref pumpFault,error);
                cancellation?.Cancel();status.Text="오류";result.Text="이벤트 증거 처리 실패: "+error.Message;
            }
            finally
            {
                Interlocked.Exchange(ref pumpScheduled,0);
                if(!incoming.IsEmpty && pumpFault==null)SchedulePump();
            }
        }
        private void DrainPending(int maximum)
        {
            if(pumpFault!=null)throw new InvalidDataException("이벤트 증거 처리 실패",pumpFault);
            int count=0;
            while(count<maximum && incoming.TryDequeue(out var item))
            {
                Interlocked.Decrement(ref incomingCount);ApplyEventCore(item);count++;
            }
            if(count>0)RefreshProjection();
        }
        internal void FlushPending()
        {
            DrainPending(MaxQueuedEvents);
            if(!incoming.IsEmpty)throw new InvalidDataException("확인되지 않은 이벤트가 남아 있습니다.");
        }

        private void DisplayBarcode(string bars)
        {
            if(bars.Length==0 || bars.Length>4096 || bars.Any(c=>c!='0' && c!='1'))
            {barcode.Source=null;barcodeCaption.Text="바코드 데이터 형식 오류";return;}
            int width=bars.Length*2,height=42;
            var pixels=new byte[width*height];
            for(int y=0;y<height;y++)for(int x=0;x<width;x++)pixels[y*width+x]=bars[x/2]=='1'?(byte)0:(byte)255;
            var image=BitmapSource.Create(width,height,96,96,PixelFormats.Gray8,null,pixels,width);
            image.Freeze();barcode.Source=image;
        }
        private void ShowDetail()
        {
            var id=selectedDevice??state.Latest?.Device;
            deviceName.Text=id==null?"장비 선택":RealityLineState.Title(id);
            var hit=id!=null && state.Devices.TryGetValue(id,out var current)?current:null;
            deviceState.Text="상태: "+(hit==null?"미관측":RealityLineState.StateText(hit.State));
            deviceState.SetResourceReference(TextBlock.ForegroundProperty,hit==null?"Nx.TextMuted":
                RealityLineState.Level(hit.State) switch {"danger"=>"Nx.Danger","success"=>"Nx.Success","idle"=>"Nx.TextMuted",_=>"Nx.Accent"});
            product.Text="제품 / 기대값: "+(hit?.Product??"—");
            var job=hit?.Job??state.Latest?.Job;
            var printed=job!=null && printedByJob.TryGetValue(job,out var observedPrint)?observedPrint:null;
            sent.Text="인쇄값: "+(printed?.Product??"미관측");
            var lastReader=state.Events.LastOrDefault(e=>e.Job==job && e.Device=="reader" && e.Value!=null);
            received.Text="실제 리더 수신값: "+(lastReader?.Value??"미수신");
            if(printed==null){barcode.Source=null;barcodeJob=null;barcodeCaption.Text="선택한 작업의 인쇄 미관측";}
            else if(printed.Code128!=null && barcodeJob!=printed.Job){DisplayBarcode(printed.Code128);barcodeJob=printed.Job;barcodeCaption.Text="관측 인쇄: "+printed.Product;}
        }
        private void ClosingDuringRun(object? sender,CancelEventArgs args)
        {
            if(cancellation==null)return;
            closeRequested=true;args.Cancel=true;cancellation.Cancel();
            result.Text="취소 요청됨 • 모의 시험 정리 후 창을 닫습니다.";
        }
        private async Task ExecuteAsync()
        {
            if(cancellation!=null)return;
            LabelSuite suite;
            try{suite=new LabelSuite(profile);}
            catch(Exception e){result.Text=e.Message;return;}
            var id=cases.SelectedIndex==0?"line-reconnect":"line-misread";
            string? productCode=String.IsNullOrWhiteSpace(second.Text)?null:second.Text;
            string? readTrigger=String.IsNullOrWhiteSpace(trigger.Text)?null:trigger.Text;
            string? feedMode=feed.SelectedIndex==2?null:feed.SelectedIndex==1?"sensor-retry":"normal";
            using var source=new CancellationTokenSource();
            cancellation=source;run.IsEnabled=false;stop.IsEnabled=true;
            cases.IsEnabled=feed.IsEnabled=second.IsEnabled=trigger.IsEnabled=false;
            ResetDisplay();status.Text="실행 중";result.Text="임시 로컬 포트로 모의 시험 중입니다.";
            try
            {
                await Task.Run(()=>suite.RunLineAsync(id,source.Token,QueueEvent,productCode,readTrigger,feedMode),source.Token);
                source.Token.ThrowIfCancellationRequested();
                await Dispatcher.InvokeAsync(() =>
                {
                    FlushPending();
                    bool verified=state.Pending==0 && state.Good==(id=="line-reconnect"?2:1) && state.Rejected==(id=="line-reconnect"?0:1);
                    status.Text=verified?"검증 완료":"미확인";
                    result.Text=verified?$"실제 PLC 모의 응답: OK {state.Good} / NG {state.Rejected} • 검증 완료":
                        "관측한 응답이 예상 시험 결과와 일치하지 않습니다.";
                });
            }
            catch(OperationCanceledException)
            {await Dispatcher.InvokeAsync(()=>{try{FlushPending();status.Text="중단";result.Text="시험 중단 • 현재까지 관측한 이벤트를 보존합니다.";}catch(Exception e){status.Text="오류";result.Text="이벤트 증거 오류: "+e.Message;}});}
            catch(Exception e)
            {await Dispatcher.InvokeAsync(()=>{try{FlushPending();}catch(Exception projectionError){result.Text="이벤트 증거 오류: "+projectionError.Message;}status.Text="오류";result.Text="시험 오류: "+e.Message;});}
            finally
            {
                await Dispatcher.InvokeAsync(() =>
                {
                    cancellation=null;
                    run.IsEnabled=true;stop.IsEnabled=false;
                    cases.IsEnabled=feed.IsEnabled=second.IsEnabled=trigger.IsEnabled=true;
                    if(closeRequested)Close();
                });
            }
        }
    }
}
