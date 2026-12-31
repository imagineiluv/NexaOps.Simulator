using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    // The desktop renderer is source linked, while this deliberately small adapter
    // carries TestBench's original index, not an independently executable graph.
    public sealed class CanvasNode
    {
        public CanvasNode(int index, string label, string type, string summary, string? cardText=null)
        {
            OriginalIndex = index;
            Label = label;
            TypeId = type;
            SummaryText = summary;
            CardText = cardText??summary;
        }

        public int OriginalIndex{get;}
        public string Id=>"step:"+OriginalIndex;
        public string Label{get;}
        public string TypeId{get;}
        public CanvasNode Type=>this;
        public string DisplayName=>CanvasGraph.NameOfType(TypeId);
        public string SummaryText{get;internal set;}
        public string Description=>Label+Environment.NewLine+SummaryText;
        public double X{get;set;}
        public double Y{get;set;}
        public IReadOnlyList<string> OutputPorts=>new[] { "out" };
        /// <summary>카드에 적는 한 줄. 전체 글(SummaryText)은 풍선 도움말과 화면 읽기 이름에 남는다.</summary>
        public string CardText{get;internal set;}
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
            r.Step.PlcItem is not null||r.Step.Signal is not null||r.Step.Off||r.Step.See?.Signals.Any()==true?(r.Kind==StepKind.Send?"plc.write":"plc.check"):
            r.Step.Message is string message&&plan is not null&&plan.Profile.Messages.TryGetValue(message,out var definition)
                ? (definition.Kind.Equals("secs",StringComparison.OrdinalIgnoreCase)?"secs":"message")+(r.Kind==StepKind.Send?".send":".receive")
                :LocalType(r.Kind),RowSummary(r),RowCardText(r))));
        /// <summary>신호도 메시지도 없는 단계의 종류.</summary>
        private static string LocalType(StepKind kind)=>kind switch
        {
            StepKind.Wait=>"delay",StepKind.Auto=>"local.check",StepKind.Manual=>"local.confirm",StepKind.Send or StepKind.Self=>"local.work",_=>"local.note"
        };
        /// <summary>카드의 배지와 화면 읽기에 쓰는 종류 이름.</summary>
        internal static string NameOfType(string type)=>type switch
        {
            "plc.write"=>"PLC 쓰기","plc.check"=>"PLC 확인","secs.send"=>"SECS 송신","secs.receive"=>"SECS 수신",
            "message.send"=>"메시지 송신","message.receive"=>"메시지 수신","message"=>"메시지","delay"=>"대기",
            "local.check"=>"자동 확인","local.confirm"=>"사람 확인","local.work"=>"처리","local.note"=>"표시",
            _=>type
        };
        /// <summary>편집 카드의 종류. 왼쪽 목록과 캔버스가 같은 이름과 색을 쓰도록 한곳에서 정한다.</summary>
        internal static string TypeOfDraft(WorkflowCard c)=>
            c.Protocol=="PLC"?(c.Kind.StartsWith("Send",StringComparison.Ordinal)?"plc.write":"plc.check"):
            c.Protocol=="SECS"?(c.Kind.StartsWith("Send",StringComparison.Ordinal)?"secs.send":"secs.receive"):
            c.Protocol=="LOCAL"?LocalType(DraftKind(c.Kind).Kind??StepKind.None):"message";
        /// <summary>편집 카드의 판정 방법. SKIP 요청은 배지로 따로 보이므로 뺀다.</summary>
        internal static string JudgeOfDraft(WorkflowCard c)=>DraftKind(c.Kind.Split(" · ")[0]).Text;
        /// <summary>편집 카드의 종류. 판정 방법 뒤에 SKIP 요청 같은 말이 붙어 있을 수 있다.</summary>
        private static (StepKind? Kind,string Text) DraftKind(string kind)
        {
            string first=kind.Split(" · ")[0],rest=kind[first.Length..];
            if(Enum.TryParse<StepKind>(first,out var known))return(known,StepText.ShortKindOf(known)+rest);
            return(null,first switch{"Hidden"=>"이 방식에서 제외","Draft"=>"초안",_=>first}+rest);
        }
        internal static string RowSummary(PlanRow row)=>$"{row.Direction} | {row.KindText}"+(row.ActualStep is null?"":" | "+row.VerdictText);
        /// <summary>카드 폭에 한 줄로 들어가는 짧은 말. 판정하지 않는 단계는 그 사실을 꼭 적는다.</summary>
        internal static string RowCardText(PlanRow row)=>$"{row.Direction} | "+row.Kind switch
        {
            StepKind.Auto=>"자동 판정",
            StepKind.Manual=>"사람 판정",
            StepKind.Send when row.Step.PlcItem is not null=>"PLC 데이터 값 쓰기 / 응답 확인",
            StepKind.Send when row.Step.Signal is not null=>"신호 변경 · 판정 없음",
            StepKind.Send when row.Step.Message is not null=>"전송 · 판정 없음",
            StepKind.Send or StepKind.Self=>"처리 · 판정 없음",
            StepKind.Wait=>"대기 · 판정 없음",
            _=>row.ActionText.Length>0?"작업 대기 · 판정 없음":"표시만 · 판정 없음"
        }+(row.Step.Skip?" · 계획 SKIP":"")+(row.ActualStep is null?"":" | "+row.VerdictText);
        internal static CanvasGraph ForDraft(IEnumerable<WorkflowCard> cards)
        {
            var all=cards.ToArray();
            return new CanvasGraph(all.Select(c=>new CanvasNode(c.Index,c.Caption,TypeOfDraft(c),
                $"{c.Direction} | {DraftKind(c.Kind).Text} | {c.Time}초")),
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
            Send=Geometry.Parse("M2,8 H14 M9,3 L14,8 L9,13"), Receive=Geometry.Parse("M14,8 H2 M7,3 L2,8 L7,13"),
            Write=Geometry.Parse("M8,2 V11 M4,7 L8,11 L12,7 M2,14 H14"), Observe=Geometry.Parse("M7,2 A5,5 0 1 1 6.99,2 M11,11 L15,15"),
            Clock=Geometry.Parse("M8,1 A7,7 0 1 1 7.99,1 Z M8,4 V8 L11,10"), Person=Geometry.Parse("M8,1.5 A3,3 0 1 1 7.99,1.5 Z M2,15 A6,6 0 0 1 14,15"),
            Work=Geometry.Parse("M8,5.5 A2.5,2.5 0 1 1 7.99,5.5 Z M8,1 V3 M8,13 V15 M1,8 H3 M13,8 H15 M3,3 L4.5,4.5 M11.5,11.5 L13,13 M13,3 L11.5,4.5 M4.5,11.5 L3,13"),
            Message=Geometry.Parse("M2,3 H14 V11 H8 L5,14 V11 H2 Z"), Note=Geometry.Parse("M8,1 A7,7 0 1 1 7.99,1 Z M8,7 V12 M8,4 V4.5");
        /// <summary>종류마다 다른 그림. 색을 구별하지 못해도 보내는 것, 받는 것, 확인하는 것이 갈린다.</summary>
        internal static Geometry OfType(string type)=>type switch
        {
            "secs.send" or "message.send"=>Send,"secs.receive" or "message.receive"=>Receive,"plc.write"=>Write,"plc.check" or "local.check"=>Observe, // 체크 표시는 합격으로 읽히므로 쓰지 않는다.
            "delay"=>Clock,"local.confirm"=>Person,"local.work"=>Work,"message"=>Message,_=>Note
        };
    }

    public sealed partial class WorkflowCanvas
    {
        private static Geometry NodeIcon(string typeId)=>CanvasIcons.OfType(typeId);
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
}
