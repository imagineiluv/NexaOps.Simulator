using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

internal sealed class UnifiedEvidenceWindow : Window
{
    private readonly RunRecord _run;
    private readonly string? _wire;
    private readonly DataGrid _traffic;
    private readonly TextBlock _notice=new(){TextWrapping=TextWrapping.Wrap},_raw=new(){TextWrapping=TextWrapping.Wrap};
    private readonly EvidenceTimeline _timeline=new(){MinHeight=140};
    private IReadOnlyList<EvidenceTraffic> _events=[];
    /// <summary>기록에 적히는 종류와 화면에 보이는 이름. 빈 종류는 전체다.</summary>
    internal static readonly (string Key,string Name)[] Kinds=[("","전체"),("PLC","PLC"),("SECS","SECS"),("OTHER","기타")];
    private readonly ComboBox _protocol=new(){ItemsSource=Kinds.Select(kind=>kind.Name).ToArray(),SelectedIndex=0,Width=115};
    internal ButtonWidget ReadButton{get;}=BenchDialogs.Button("통신 기록 읽기",Icons.Refresh);
    private bool _closed;
    private const int TableLimit=5000;
    public UnifiedEvidenceWindow(RunRecord record,string? wire)
    {
        _run=record;_wire=wire;Title="PLC / SECS 실행 근거";Width=1160;Height=780;MinWidth=680;MinHeight=480;
        BenchDialogs.Dress(this);
        var root=new DockPanel{Margin=new Thickness(14)};root.SetResourceReference(BackgroundProperty,"Surface");
        var header=new StackPanel();header.Children.Add(new TextBlock{Text=record.Plan.Scenario.Name,FontSize=18,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,2)});
        header.Children.Add(BenchDialogs.Muted($"{record.Plan.Profile.Id} · {record.Plan.Mode.Id} · {record.Plan.Scenario.Id} · {record.StartedAt:yyyy-MM-dd HH:mm:ss zzz} · {StepText.Of(record.Verdict)}\n단계 시간은 시나리오 시작 기준, 통신 시간은 기록 파일의 시각과 첫 관측 기준. 두 시간은 서로 맞춘 값이 아님"));
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var tabs=new TabControl();
        var steps=GridOf(("단계",nameof(EvidenceStep.Number),55),("종류",nameof(EvidenceStep.Protocol),76),("내용",nameof(EvidenceStep.Title),230),
            ("방향",nameof(EvidenceStep.Direction),140),("계획(s)",nameof(EvidenceStep.PlanTime),78),("실제(s)",nameof(EvidenceStep.ActualTime),78),("사용(s)",nameof(EvidenceStep.Used),78),
            ("판정",nameof(EvidenceStep.Verdict),90),("근거",nameof(EvidenceStep.Evidence),260),("값 비교",nameof(EvidenceStep.Checks),240));
        steps.ItemsSource=UnifiedEvidence.StepRows(record);
        tabs.Items.Add(new TabItem{Header="단계 계획 / 실제",Content=steps});
        var tracePanel=new DockPanel{Margin=new Thickness(6)};
        var controls=new WrapPanel();
        var read=ReadButton;read.IsEnabled=wire is not null;read.DisabledReason=wire is null?"저장된 통신 기록 없음":null;
        read.Click+=async(_,_)=>{read.IsLoading=true;read.IsEnabled=false;try{var loaded=await Task.Run(()=>UnifiedEvidence.Read(_run.Plan,_wire!));if(_closed)return;_events=loaded.Rows;UpdateTraffic();
            _notice.Text=$"관측 {loaded.Rows.Count:N0}건 · 읽지 못한 항목 {loaded.Unread.Count}건"+(loaded.Unread.Count>0?"\n"+string.Join("\n",loaded.Unread.Take(5)):"");}
            catch(Exception error){if(!_closed)_notice.Text=error.Message;}
            finally{if(!_closed){read.IsLoading=false;read.IsEnabled=_wire is not null;}}};
        controls.Children.Add(read);controls.Children.Add(new TextBlock{Text="종류",Margin=new Thickness(12,0,0,0),VerticalAlignment=VerticalAlignment.Center});controls.Children.Add(_protocol);
        System.Windows.Automation.AutomationProperties.SetName(_protocol,"통신 종류");
        DockPanel.SetDock(controls,Dock.Top);tracePanel.Children.Add(controls);
        _notice.Text=wire is null?"이 실행의 통신 기록 없음. 관측하지 않은 신호와 통신은 추정하지 않음":"";
        _notice.Margin=new Thickness(3,4,3,6);_notice.MaxHeight=90;DockPanel.SetDock(_notice,Dock.Top);tracePanel.Children.Add(_notice);
        DockPanel.SetDock(_timeline,Dock.Top);tracePanel.Children.Add(_timeline);
        var detail=new ScrollViewer{Content=_raw,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=110};
        DockPanel.SetDock(detail,Dock.Bottom);tracePanel.Children.Add(detail);
        _traffic=GridOf(("시각",nameof(EvidenceTraffic.At),235),("관측 경과(s)",nameof(EvidenceTraffic.RelativeTime),100),("종류",nameof(EvidenceTraffic.Protocol),75),
            ("연결",nameof(EvidenceTraffic.Link),90),("보낸 쪽",nameof(EvidenceTraffic.Sender),120),("메시지 / 신호",nameof(EvidenceTraffic.Name),130),
            ("값",nameof(EvidenceTraffic.Value),250),("상태",nameof(EvidenceTraffic.Status),180),("원본 행",nameof(EvidenceTraffic.Line),75));
        _traffic.SelectionChanged+=(_,_)=>_raw.Text=_traffic.SelectedItem is EvidenceTraffic row?$"{row.Path}:{row.Line}\n{row.Raw}":"";
        tracePanel.Children.Add(_traffic);tabs.Items.Add(new TabItem{Header="PLC / SECS 통신 타임라인",Content=tracePanel});
        _protocol.SelectionChanged+=(_,_)=>UpdateTraffic();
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
    private void UpdateTraffic()
    {
        string kind=Kinds[Math.Max(0,_protocol.SelectedIndex)].Key;
        var filtered=_events.Where(row=>kind.Length==0||row.Protocol==kind).ToArray();
        _timeline.Rows=filtered;_timeline.InvalidateVisual();_traffic.ItemsSource=filtered.Take(TableLimit).ToArray();
        _raw.Text=filtered.Length>TableLimit?$"표는 처음 {TableLimit:N0}건만, 타임라인은 고른 종류 전체 표시":"";
    }
}

