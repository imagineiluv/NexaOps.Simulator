using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Input;
using System.Windows.Shapes;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

// The desktop renderer is source linked, while this deliberately small adapter
// carries TestBench's original index, not an independently executable graph.
public sealed class CanvasNode(int index,string label,string type,string summary,string? cardText=null)
{
    public int OriginalIndex{get;}=index;
    public string Id=>"step:"+OriginalIndex;
    public string Label{get;}=label;
    public string TypeId{get;}=type;
    public CanvasNode Type=>this;
    public string DisplayName=>TypeId;
    public string SummaryText{get;internal set;}=summary;
    public string Description=>Label+Environment.NewLine+SummaryText;
    public double X{get;set;}
    public double Y{get;set;}
    public IReadOnlyList<string> OutputPorts=>["out"];
    /// <summary>카드에 적는 한 줄. 전체 글(SummaryText)은 풍선 도움말과 화면 읽기 이름에 남는다.</summary>
    public string CardText{get;internal set;}=cardText??summary;
    public string Summary()=>CardText;
    public string GetText(string key)=>""; // no inferred countdown
}
public sealed record CanvasEdge(string FromNode,string ToNode,string FromPort="out");
public sealed record CanvasWarning(string NodeId,string Message);

public sealed class CanvasGraph
{
    public IReadOnlyList<CanvasNode> Nodes{get;}
    public IReadOnlyList<CanvasEdge> Edges{get;}
    private readonly Dictionary<string,CanvasNode> _index;
    public CanvasNode? FindNode(string id)=>_index.TryGetValue(id,out var node)?node:null;
    private CanvasGraph(IEnumerable<CanvasNode> nodes,int columns=3,ISet<int>? omitFromEdges=null)
    {
        Nodes=nodes.ToArray();_index=Nodes.ToDictionary(n=>n.Id,StringComparer.Ordinal);
        for(int i=0;i<Nodes.Count;i++)
        {Nodes[i].X=30+(i%columns)*270;Nodes[i].Y=35+(i/columns)*150;}
        var linked=Nodes.Where(n=>omitFromEdges?.Contains(n.OriginalIndex)!=true).ToArray();
        Edges=linked.Zip(linked.Skip(1),(a,b)=>new CanvasEdge(a.Id,b.Id)).ToArray();
    }
    internal static CanvasGraph ForRows(IEnumerable<PlanRow> rows,ScenarioPlan? plan)=>new(rows.Select(r=>new CanvasNode(r.Index,r.Caption,
        r.Step.Signal is not null||r.Step.Off||r.Step.See?.Signals.Any()==true?(r.Kind==StepKind.Send?"plc.write":"plc.check"):
        r.Step.Message is string message&&plan?.Profile.Messages.TryGetValue(message,out var definition)==true
            ? (definition.Kind.Equals("secs",StringComparison.OrdinalIgnoreCase)?"secs":"message")+(r.Kind==StepKind.Send?".send":".receive")
            :r.Kind==StepKind.Wait?"delay":"local",RowSummary(r),RowCardText(r))));
    internal static string RowSummary(PlanRow row)=>$"{row.Direction} | {row.KindText}"+(row.ActualStep is null?"":" | "+row.VerdictText);
    /// <summary>카드 폭에 한 줄로 들어가는 짧은 말. 판정하지 않는 단계는 그 사실을 꼭 적는다.</summary>
    internal static string RowCardText(PlanRow row)=>$"{row.Direction} | "+row.Kind switch
    {
        StepKind.Auto=>"자동 판정",
        StepKind.Manual=>"사람 판정",
        StepKind.Send when row.Step.Signal is not null=>"신호 변경 · 판정 없음",
        StepKind.Send when row.Step.Message is not null=>"전송 · 판정 없음",
        StepKind.Send or StepKind.Self=>"처리 · 판정 없음",
        StepKind.Wait=>"대기 · 판정 없음",
        _=>row.ActionText.Length>0?"작업 대기 · 판정 없음":"표시만 · 판정 없음"
    }+(row.Step.Skip?" · 계획 SKIP":"")+(row.ActualStep is null?"":" | "+row.VerdictText);
    internal static CanvasGraph ForDraft(IEnumerable<WorkflowCard> cards)
    {
        var all=cards.ToArray();
        return new CanvasGraph(all.Select(c=>new CanvasNode(c.Index,c.Caption,
            c.Protocol=="PLC"?(c.Kind.StartsWith("Send",StringComparison.Ordinal)?"plc.write":"plc.check"):
            c.Protocol=="SECS"?(c.Kind.StartsWith("Send",StringComparison.Ordinal)?"secs.send":"secs.receive"):
            c.Protocol=="LOCAL"?"local":"message",
            $"{c.Direction} | {c.Kind} | {c.Time}")),
            2,all.Where(c=>c.Included==false).Select(c=>c.Index).ToHashSet());
    }
}

