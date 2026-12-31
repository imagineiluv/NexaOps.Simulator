using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public abstract class PlanChart : FrameworkElement
    {
        public static readonly DependencyProperty PlanProperty = DependencyProperty.Register(nameof(Plan), typeof(ScenarioPlan), typeof(PlanChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty RowsProperty = DependencyProperty.Register(nameof(Rows), typeof(IReadOnlyList<PlanRow>), typeof(PlanChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender));
        public static readonly DependencyProperty SelectedRowProperty = DependencyProperty.Register(nameof(SelectedRow), typeof(PlanRow), typeof(PlanChart),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
                (source,e)=>
                {
                    // 그림에는 줄마다 요소가 없으므로 고른 단계를 차트의 상태로 읽어 준다.
                    AutomationProperties.SetItemStatus(source,(e.NewValue as PlanRow)?.Caption??"");
                    if(source is SequenceChart chart && e.NewValue is PlanRow row)chart.Reveal(row);
                }));

        public ScenarioPlan? Plan { get => (ScenarioPlan?)GetValue(PlanProperty); set => SetValue(PlanProperty, value); }
        public IReadOnlyList<PlanRow> Rows { get => (IReadOnlyList<PlanRow>?)GetValue(RowsProperty) ?? Array.Empty<PlanRow>(); set => SetValue(RowsProperty, value); }
        public PlanRow? SelectedRow { get => (PlanRow?)GetValue(SelectedRowProperty); set => SetValue(SelectedRowProperty, value); }
        protected Brush Ink => TryFindResource("Text") as Brush ?? Brushes.Black;
        protected Brush Line => TryFindResource("Border") as Brush ?? Brushes.LightGray;
        protected Brush Accent => TryFindResource("Accent") as Brush ?? Brushes.SteelBlue;
        protected Brush Surface => TryFindResource("Panel") as Brush ?? Brushes.White;
        // 판정과 표시선의 색도 테마에서 가져온다. 정해 둔 색은 밝은 화면이나 어두운 화면 가운데 한쪽에서 흐려진다.
        protected Brush Good => TryFindResource("Nx.Success") as Brush ?? Brushes.DarkGreen;
        protected Brush Bad => TryFindResource("Nx.Danger") as Brush ?? Brushes.DarkRed;
        protected Brush Marker => TryFindResource("Nx.Warning") as Brush ?? Brushes.SaddleBrown;
        protected Brush Quiet => TryFindResource("Nx.TextMuted") as Brush ?? Brushes.DimGray;

        protected void Label(DrawingContext dc, string text, Point at, Brush? brush = null, double size = 12, double width = 400, bool center=false)
        {
            var display = new FormattedText(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                new Typeface("Malgun Gothic"), size, brush ?? Ink, VisualTreeHelper.GetDpi(this).PixelsPerDip)
            { TextAlignment=center?TextAlignment.Center:TextAlignment.Left, MaxTextWidth = Math.Max(1, width), MaxLineCount = 1, Trimming = TextTrimming.CharacterEllipsis };
            dc.DrawText(display, at);
        }
    }

    /// <summary>참여자 사이의 흐름. 아래로 내려도 참여자 이름은 위에 남고, 방향키로 단계를 옮긴다.</summary>
    public sealed class SequenceChart : PlanChart
    {
        private const double Header = 52, RowHeight = 45, Side = 68;
        /// <summary>고른 줄의 바탕. 더 진하면 그 위의 판정 글자가 흐려져서, 고른 줄은 왼쪽의 막대로 알린다.</summary>
        internal const double HighlightOpacity = .06;
        private readonly DrawingVisual _head = new();
        private ScrollViewer? _viewport;

        public SequenceChart()
        {
            AddVisualChild(_head);
            // 전체를 두르는 기본 초점 표시 대신 고른 줄을 두른다.
            Focusable = true;
            FocusVisualStyle = null;
            IsKeyboardFocusedChanged += (_, _) => InvalidateVisual();
            _ = new HoverTip(this, TextAt);
        }

        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => index == 0 ? _head : throw new ArgumentOutOfRangeException(nameof(index));

        /// <summary>지금 보이는 맨 위. 참여자 이름은 여기에 그린다.</summary>
        internal double HeaderTop => Bcl.Clamp(_viewport?.VerticalOffset ?? 0, 0, Math.Max(0, ActualHeight - Header));
        private double LaneWidth => Math.Max(30, (ActualWidth - Side * 2) / Math.Max(1, Plan?.Participants.Count ?? 1));

        private void Follow()
        {
            DependencyObject? above = VisualTreeHelper.GetParent(this);
            while (above is not null and not ScrollViewer) above = VisualTreeHelper.GetParent(above);
            if (!ReferenceEquals(above, _viewport))
            {
                if (_viewport is not null) _viewport.ScrollChanged -= Scrolled;
                _viewport = above as ScrollViewer;
                if (_viewport is not null) _viewport.ScrollChanged += Scrolled;
            }
            _head.Offset = new Vector(0, HeaderTop);
        }

        private void Scrolled(object sender, ScrollChangedEventArgs e) => _head.Offset = new Vector(0, HeaderTop);

        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Max(440, double.IsInfinity(availableSize.Width) ? 620 : availableSize.Width), Math.Max(Header + Rows.Count * RowHeight, 240));

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            dc.DrawRectangle(Surface, null, new Rect(RenderSize));
            Follow();
            using DrawingContext head = _head.RenderOpen();
            if (Plan is null) return;
            var participants = Plan.Participants;
            if (participants.Count == 0) return;
            double laneWidth = LaneWidth;
            var positions=participants.Select((part,index)=>(part.Id,index)).ToDictionary(item=>item.Id,item=>item.index);
            double X(string? id) => Side + (positions.GetValueOrDefault(id??"") + .5) * laneWidth;
            var thin = new Pen(Line, 1);
            head.DrawRectangle(Surface, null, new Rect(0, 0, ActualWidth, Header));
            head.DrawLine(thin, new Point(0, Header), new Point(ActualWidth, Header));
            if (IsKeyboardFocused && SelectedRow is null) head.DrawRectangle(null, new Pen(Accent, 2), new Rect(1, 1, Math.Max(0, ActualWidth - 2), Header - 2));
            foreach (Participant participant in participants)
            {
                double x = X(participant.Id);
                Label(head, participant.Name, new Point(x-laneWidth*.45, 8), Ink, 13, laneWidth*.9,center:true);
                Label(head, RoleOf(participant), new Point(x-laneWidth*.45, 28), Quiet, 11, laneWidth*.9,center:true);
                dc.DrawLine(new Pen(Line, 1) { DashStyle = DashStyles.Dash }, new Point(x, Header), new Point(x, Header+Rows.Count*RowHeight));
            }
            foreach (PlanRow row in Rows)
            {
                double y = Header + (row.Number - 1) * RowHeight;
                if (SelectedRow?.Index == row.Index)
                {
                    var highlight = Accent.Clone(); highlight.Opacity = HighlightOpacity;
                    dc.DrawRectangle(highlight, null, new Rect(0,y,ActualWidth,RowHeight));
                    dc.DrawRectangle(Accent, null, new Rect(0,y,3,RowHeight));
                }
                dc.DrawLine(thin, new Point(0,y+RowHeight), new Point(ActualWidth,y+RowHeight));
                Label(dc, $"{row.Number} {row.Time:0.0}초", new Point(4,y+12), Ink, 11, Side-5);
                Brush color = row.Verdict == "Fail" ? Bad : row.Verdict == "Pass" ? Good : Accent;
                if (row.Step.At is string actor)
                {
                    double x = X(actor);
                    dc.DrawRoundedRectangle(Surface, new Pen(color,1.3), new Rect(x-laneWidth*.43,y+5,laneWidth*.86,31),4,4);
                    Label(dc,row.Description,new Point(x-laneWidth*.4,y+13),Ink,12,laneWidth*.8);
                }
                else
                {
                    double from = X(row.Step.From), to = X(row.Step.To);
                    double left = Math.Min(from,to), right = Math.Max(from,to);
                    var arrow = new Pen(color,1.6) { DashStyle = row.Step.Reply || row.Step.Wait ? DashStyles.Dash : DashStyles.Solid };
                    dc.DrawLine(arrow,new Point(from,y+31),new Point(to,y+31));
                    DrawArrow(dc,color,to,y+31,Math.Sign(to-from));
                    if (row.Step.Both) DrawArrow(dc,color,from,y+31,Math.Sign(from-to));
                    Label(dc,row.Description,new Point(left+4,y+6),Ink,12,Math.Max(1,right-left-8));
                }
                bool judged = row.VerdictText.Length > 0;
                if (IsKeyboardFocused && SelectedRow?.Index == row.Index)
                    dc.DrawRectangle(null, new Pen(Accent, 2), new Rect(1, y + 1, Math.Max(0, ActualWidth - 2), RowHeight - 2));
                Label(dc,judged ? row.VerdictText : row.Limit,new Point(ActualWidth-Side,y+12),judged && row.Verdict is "Pass" or "Fail" ? color : Quiet,11,Side-4);
            }
        }

        private string RoleOf(Participant participant) => Plan!.Mode.Target.Contains(participant.Id) ? "시험 대상" : "테스터";

        /// <summary>그 자리의 풍선 도움말. 칸이 좁아 잘린 이름과 설명을 모두 적는다.</summary>
        internal string? TextAt(Point at)
        {
            if (Plan is null || at.X < 0 || at.X > ActualWidth) return null;
            if (at.Y < HeaderTop + Header)
            {
                int lane = (int)Math.Floor((at.X - Side) / LaneWidth);
                return at.Y >= HeaderTop && lane >= 0 && lane < Plan.Participants.Count
                    ? $"{Plan.Participants[lane].Name} · {RoleOf(Plan.Participants[lane])}" + (Plan.Participants[lane].Sub is { Length: > 0 } sub ? $"\n{sub}" : "") : null;
            }
            if (RowAt(at) is not { } row) return null;
            var lines = new List<string> { row.Caption, $"{row.Direction} · {row.KindText}", row.Step.Text };
            if (row.Limit.Length > 0) lines.Add($"제한 시간: {row.Limit}");
            if (row.VerdictText.Length > 0) lines.Add($"결과: {row.VerdictText}");
            return string.Join("\n", lines.Where(line => !string.IsNullOrWhiteSpace(line)).Distinct());
        }

        private PlanRow? RowAt(Point at)
        {
            int row = (int)Math.Floor((at.Y - Header) / RowHeight);
            return at.Y >= HeaderTop + Header && row >= 0 && row < Rows.Count ? Rows[row] : null;
        }

        private static void DrawArrow(DrawingContext dc, Brush color, double x,double y,int sign)
        {
            double tail = x-sign*8;
            dc.DrawLine(new Pen(color,1.6),new Point(tail,y-4),new Point(x,y));
            dc.DrawLine(new Pen(color,1.6),new Point(tail,y+4),new Point(x,y));
        }

        /// <summary>한 줄을 보일 때 필요한 자리. 위에 남는 참여자 이름이 줄을 가리지 않게 그만큼 위까지 넣는다.</summary>
        internal Rect PlaceOf(PlanRow row) => new(0, (row.Number - 1) * RowHeight, ActualWidth, Header + RowHeight);

        internal void Reveal(PlanRow row)
        {
            if(IsLoaded)BringIntoView(PlaceOf(row));
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            base.OnMouseLeftButtonDown(e);
            Focus();
            if (RowAt(e.GetPosition(this)) is { } row) SetCurrentValue(SelectedRowProperty,row);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            // 시험하는 동안에는 마우스와 같이 키로도 바꾸지 않는다.
            if (e.Handled || !IsHitTestVisible || Keyboard.Modifiers != ModifierKeys.None || Next(e.Key) is not { } row) return;
            SetCurrentValue(SelectedRowProperty, row);
            e.Handled = true;
        }

        /// <summary>키를 눌렀을 때 고를 줄. 옮기는 키가 아니면 null.</summary>
        internal PlanRow? Next(Key key)
        {
            if (Rows.Count == 0) return null;
            int now = Rows.ToList().FindIndex(row => row.Index == SelectedRow?.Index);
            int page = Math.Max(1, (int)(((_viewport?.ViewportHeight ?? 0) - Header) / RowHeight) - 1);
            int? next = key switch
            {
                Key.Down => now + 1, Key.Up => now < 0 ? 0 : now - 1, Key.PageDown => now + page, Key.PageUp => now - page,
                Key.Home => 0, Key.End => Rows.Count - 1, _ => null,
            };
            return next is int to ? Rows[Bcl.Clamp(to, 0, Rows.Count - 1)] : null;
        }
    }


    public sealed record SignalTransition(string Signal,double Time,bool On,bool Observed);
    public sealed class SignalChart : PlanChart
    {
        private const double Left = 130, Header = 32, Track = 36;
        protected override Size MeasureOverride(Size availableSize) =>
            new(Math.Max(440,double.IsInfinity(availableSize.Width)?620:availableSize.Width),
                Math.Max(120,Header+(Plan?.Scenario.Wave?.Count ?? 0)*Track+22+(Plan?.Scenario.Timers.Count()??0)*20));

        /// <summary>Planned transitions and individually confirmed recorded points. Missing or unobserved values are never promoted into observed points.</summary>
        internal static IReadOnlyList<SignalTransition> Transitions(ScenarioPlan plan,IReadOnlyList<PlanRow> rows)
        {
            var transitions=new List<SignalTransition>();
            var names=plan.Scenario.Wave??Array.Empty<string>();
            foreach(var row in rows)
            {
                if(row.Step.Off)
                {
                    foreach(string signal in names)
                    {
                        transitions.Add(new(signal,row.Step.Time,false,false));
                        var check=row.ActualStep?.Checks.FirstOrDefault(check=>check.Name==$"{signal} {plan.Profile.Signals[signal]}" &&
                            check.Actual=="OFF" && check.State==ValueState.Same);
                        if(check is not null && row.ActualStep is {Missed:false,Result:StepResult.Pass} actual)
                            transitions.Add(new(signal,actual.Time,false,true));
                    }
                }
                else if(row.Step.Signal is string signal && names.Contains(signal))
                {
                    bool on=row.Step.On==true;
                    transitions.Add(new(signal,row.Step.Time,on,false));
                    if(row.ActualStep is {Missed:false,Result:StepResult.Done or StepResult.Pass} actual)
                        transitions.Add(new(signal,actual.Time,on,true));
                }
            }
            return transitions;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);dc.DrawRectangle(Surface,null,new Rect(RenderSize));
            bool recorded=Rows.Any(row=>row.ActualStep is not null);
            Label(dc,recorded?"PLC 신호 · 점선=예상, ●=확인한 시점 (미관측은 ?)":"PLC 신호 타이밍 · 미리보기",new Point(8,4),Ink,13,ActualWidth-12);
            if (Plan?.Scenario.Wave is not { Count: > 0 } signals) { Label(dc,"신호 차트 없음",new Point(12,35),Ink); return; }
            var changes=Transitions(Plan,Rows);
            double end=Math.Max(1,Rows.SelectMany(row=>new[]{row.Step.Time,row.Time}).DefaultIfEmpty(1).Max());
            double width=Math.Max(1,ActualWidth-Left-22);
            double X(double time)=>Left+Bcl.Clamp(time/end,0,1)*width;
            double bottom=Header+signals.Count*Track;
            var guide=new Pen(Line,1);
            for(int i=0;i<=4;i++)
            {
                double x=X(end*i/4);
                dc.DrawLine(guide,new Point(x,Header),new Point(x,bottom));
                Label(dc,$"{end*i/4:0.#}초",new Point(x-30,bottom),Ink,10,60,center:true);
            }
            for(int i=0;i<signals.Count;i++)
            {
                string signal=signals[i]; double top=Header+i*Track;
                Label(dc,$"{signal} {Plan.Profile.Signals[signal]}",new Point(5,top+5),Ink,11,Left-8);
                bool on=Plan.Profile.SignalsOn.Contains(signal);
                double Y(bool value)=>top+(value?5:24);
                double last=Left;
                foreach(var transition in changes.Where(change=>change.Signal==signal&&!change.Observed).OrderBy(change=>change.Time))
                {
                    double x=X(transition.Time);
                    bool reached=!recorded && transition.Time<=(SelectedRow?.Step.Time??-1);
                    var line=new Pen(Accent,reached?2:1){DashStyle=reached?DashStyles.Solid:DashStyles.Dash};
                    dc.DrawLine(line,new Point(last,Y(on)),new Point(x,Y(on)));
                    dc.DrawLine(line,new Point(x,Y(on)),new Point(x,Y(transition.On)));
                    on=transition.On;last=x;
                }
                dc.DrawLine(new Pen(Accent,1){DashStyle=DashStyles.Dash},new Point(last,Y(on)),new Point(X(end),Y(on)));
                if(recorded)
                {
                    Label(dc,"?",new Point(Left+2,top+7),Ink,12,20);
                    foreach(var actual in changes.Where(change=>change.Signal==signal&&change.Observed))
                    {
                        double x=X(actual.Time);
                        dc.DrawEllipse(Good,new Pen(Ink,1),new Point(x,Y(actual.On)),4,4);
                        Label(dc,actual.On?"ON":"OFF",new Point(x+6,Y(actual.On)-8),Ink,10,40);
                    }
                }
            }
            if(SelectedRow is { } selected)
                dc.DrawLine(new Pen(Marker,1.5),new Point(X(selected.Time),Header),new Point(X(selected.Time),bottom));
            int timer=0;
            foreach(var interval in Plan.Scenario.Timers)
            {
                var start=Rows.FirstOrDefault(row=>row.Index==interval.From);
                var finish=Rows.FirstOrDefault(row=>row.Index==interval.To);
                if(start is null||finish is null)continue;
                bool actual=start.ActualStep is {Missed:false} && finish.ActualStep is {Missed:false};
                double a=X(actual?start.Time:start.Step.Time), b=X(actual?finish.Time:finish.Step.Time);
                double y=bottom+25+timer++*20;
                var pen=new Pen(Accent,1){DashStyle=actual?DashStyles.Solid:DashStyles.Dash};
                dc.DrawLine(pen,new Point(a,y),new Point(b,y));
                dc.DrawLine(pen,new Point(a,y-4),new Point(a,y+4));dc.DrawLine(pen,new Point(b,y-4),new Point(b,y+4));
                Label(dc,$"{interval.Name} {(actual?finish.Time-start.Time:finish.Step.Time-start.Step.Time):0.0}초",new Point(a+3,y-15),Ink,10,120);
            }
        }
    }
}