/// <summary>Time positions come only from decoded native trace timestamps. No extrapolation between PLC events.</summary>
internal sealed class EvidenceTimeline : FrameworkElement
{
    public IReadOnlyList<EvidenceTraffic> Rows {get;set;}=[];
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
        double width=Math.Max(1,ActualWidth-95),start=70,max=Rows.Count==0?0:Rows.Max(row=>row.RelativeTime);
        string[] lanes=["PLC","SECS","OTHER"];Brush[] colors=[.. new[]{"Nx.Accent","Nx.Purple","Nx.TextMuted"}.Select(key=>TryFindResource(key) as Brush??ink)];
        for(int lane=0;lane<lanes.Length;lane++)
        {
            double y=34+lane*34;Text(UnifiedEvidenceWindow.Kinds.First(kind=>kind.Key==lanes[lane]).Name,5,y-10);drawing.DrawLine(new Pen(border,1),new Point(start,y),new Point(start+width,y));
        }
        if(Rows.Count==0){Text("관측 기록 없음",start,12);return;}
        Text("첫 관측 +0s",start,4);Text($"+{max:0.###}s",Math.Max(start,ActualWidth-85),4);
        // Coalesce only identical screen pixels for painting efficiency; the table retains individual rows.
        var painted=new HashSet<(int Lane,int X)>();
        foreach(var row in Rows)
        {
            int lane=Array.IndexOf(lanes,row.Protocol);if(lane<0)lane=2;
            double x=start+(max==0?0:row.RelativeTime/max*width);int pixel=(int)Math.Round(x);
            if(!painted.Add((lane,pixel)))continue;
            double y=34+lane*34;drawing.DrawLine(new Pen(colors[lane],2),new Point(x,y-10),new Point(x,y+10));
        }
    }
}
