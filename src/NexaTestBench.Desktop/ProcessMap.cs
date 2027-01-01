using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Media.Animation;

namespace NexaTestBench.Desktop
{
    internal sealed class ProcessMap : Canvas
    {
        internal sealed record Device(string Id,string Name,string Protocol,string Icon);
        internal sealed record Route(string Source,string Target);
        readonly Dictionary<string,Border> cards=new();
        readonly Dictionary<string,TextBlock> states=new();
        readonly Dictionary<Route,Polyline> wires=new();
        readonly List<Route> required=new();
        readonly HashSet<Route> connected=new();
        public event Action<string>? Selected;
        public event Action<string>? Hint;
        public bool Editing {get;set;}
        public bool Complete=>required.All(connected.Contains);
        string? pending;
        string? active;
        public ProcessMap()
        {
            Width=856; Height=346;
            SetResourceReference(BackgroundProperty,"Nx.Canvas");
        }
        public void Build(Device[] nodes,IEnumerable<Route> routes)
        {
            Children.Clear();cards.Clear();states.Clear();wires.Clear();connected.Clear();required.Clear();pending=active=null;
            Height=Math.Max(346,Math.Ceiling(nodes.Length/4d)*166+14);
            foreach (var node in nodes)
            {
                string id=node.Id;
                var card=new Border {Width=172,Height=114,CornerRadius=new CornerRadius(10),BorderThickness=new Thickness(1.5)};
                card.SetResourceReference(Border.BackgroundProperty,"Nx.Surface");
                card.SetResourceReference(Border.BorderBrushProperty,"Nx.BorderStrong");
                var body=new Grid{Margin=new Thickness(6)};
                card.Child=body;
                var text=new StackPanel {VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(12,0,12,0)};
                var title=new StackPanel {Orientation=Orientation.Horizontal};
                var icon=new TextBlock {Text=node.Icon,FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=21,Margin=new Thickness(0,0,7,0)};
                icon.SetResourceReference(TextBlock.ForegroundProperty,"Nx.Accent");
                title.Children.Add(icon);
                title.Children.Add(new TextBlock {Text=node.Name,FontSize=14,FontWeight=FontWeights.SemiBold,MaxWidth=106,TextTrimming=TextTrimming.CharacterEllipsis});
                text.Children.Add(title);
                var protocol=new TextBlock {Text=node.Protocol,FontSize=11,Margin=new Thickness(0,5,0,8),TextTrimming=TextTrimming.CharacterEllipsis};
                protocol.SetResourceReference(TextBlock.ForegroundProperty,"Nx.TextMuted");
                text.Children.Add(protocol);
                var state=new TextBlock {Text="○  대기",FontSize=12,TextTrimming=TextTrimming.CharacterEllipsis};
                text.Children.Add(state);
                states.Add(id,state);body.Children.Add(text);
                var handle=new Thumb {Height=10,Opacity=0.01,VerticalAlignment=VerticalAlignment.Top,Cursor=System.Windows.Input.Cursors.SizeAll};
                handle.DragDelta+=(_,e)=>{if(Editing){Move(id,GetLeft(card)+e.HorizontalChange,GetTop(card)+e.VerticalChange);Draw();}};
                body.Children.Add(handle);
                var action=new Button {Background=Brushes.Transparent,BorderThickness=new Thickness(0),Opacity=0.01,
                    ToolTip=node.Name+" • "+node.Protocol,Margin=new Thickness(0,11,0,0)};
                System.Windows.Automation.AutomationProperties.SetName(action,node.Name);
                action.Click+=(_,__)=>Pick(id);
                body.Children.Add(action);
                cards[id]=card;Children.Add(card);SetZIndex(card,2);
            }
            foreach (var edge in routes.Distinct())
            {
                if (!cards.ContainsKey(edge.Source)||!cards.ContainsKey(edge.Target)) continue;
                var wire=new Polyline {StrokeThickness=3,StrokeLineJoin=PenLineJoin.Round,ToolTip=edge.Source+" → "+edge.Target};
                wire.MouseRightButtonDown+=(_,e)=>{
                    if (!Editing) return;
                    connected.Remove(edge);pending=null;Draw();Hint?.Invoke("연결 해제 • 시작 장비와 도착 장비를 차례로 선택하세요.");e.Handled=true;
                };
                required.Add(edge);wires.Add(edge,wire);Children.Add(wire);
            }
            Reset();
        }
        void Pick(string id)
        {
            Selected?.Invoke(id);
            if (!Editing) { pending=null;return; }
            if (pending==null) {pending=id;Hint?.Invoke(id+" → 연결할 도착 장비 선택");return;}
            var edge=new Route(pending,id);
            if (required.Contains(edge)) {connected.Add(edge);Hint?.Invoke("연결됨 • "+pending+" → "+id);}
            else Hint?.Invoke("프로필에 없는 연결 방향입니다.");
            pending=null;Draw();
        }
        public void Reconnect(){pending=null;connected.UnionWith(required);Draw();}
        public void Reset()
        {
            int i=0;
            foreach (var id in cards.Keys)
            {
                int row=i/4,col=row%2==0?i%4:3-i%4;
                Move(id,20+col*214,23+row*165);i++;
            }
            pending=null;connected.UnionWith(required);Draw();
        }
        public Dictionary<string,double[]> Positions()=>cards.ToDictionary(p=>p.Key,p=>new[]{GetLeft(p.Value),GetTop(p.Value)});
        public void Restore(Dictionary<string,double[]> positions)
        {
            if (cards.Count!=positions.Count || cards.Keys.Any(id=>!positions.TryGetValue(id,out var pos)||pos==null||pos.Length!=2||
                pos.Any(v=>double.IsNaN(v)||double.IsInfinity(v)))) throw new InvalidOperationException("배치의 장비 구성이 다릅니다.");
            foreach (var p in positions) Move(p.Key,p.Value[0],p.Value[1]);
            Draw();
        }
        void Move(string id,double x,double y)
        {
            SetLeft(cards[id],Math.Max(0,Math.Min(Width-172,x)));
            SetTop(cards[id],Math.Max(0,Math.Min(Height-114,y)));
        }
        public void Status(string id,string state,string level,bool focus=true)
        {
            if (!states.TryGetValue(id,out var field)) return;
            string brush=level switch {"danger"=>"Nx.Danger","success"=>"Nx.Success","active"=>"Nx.Accent",_=>"Nx.TextMuted"};
            field.Text=(level switch {"danger"=>"!  ","success"=>"✓  ","active"=>"●  ",_=>"○  "})+state;
            field.ToolTip=state;field.SetResourceReference(TextBlock.ForegroundProperty,brush);
            cards[id].SetResourceReference(Border.BorderBrushProperty,level=="idle"?"Nx.Border":brush);
            if(focus)
            {
                var previous=active;
                active=id;
                Draw(level=="danger");
                if(previous!=null) Pulse(previous,id);
            }
        }
        public void Pulse(string from,string to)
        {
            var route=new Route(from,to);
            if(!connected.Contains(route)||!wires.TryGetValue(route,out var wire))return;
            var path=new PathGeometry();
            var figure=new PathFigure{StartPoint=wire.Points[0]};
            foreach(var point in wire.Points.Skip(1).Take(3))figure.Segments.Add(new LineSegment(point,true));
            path.Figures.Add(figure);
            var dot=new Ellipse{Width=11,Height=11,Margin=new Thickness(-5.5),IsHitTestVisible=false};
            dot.SetResourceReference(Shape.FillProperty,"Nx.Accent");
            Children.Add(dot);SetZIndex(dot,3);
            var duration=new Duration(TimeSpan.FromMilliseconds(310));
            var horizontal=new DoubleAnimationUsingPath{PathGeometry=path,Source=PathAnimationSource.X,Duration=duration};
            horizontal.Completed+=(_,__)=>Children.Remove(dot);
            dot.BeginAnimation(LeftProperty,horizontal);
            dot.BeginAnimation(TopProperty,new DoubleAnimationUsingPath{PathGeometry=path,Source=PathAnimationSource.Y,Duration=duration});
        }
        void Draw(bool failure=false)
        {
            foreach (var pair in wires)
            {
                var edge=pair.Key;var wire=pair.Value;
                var a=cards[edge.Source];var b=cards[edge.Target];
                double x=GetLeft(a)+86,y=GetTop(a)+57,u=GetLeft(b)+86,v=GetTop(b)+57;
                bool horizontal=Math.Abs(u-x)>=Math.Abs(v-y);
                int dx=horizontal?Math.Sign(u-x):0,dy=horizontal?0:Math.Sign(v-y);
                x+=86*dx;y+=57*dy;u-=86*dx;v-=57*dy;
                var points=new PointCollection {new Point(x,y)};
                if(edge.Source=="reader" && edge.Target=="plc-mock")
                {
                    x=GetLeft(a)+86;u=GetLeft(b)+86;y=GetTop(a)+57;v=GetTop(b)+57;
                    dy=Math.Max(y,v)+85<=Height?-1:1;dx=0;
                    y-=57*dy;v-=57*dy;
                    double lane=dy<0?Math.Max(y,v)+20:Math.Min(y,v)-20;
                    points[0]=new Point(x,y);points.Add(new Point(x,lane));points.Add(new Point(u,lane));
                }
                else if (horizontal){points.Add(new Point((x+u)/2,y));points.Add(new Point((x+u)/2,v));}
                else {points.Add(new Point(x,(y+v)/2));points.Add(new Point(u,(y+v)/2));}
                points.Add(new Point(u,v));points.Add(new Point(u-7*dx+4*dy,v-7*dy+4*dx));points.Add(new Point(u,v));points.Add(new Point(u-7*dx-4*dy,v-7*dy-4*dx));
                wire.Points=points;
                wire.Opacity=connected.Contains(edge)?1:0.25;
                wire.StrokeDashArray=connected.Contains(edge)?null:new DoubleCollection{2,3};
                wire.SetResourceReference(Shape.StrokeProperty,edge.Target==active?(failure?"Nx.Danger":"Nx.Accent"):"Nx.BorderStrong");
            }
        }
    }
}
