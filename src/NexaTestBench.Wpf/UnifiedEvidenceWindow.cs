using System.IO;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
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
    private readonly ComboBox _protocol=new(){ItemsSource=new[]{"ALL","PLC","SECS","OTHER"},SelectedIndex=0,Width=115};
    private bool _closed;
    private const int TableLimit=5000;
    public UnifiedEvidenceWindow(RunRecord record,string? wire)
    {
        _run=record;_wire=wire;Title="PLC / SECS 실행 시간 및 근거";Width=1160;Height=780;MinWidth=680;MinHeight=480;
        FontFamily=new FontFamily("Malgun Gothic");FontSize=13;WindowStartupLocation=WindowStartupLocation.CenterOwner;ShowInTaskbar=false;UseLayoutRounding=true;
        Resources["Surface"]=Brushes.WhiteSmoke;Resources["Panel"]=Brushes.White;Resources["Text"]=Brushes.Black;Resources["Border"]=Brushes.LightGray;
        SetResourceReference(BackgroundProperty,"Surface");SetResourceReference(ForegroundProperty,"Text");
        var root=new DockPanel{Margin=new Thickness(14)};root.SetResourceReference(BackgroundProperty,"Surface");
        var header=new StackPanel();header.Children.Add(new TextBlock{Text=record.Plan.Scenario.Name,FontSize=22,FontWeight=FontWeights.Bold});
        header.Children.Add(Label($"{record.Plan.Profile.Id} · {record.Plan.Mode.Id} · {record.Plan.Scenario.Id} · {record.StartedAt:yyyy-MM-dd HH:mm:ss zzz} · {record.Verdict}"));
        header.Children.Add(Label("단계 시간: 시나리오 내부 경과시간. 통신 시간: 기록 파일의 절대시간과 첫 관측 기준 경과시간. 두 기준을 임의로 일치시키지 않습니다."));
        DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
        var tabs=new TabControl();
        var steps=GridOf(("단계",nameof(EvidenceStep.Number),55),("종류",nameof(EvidenceStep.Protocol),76),("내용",nameof(EvidenceStep.Title),230),
            ("방향",nameof(EvidenceStep.Direction),140),("계획(s)",nameof(EvidenceStep.PlanTime),78),("실제(s)",nameof(EvidenceStep.ActualTime),78),("사용(s)",nameof(EvidenceStep.Used),78),
            ("판정",nameof(EvidenceStep.Verdict),90),("근거",nameof(EvidenceStep.Evidence),260),("값 비교",nameof(EvidenceStep.Checks),240));
        steps.ItemsSource=UnifiedEvidence.StepRows(record);
        tabs.Items.Add(new TabItem{Header="단계 계획 / 실제",Content=steps});
        var tracePanel=new DockPanel{Margin=new Thickness(6)};
        var controls=new WrapPanel();
        var read=new Button{Content="저장된 통신 기록 읽기",Padding=new Thickness(10,7,10,7),Margin=new Thickness(3),IsEnabled=wire is not null};
        read.Click+=async(_,_)=>{read.IsEnabled=false;try{var loaded=await Task.Run(()=>UnifiedEvidence.Read(_run.Plan,_wire!));if(_closed)return;_events=loaded.Rows;UpdateTraffic();
            _notice.Text=$"관측 {loaded.Rows.Count:N0}건 · 읽지 못한 항목 {loaded.Unread.Count}건"+(loaded.Unread.Count>0?"\n"+string.Join("\n",loaded.Unread.Take(5)):"");}
            catch(Exception error){if(!_closed)_notice.Text=error.Message;}
            finally{if(!_closed)read.IsEnabled=_wire is not null;}};
        controls.Children.Add(read);controls.Children.Add(Label("종류"));controls.Children.Add(_protocol);
        DockPanel.SetDock(controls,Dock.Top);tracePanel.Children.Add(controls);
        _notice.Text=wire is null?"이 실행의 저장된 통신 기록이 없습니다. 미관측 신호 또는 통신을 추정하지 않습니다.":"읽기 버튼으로 실제 저장된 기록만 불러옵니다.";
        _notice.MaxHeight=90;DockPanel.SetDock(_notice,Dock.Top);tracePanel.Children.Add(_notice);
        DockPanel.SetDock(_timeline,Dock.Top);tracePanel.Children.Add(_timeline);
        var detail=new ScrollViewer{Content=_raw,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=110};
        DockPanel.SetDock(detail,Dock.Bottom);tracePanel.Children.Add(detail);
        _traffic=GridOf(("절대시간",nameof(EvidenceTraffic.At),220),("관측 경과(s)",nameof(EvidenceTraffic.RelativeTime),100),("종류",nameof(EvidenceTraffic.Protocol),75),
            ("연결",nameof(EvidenceTraffic.Link),90),("송신/변경 주체",nameof(EvidenceTraffic.Sender),120),("메시지 / 신호",nameof(EvidenceTraffic.Name),130),
            ("값",nameof(EvidenceTraffic.Value),250),("상태",nameof(EvidenceTraffic.Status),180),("원본 행",nameof(EvidenceTraffic.Line),75));
        _traffic.SelectionChanged+=(_,_)=>_raw.Text=_traffic.SelectedItem is EvidenceTraffic row?$"{row.Path}:{row.Line}\n{row.Raw}":"";
        tracePanel.Children.Add(_traffic);tabs.Items.Add(new TabItem{Header="PLC / SECS 통신 타임라인",Content=tracePanel});
        _protocol.SelectionChanged+=(_,_)=>UpdateTraffic();
        root.Children.Add(tabs);Content=root;Closed+=(_,_)=>_closed=true;
    }
    public void MatchTheme(Window owner){foreach(string key in new[]{"Surface","Panel","Text","Border"})if(owner.TryFindResource(key) is Brush brush)Resources[key]=brush;}
    private static TextBlock Label(string text)=>new(){Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    private static DataGrid GridOf(params (string Header,string Path,double Width)[] columns)
    {
        var grid=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,CanUserAddRows=false,CanUserDeleteRows=false,
            EnableRowVirtualization=true,EnableColumnVirtualization=true,HeadersVisibility=DataGridHeadersVisibility.Column};
        foreach(var column in columns)
            grid.Columns.Add(new DataGridTextColumn{Header=column.Header,Binding=new Binding(column.Path){TargetNullValue="—"},Width=column.Width});
        return grid;
    }
    private void UpdateTraffic()
    {
        var filtered=_events.Where(row=>_protocol.SelectedItem?.ToString()=="ALL"||row.Protocol==_protocol.SelectedItem?.ToString()).ToArray();
        _timeline.Rows=filtered;_timeline.InvalidateVisual();_traffic.ItemsSource=filtered.Take(TableLimit).ToArray();
        _raw.Text=filtered.Length>TableLimit?$"표는 처음 {TableLimit:N0}건만 표시합니다. 타임라인은 관측된 전체 선택 종류를 표시합니다.":"";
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
        string[] lanes=["PLC","SECS","OTHER"];Brush[] colors=[Brushes.Teal,Brushes.SteelBlue,Brushes.Gray];
        for(int lane=0;lane<lanes.Length;lane++)
        {
            double y=34+lane*34;Text(lanes[lane],5,y-10);drawing.DrawLine(new Pen(border,1),new Point(start,y),new Point(start+width,y));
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