// The shared canvas draws these native vector icons on TestBench cards; buttons use the widget library's icons.
internal sealed class CanvasIcon:ContentControl
{
    private readonly System.Windows.Shapes.Path _path=new(){Stretch=Stretch.Uniform,StrokeThickness=1.8};
    public CanvasIcon(){Content=_path;_path.SetBinding(Shape.StrokeProperty,new System.Windows.Data.Binding(nameof(Foreground)){Source=this});}
    public Geometry Data{get=>_path.Data;set=>_path.Data=value;}
    public double Size{get=>Width;set{Width=value;Height=value;}}
}
internal static class CanvasIcons
{
    internal static readonly Geometry Success=Geometry.Parse("M2,8 L6,12 L14,3"), Warning=Geometry.Parse("M8,1 L15,14 L1,14 Z M8,5 L8,9 M8,11 L8,12"), Danger=Geometry.Parse("M2,2 L14,14 M14,2 L2,14"),
        Observe=Geometry.Parse("M7,2 A5,5 0 1 1 6.99,2 M11,11 L15,15"), Play=Geometry.Parse("M4,2 L14,8 L4,14 Z"), Edit=Geometry.Parse("M2,13 L5,13 L14,4 L11,1 L2,10 Z");
}

public sealed partial class WorkflowCanvas
{
    private static Geometry NodeIcon(string typeId)=>typeId is "secs.send" or "plc.write"?CanvasIcons.Play:typeId is "secs.receive" or "plc.check"?CanvasIcons.Observe:CanvasIcons.Edit;
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if(!e.Handled&&Keyboard.Modifiers==ModifierKeys.None&&MoveSelection(e.Key))e.Handled=true;
    }
    internal bool MoveSelection(Key key)
    {
        if(!IsHitTestVisible||Model?.Nodes is not { Count:>0 } nodes)return false;
        if(key is not (Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))return false;
        int current=nodes.ToList().FindIndex(n=>n.Id==SelectedNodeId);
        int next=key switch{Key.Home=>0,Key.End=>nodes.Count-1,Key.Left or Key.Up=>Math.Max(0,current-1),_=>Math.Min(nodes.Count-1,current+1)};
        Select(nodes[next].Id);
        if(IsLoaded)ScrollToNode(nodes[next].Id);
        return true;
    }
    internal NodeVisualState ObservedState(string id)=>_states.TryGetValue(id,out var state)?state:NodeVisualState.None;
    internal void ApplyObservedRows(IEnumerable<PlanRow> rows,int? currentIndex)
    {
        _states.Clear();_ports.Clear();_startedAt.Clear();
        foreach(var row in rows)
        {
            if(Model?.FindNode("step:"+row.Index) is { } node){node.SummaryText=CanvasGraph.RowSummary(row);node.CardText=CanvasGraph.RowCardText(row);}
            if(row.ActualStep is { } actual)
                _states["step:"+row.Index]=actual.Result switch
                {
                    StepResult.Pass=>NodeVisualState.Succeeded,
                    StepResult.Fail=>NodeVisualState.Failed,
                    StepResult.Unchecked or StepResult.Stopped=>NodeVisualState.Warning,
                    _=>NodeVisualState.None
                };
            else if(currentIndex==row.Index)_states["step:"+row.Index]=NodeVisualState.Running;
        }
        Redraw();
    }
}
