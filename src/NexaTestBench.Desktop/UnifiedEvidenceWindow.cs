using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed class UnifiedEvidenceWindow : Window
    {
        private readonly RunRecord _run;
        private readonly string? _wire;
        private bool _read;
        private readonly DataGrid _traffic;
        private readonly TextBlock _notice=new(){TextWrapping=TextWrapping.Wrap},_raw=new(){TextWrapping=TextWrapping.Wrap};
        private readonly EvidenceTimeline _timeline=new(){MinHeight=140};
        private IReadOnlyList<EvidenceTraffic> _events=Array.Empty<EvidenceTraffic>();
        /// <summary>기록에 적히는 종류와 화면에 보이는 이름. 빈 종류는 전체다.</summary>
        internal static readonly (string Key,string Name)[] Kinds=new (string Key,string Name)[]{("","전체"),("PLC","PLC"),("SECS","SECS"),("OTHER","기타")};
        private readonly ComboBox _protocol=new(){ItemsSource=Kinds.Select(kind=>kind.Name).ToArray(),SelectedIndex=0,Width=115};
        internal ButtonWidget ReadButton{get;}=BenchDialogs.Button("통신 기록 읽기",Icons.Refresh);
        private bool _closed;
        private const int TableLimit=5000;
        public UnifiedEvidenceWindow(RunRecord record,string? wire)
        {
            _run=record;_wire=wire;Title="PLC / SECS 실행 근거";Width=1160;Height=780;MinWidth=680;MinHeight=480;
            BenchDialogs.Dress(this);
            var root=new DockPanel{Margin=new Thickness(14)};root.SetResourceReference(BackgroundProperty,"Surface");
            var help=BenchDialogs.HelpButton(this);help.VerticalAlignment=VerticalAlignment.Top;
            var top=new DockPanel();DockPanel.SetDock(help,Dock.Right);top.Children.Add(help);
            var header=new StackPanel();header.Children.Add(new TextBlock{Text=record.Plan.Scenario.Name,FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,2)});
            header.Children.Add(BenchDialogs.Muted($"{record.Plan.Profile.Id} · {record.Plan.Mode.Id} · {record.Plan.Scenario.Id} · {record.StartedAt:yyyy-MM-dd HH:mm:ss zzz} · {StepText.Of(record.Verdict)}\n단계 시간은 시나리오 시작 기준, 통신 시간은 기록 파일의 시각과 첫 관측 기준. 두 시간은 서로 맞춘 값이 아님"));
            top.Children.Add(header);DockPanel.SetDock(top,Dock.Top);root.Children.Add(top);
            var tabs=new TabControl();
            var steps=GridOf(("단계",nameof(EvidenceStep.Number),55),("종류",nameof(EvidenceStep.Protocol),76),("내용",nameof(EvidenceStep.Title),230),
                ("방향",nameof(EvidenceStep.Direction),140),("계획(초)",nameof(EvidenceStep.PlanTime),78),("실제(초)",nameof(EvidenceStep.ActualTime),78),("사용(초)",nameof(EvidenceStep.Used),78),
                ("판정",nameof(EvidenceStep.Verdict),90),("근거",nameof(EvidenceStep.Evidence),260),("값 비교",nameof(EvidenceStep.Checks),240));
            steps.ItemsSource=UnifiedEvidence.StepRows(record);
            tabs.Items.Add(new TabItem{Header="단계 계획 / 실제",Content=steps});
            var tracePanel=new DockPanel{Margin=new Thickness(6)};
            var controls=new WrapPanel();
            var read=ReadButton;read.IsEnabled=wire is not null;read.DisabledReason=wire is null?"저장된 통신 기록 없음":null;
            read.Click+=async(_,_)=>{read.IsLoading=true;read.IsEnabled=false;try{var loaded=await Task.Run(()=>UnifiedEvidence.Read(_run.Plan,_wire!));if(_closed)return;_events=loaded.Rows;_read=true;UpdateTraffic();
                _notice.Text=$"관측 {loaded.Rows.Count:N0}건 · 읽지 못한 항목 {loaded.Unread.Count}건"+(loaded.Unread.Count>0?"\n"+string.Join("\n",loaded.Unread.Take(5)):"");}
                catch(Exception error){if(!_closed)_notice.Text="통신 기록 읽기 실패: "+FileTrouble.Of(error,"다시 읽기",reading:true);}
                finally{if(!_closed){read.IsLoading=false;read.IsEnabled=_wire is not null;}}};
            controls.Children.Add(read);controls.Children.Add(new TextBlock{Text="종류",Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center});controls.Children.Add(_protocol);
            System.Windows.Automation.AutomationProperties.SetName(_protocol,"통신 종류");
            DockPanel.SetDock(controls,Dock.Top);tracePanel.Children.Add(controls);
            _notice.Text=wire is null?"이 실행의 통신 기록 없음. 관측하지 않은 신호와 통신은 추정하지 않음":"";
            _notice.Margin=new Thickness(3,4,3,6);_notice.MaxHeight=90;DockPanel.SetDock(_notice,Dock.Top);tracePanel.Children.Add(_notice);
            DockPanel.SetDock(_timeline,Dock.Top);tracePanel.Children.Add(_timeline);
            var detail=new ScrollViewer{Content=_raw,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=110};
            DockPanel.SetDock(detail,Dock.Bottom);tracePanel.Children.Add(detail);
            _traffic=GridOf(("시각",nameof(EvidenceTraffic.At),235),("관측 경과(초)",nameof(EvidenceTraffic.RelativeTime),100),("종류",nameof(EvidenceTraffic.Protocol),75),
                ("연결",nameof(EvidenceTraffic.Link),90),("보낸 쪽",nameof(EvidenceTraffic.Sender),120),("메시지 / 신호",nameof(EvidenceTraffic.Name),130),
                ("값",nameof(EvidenceTraffic.Value),250),("상태",nameof(EvidenceTraffic.Status),180),("원본 행",nameof(EvidenceTraffic.Line),75));
            TableMemory.Follow(this,steps,"EvidenceSteps",keepsSort:false);TableMemory.Follow(this,_traffic,"EvidenceTraffic",keepsSort:false);
            _traffic.SelectionChanged+=(_,_)=>{var row=_traffic.SelectedItem as EvidenceTraffic;_raw.Text=row is null?"":SourceOf(row);_timeline.Selected=row;};
            _timeline.Picked+=Show;
            tracePanel.Children.Add(_traffic);tabs.Items.Add(new TabItem{Header="PLC / SECS 통신 타임라인",Content=tracePanel});
            _protocol.SelectionChanged+=(_,_)=>UpdateTraffic();
            UpdateTraffic();
            root.Children.Add(tabs);Content=root;Closed+=(_,_)=>_closed=true;
        }
        private static DataGrid GridOf(params (string Header,string Path,double Width)[] columns)
        {
            var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
                EnableRowVirtualization=true,EnableColumnVirtualization=true,HeadersVisibility=DataGridHeadersVisibility.Column};
            foreach(var column in columns)
                grid.Columns.Add(new DataGridTextColumn{Header=column.Header,Binding=new Binding(column.Path){TargetNullValue="—",StringFormat=FormatOf(column.Path)},Width=column.Width});
            return grid;
        }
        /// <summary>표의 기본 형식은 시각의 초와 밀리초를 빼고, 시간은 소수 자리를 끝없이 적는다.</summary>
        private static string? FormatOf(string path)=>path switch
        {
            nameof(EvidenceTraffic.At)=>"yyyy-MM-dd HH:mm:ss.fff zzz",
            nameof(EvidenceTraffic.RelativeTime) or nameof(EvidenceStep.PlanTime) or nameof(EvidenceStep.ActualTime) or nameof(EvidenceStep.Used)=>"0.###",
            _=>null
        };
        internal DataGrid TrafficGrid=>_traffic;
        internal EvidenceTimeline Timeline=>_timeline;
        internal string RawText=>_raw.Text;
        private static string SourceOf(EvidenceTraffic row)=>$"{row.Path}:{row.Line}\n{row.Raw}";

        /// <summary>타임라인에서 고른 기록으로 표를 옮긴다. 표에 없는 뒤쪽 기록이면 원본만 보인다.</summary>
        internal void Show(EvidenceTraffic row)
        {
            if(_traffic.Items.Contains(row)){_traffic.SelectedItem=row;_traffic.ScrollIntoView(row);return;}
            _traffic.SelectedItem=null;_timeline.Selected=row;_raw.Text=$"표에 보이는 처음 {TableLimit:N0}건 밖의 기록\n{SourceOf(row)}";
        }
        private void UpdateTraffic()
        {
            string kind=Kinds[Math.Max(0,_protocol.SelectedIndex)].Key;
            var filtered=_events.Where(row=>kind.Length==0||row.Protocol==kind).ToArray();
            _timeline.Selected=null;_timeline.Rows=filtered;_timeline.InvalidateVisual();_traffic.ItemsSource=filtered.Take(TableLimit).ToArray();
            // 아직 읽지 않은 기록을 없다고 하지 않는다.
            TableAppearance.SetEmptyText(_traffic,_wire is null?"통신 기록 없음":!_read?"통신 기록 읽기를 누르면 표시":kind.Length==0?"관측 기록 없음":"고른 종류의 기록 없음");
            _raw.Text=filtered.Length>TableLimit?$"표는 처음 {TableLimit:N0}건만, 타임라인은 고른 종류 전체 표시":"";
        }
    }

    /// <summary>Time positions come only from decoded native trace timestamps. No extrapolation between PLC events.</summary>
    internal sealed class EvidenceTimeline : FrameworkElement
    {
        private const double Start=70,First=34,Lane=34,Near=5;
        private static readonly string[] Lanes=new[]{"PLC","SECS","OTHER"};
        private readonly Dictionary<(int Lane,int X),List<EvidenceTraffic>> _bars=new();
        private EvidenceTraffic? _selected;
        public EvidenceTimeline(){Cursor=Cursors.Arrow;_=new HoverTip(this,TextAt);}
        public IReadOnlyList<EvidenceTraffic> Rows {get;set;}=Array.Empty<EvidenceTraffic>();
        /// <summary>표에서 고른 기록. 타임라인에도 자리를 표시한다.</summary>
        public EvidenceTraffic? Selected {get=>_selected;set{if(ReferenceEquals(_selected,value))return;_selected=value;InvalidateVisual();}}
        public event Action<EvidenceTraffic>? Picked;
        private double Span=>Math.Max(1,ActualWidth-95);
        private static int LaneOf(EvidenceTraffic row){int lane=Array.IndexOf(Lanes,row.Protocol);return lane<0?2:lane;}
        private double X(EvidenceTraffic row,double max)=>Start+(max==0?0:row.RelativeTime/max*Span);

        /// <summary>가리킨 자리에서 가장 가까운 막대의 기록들. 한 막대에 여러 건이 겹칠 수 있다.</summary>
        internal IReadOnlyList<EvidenceTraffic> RowsAt(Point at)
        {
            int lane=(int)Math.Floor((at.Y-First+Lane/2)/Lane),x=(int)Math.Round(at.X);
            for(int away=0;away<=Near;away++)
            {
                if(_bars.TryGetValue((lane,x-away),out var left))return left;
                if(_bars.TryGetValue((lane,x+away),out var right))return right;
            }
            return Array.Empty<EvidenceTraffic>();
        }

        internal string? TextAt(Point at)
        {
            var rows=RowsAt(at);
            if(rows.Count==0)return null;
            var row=rows[0];
            string text=$"{row.At:HH:mm:ss.fff} (+{row.RelativeTime:0.###}초)\n{row.Sender} · {row.Name} {row.Value}\n{row.Status}";
            return rows.Count>1?$"{text}\n같은 자리에 {rows.Count-1:N0}건 더 있음. 다시 누르면 다음 기록":text;
        }

        protected override void OnMouseMove(MouseEventArgs e){base.OnMouseMove(e);Cursor=RowsAt(e.GetPosition(this)).Count>0?Cursors.Hand:Cursors.Arrow;}
        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e){base.OnMouseLeftButtonDown(e);Pick(e.GetPosition(this));}

        /// <summary>막대를 고른다. 이미 고른 막대면 겹친 기록 가운데 다음 것으로 넘어간다.</summary>
        internal void Pick(Point at)
        {
            var rows=RowsAt(at);if(rows.Count==0)return;
            int now=Selected is null?-1:rows.ToList().IndexOf(Selected);
            Picked?.Invoke(rows[(now+1)%rows.Count]);
        }
        protected override Size MeasureOverride(Size availableSize)=>new(double.IsInfinity(availableSize.Width)?700:Math.Max(260,availableSize.Width),150);
        protected override void OnRender(DrawingContext drawing)
        {
            base.OnRender(drawing);
            var ink=TryFindResource("Text") as Brush??Brushes.Black;var border=TryFindResource("Border") as Brush??Brushes.LightGray;
            drawing.DrawRectangle(TryFindResource("Panel") as Brush??Brushes.White,null,new Rect(RenderSize));
            void Text(string text,double x,double y)
            {
                var ft=new FormattedText(text,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,new Typeface("Malgun Gothic"),12,ink,VisualTreeHelper.GetDpi(this).PixelsPerDip);
                drawing.DrawText(ft,new Point(x,y));
            }
            _bars.Clear();
            double width=Span,max=Rows.Count==0?0:Rows.Max(row=>row.RelativeTime);
            Brush[] colors=new[]{"Nx.Accent","Nx.Purple","Nx.TextMuted"}.Select(key=>TryFindResource(key) as Brush??ink).ToArray();
            for(int lane=0;lane<Lanes.Length;lane++)
            {
                double y=First+lane*Lane;Text(UnifiedEvidenceWindow.Kinds.First(kind=>kind.Key==Lanes[lane]).Name,5,y-10);drawing.DrawLine(new Pen(border,1),new Point(Start,y),new Point(Start+width,y));
            }
            // 비어 있는 이유는 아래의 표가 말한다.
            if(Rows.Count==0)return;
            Text("첫 관측 +0초",Start,4);Text($"+{max:0.###}초",Math.Max(Start,ActualWidth-85),4);
            // Coalesce only identical screen pixels for painting efficiency; the table retains individual rows.
            foreach(var row in Rows)
            {
                int lane=LaneOf(row);double x=X(row,max);int pixel=(int)Math.Round(x);
                if(_bars.TryGetValue((lane,pixel),out var same)){same.Add(row);continue;}
                _bars.Add((lane,pixel),new List<EvidenceTraffic> { row });
                double y=First+lane*Lane;drawing.DrawLine(new Pen(colors[lane],2),new Point(x,y-10),new Point(x,y+10));
            }
            if(Selected is { } chosen&&Rows.Contains(chosen))
            {
                double x=X(chosen,max),y=First+LaneOf(chosen)*Lane;
                drawing.DrawRoundedRectangle(null,new Pen(ink,1.5),new Rect(x-5,y-13,10,26),3,3);
            }
        }
    }
}
