using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;
#if TESTBENCH_CANVAS
using NexaEmulator.Workflows;
using NodeModel = NexaTestBench.Desktop.CanvasNode;
using EdgeModel = NexaTestBench.Desktop.CanvasEdge;
using WorkflowModel = NexaTestBench.Desktop.CanvasGraph;
using TagProblem = NexaTestBench.Desktop.CanvasWarning;
using IconWidget = NexaTestBench.Desktop.CanvasIcon;
using Icons = NexaTestBench.Desktop.CanvasIcons;

namespace NexaTestBench.Desktop
#elif SECS_CANVAS
using NexaFramework.Design.Wpf;
using NodeModel = NexaSimulator.Desktop.Controls.ScenarioNode;
using EdgeModel = NexaSimulator.Desktop.Controls.ScenarioEdge;
using WorkflowModel = NexaSimulator.Desktop.Controls.ScenarioGraph;
using TagProblem = NexaSimulator.Desktop.Controls.ScenarioWarning;

namespace NexaSimulator.Desktop.Controls
#else
using NexaFramework.Design.Wpf;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Workflows;

namespace NexaEmulator.Desktop.Controls
#endif
{
    public enum NodeVisualState
    {
        None,
        Running,
        Succeeded,
        /// <summary>끝났지만 기다리던 것이 오지 않았다(시간 초과).</summary>
        Warning,
        Failed,
    }

    /// <summary>
    /// 워크플로우를 카드와 곡선으로 그린다. 카드를 끌어 옮기고, 눌러 고른다.
    /// 실행 중에는 노드 상태와 지나간 연결을 색으로, 기다리는 노드는 남은 시간을 막대로 보인다.
    /// 색은 화면 테마(Nx.* 리소스)에서 가져오므로 테마를 바꾸면 <see cref="Redraw"/>를 부른다.
    /// </summary>
    public sealed partial class WorkflowCanvas : Canvas
    {
        #if TESTBENCH_CANVAS
        public const double NodeWidth = 238;
#else
        public const double NodeWidth = 210;
#endif

        /// <summary>노드 카드 높이. 요약 두 줄, 또는 요약 한 줄 + 남은 시간 막대가 들어간다.</summary>
        #if TESTBENCH_CANVAS
        public const double NodeHeight = 112;
#else
        public const double NodeHeight = 96;
#endif

        /// <summary>노드 카드 높이(지금은 모두 같다).</summary>
        public static double HeightOf(NodeModel node) => NodeHeight;

        private const double MinZoom = 0.4;
        private const double MaxZoom = 2.0;

        private readonly Dictionary<string, NodeVisualState> _states = new Dictionary<string, NodeVisualState>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _ports = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTimeOffset> _startedAt = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
        private IReadOnlyDictionary<string, IReadOnlyList<string>> _warnings = new Dictionary<string, IReadOnlyList<string>>();
        private readonly List<Progress> _progress = new List<Progress>();
        private readonly DispatcherTimer _tick = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
        private readonly ScaleTransform _scale = new ScaleTransform(1, 1);
        private WorkflowModel? _model;
        private string? _selected;
        private string? _dragging;
        private Point _dragOffset;
        private Size _viewport;
#if TESTBENCH_CANVAS
        private const int VirtualThreshold=200;
        private const double ViewOverscan=240;
        private Rect _realizedBounds=Rect.Empty;
        private ScrollViewer? _viewportScroller;
        private bool _viewportRefreshQueued;
        public bool UsesViewportVirtualization=>_model?.Nodes.Count>VirtualThreshold;
#endif

        public WorkflowCanvas()
        {
            ClipToBounds = true;
            Focusable = true;
            FocusVisualStyle = null;
            LayoutTransform = _scale;
            _tick.Tick += (s, e) => UpdateProgress();
#if TESTBENCH_CANVAS
            Loaded+=(_,_)=>{if(UsesViewportVirtualization){AttachViewport();Redraw();}};
            Unloaded+=(_,_)=>{DetachViewport();if(UsesViewportVirtualization)_tick.Stop();};
#endif
            // 노드 카드는 누름을 스스로 처리하므로, 여기 오는 것은 빈 곳·연결선이다. 끌면 화면을 옮기고, 끌지 않고 떼면 고른 것을 푼다.
            MouseLeftButtonDown += (s, e) =>
            {
                // 먼저 포커스를 옮겨 오른쪽 칸 글 상자의 입력을 지금 고른 노드에 넣게 한다.
                Focus();
                BeginPan(e, MouseButton.Left, e.OriginalSource == this);
                e.Handled = true;
            };
        }

        /// <summary>고른 노드가 바뀌었다(null이면 고른 것 없음).</summary>
        public event EventHandler<string?>? SelectionChanged;

        /// <summary>노드를 끌어 옮겼다(모델의 X, Y가 바뀌었다).</summary>
        public event EventHandler? NodeMoved;

        public event EventHandler? ZoomChanged;

        public WorkflowModel? Model
        {
            get => _model;
            set
            {
                _model = value;
#if TESTBENCH_CANVAS
                _realizedBounds=Rect.Empty;
                if(UsesViewportVirtualization)
                {
                    const string hint="대형 워크플로우: 화면 주변만 표시 · 전체 단계와 연결 순서 유지 · 연결선 경로 단순화";
                    ToolTip=hint;AutomationProperties.SetHelpText(this,hint);
                }
                else {DetachViewport();ClearValue(ToolTipProperty);AutomationProperties.SetHelpText(this,"");}
#endif
                _selected = null;
                _warnings = new Dictionary<string, IReadOnlyList<string>>();
                _states.Clear();
                _ports.Clear();
                _startedAt.Clear();
                Redraw();
            }
        }

        public string? SelectedNodeId => _selected;

        public double Zoom
        {
            get => _scale.ScaleX;
            set
            {
                var zoom = Math.Max(MinZoom, Math.Min(MaxZoom, Math.Round(value, 2)));
                if (Math.Abs(zoom - _scale.ScaleX) < 0.001) return;
                _scale.ScaleX = zoom;
                _scale.ScaleY = zoom;
                UpdateSize();
#if TESTBENCH_CANVAS
                if(UsesViewportVirtualization)
                {
                    _realizedBounds=Rect.Empty;
                    if(_viewportScroller is not null)QueueViewportRefresh();else Redraw();
                }
#endif
                ZoomChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>캔버스를 담은 스크롤 영역 크기. 점 배경이 영역을 다 채우게 한다.</summary>
        public Size Viewport
        {
            get => _viewport;
            set
            {
                _viewport = value;
#if TESTBENCH_CANVAS
                if(UsesViewportVirtualization){Redraw();return;}
#endif
                UpdateSize();
            }
        }

        public void Select(string? nodeId)
        {
            if (_selected == nodeId) return;
            _selected = nodeId;
            Redraw();
            SelectionChanged?.Invoke(this, nodeId);
        }

        /// <summary>
        /// 메뉴를 연 카드의 노드를 먼저 고른다(메뉴가 그 노드에 쓴다). 단추를 누를 때 고르면 카드를 새로 그리므로,
        /// 뗄 때 메뉴를 열 카드가 이미 없어져 메뉴가 열리지 않는다.
        /// </summary>
        protected override void OnContextMenuOpening(ContextMenuEventArgs e)
        {
            var at = e.OriginalSource as DependencyObject;
            while (at != null && !(at is NodeCard) && at != this)
            {
                at = at is Visual ? VisualTreeHelper.GetParent(at) : LogicalTreeHelper.GetParent(at);
            }

            // 먼저 포커스를 옮겨 오른쪽 칸 글 상자의 입력을 지금 고른 노드에 넣게 한다.
            Focus();
            if (at is NodeCard card) Select(card.NodeId);
            base.OnContextMenuOpening(e);
        }

        /// <summary>노드 카드가 둘러싼 ScrollViewer 안에 보이도록 스크롤한다. 크기가 바뀐 뒤에 해야 해서 한 박자 늦춘다.</summary>
        public void ScrollToNode(string nodeId)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                var node = _model?.Nodes.FirstOrDefault(n => n.Id == nodeId);
                if (node is null) return;
#if TESTBENCH_CANVAS
                if(UsesViewportVirtualization&&Scroller is { } scroll)
                {
                    // Pixel offsets are in scaled layout coordinates. Navigation works without a realized card.
                    double left=Math.Max(0,node.X-40)*Zoom,top=Math.Max(0,node.Y-40)*Zoom;
                    double right=(node.X+NodeWidth+40)*Zoom,bottom=(node.Y+NodeHeight+40)*Zoom;
                    if(left<scroll.HorizontalOffset||right>scroll.HorizontalOffset+scroll.ViewportWidth)
                        scroll.ScrollToHorizontalOffset(left);
                    if(top<scroll.VerticalOffset||bottom>scroll.VerticalOffset+scroll.ViewportHeight)
                        scroll.ScrollToVerticalOffset(top);
                    QueueViewportRefresh();return;
                }
#endif
                BringIntoView(new Rect(Math.Max(0, node.X - 40), Math.Max(0, node.Y - 40), NodeWidth + 80, NodeHeight + 80));
            }), DispatcherPriority.Loaded);
        }

        /// <summary>노드 상태를 바꾼다. <paramref name="port"/>는 끝난 노드가 나간 포트, <paramref name="at"/>은 상태가 바뀐 시각.</summary>
        public void SetNodeState(string nodeId, NodeVisualState state, string? port = null, DateTimeOffset? at = null)
        {
            _states[nodeId] = state;
            if (state == NodeVisualState.Running)
            {
                _startedAt[nodeId] = at ?? DateTimeOffset.Now;
                _ports.Remove(nodeId);
            }
            else
            {
                _startedAt.Remove(nodeId);
                if (port != null) _ports[nodeId] = port;
            }

            Redraw();
        }

        /// <summary>노드마다 태그·값 경고(노드 id → 글). 경고가 있는 카드는 모서리에 표시하고, 마우스를 올리면 글을 보인다.</summary>
        public void SetWarnings(IEnumerable<TagProblem> problems)
        {
            var warnings = problems.Where(p => p.NodeId != null).GroupBy(p => p.NodeId!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)g.Select(p => p.Message).Distinct().ToList(), StringComparer.Ordinal);
            if (warnings.Count == _warnings.Count && warnings.All(w => _warnings.TryGetValue(w.Key, out var old) && old.SequenceEqual(w.Value))) return;
            _warnings = warnings;
            Redraw();
        }

        public void ClearStates()
        {
            _states.Clear();
            _ports.Clear();
            _startedAt.Clear();
            Redraw();
        }

        /// <summary>
        /// 배율을 바꾸되, 둘러싼 스크롤 영역의 <paramref name="anchor"/>(영역 기준 좌표, 없으면 가운데) 아래에 있던 점을 그 자리에 둔다.
        /// </summary>
        public void ZoomAround(double zoom, Point? anchor = null)
        {
            var scroller = Scroller;
            if (scroller is null)
            {
                Zoom = zoom;
                return;
            }

            var at = anchor ?? new Point(scroller.ViewportWidth / 2, scroller.ViewportHeight / 2);
            var old = Zoom;
            var point = new Point((scroller.HorizontalOffset + at.X) / old, (scroller.VerticalOffset + at.Y) / old);
            Zoom = zoom;
            if (Math.Abs(Zoom - old) < 0.001) return;
            scroller.UpdateLayout();
            scroller.ScrollToHorizontalOffset(Math.Max(0, point.X * Zoom - at.X));
            scroller.ScrollToVerticalOffset(Math.Max(0, point.Y * Zoom - at.Y));
        }

        /// <summary>노드가 모두 보이게 배율을 맞춘다. 배율은 <paramref name="minZoom"/>~<paramref name="maxZoom"/> 안에서 고른다(작으면 스크롤한다).</summary>
        public void FitToViewport(double maxZoom, double minZoom = MinZoom)
        {
            if (_model is null || _model.Nodes.Count == 0 || _viewport.Width < 50 || _viewport.Height < 50) return;
            var width = _model.Nodes.Max(n => n.X) + NodeWidth + 80;
            var height = _model.Nodes.Max(n => n.Y) + NodeHeight + 80;
            #if TESTBENCH_CANVAS
            // The TestBench shell has a floating zoom strip; leave physical room for it.
            var usableHeight = Math.Max(50, _viewport.Height - 50);
#else
            var usableHeight = _viewport.Height;
#endif
            Zoom = Math.Max(minZoom, Math.Min(maxZoom, Math.Min(_viewport.Width / width, usableHeight / height)));
            // 옮겨 둔 화면도 처음 자리로 돌린다(맞춘 배율은 왼쪽 위부터 노드가 다 보이게 잡았다).
            var scroller = Scroller;
            if (scroller is null) return;
            scroller.UpdateLayout();
            scroller.ScrollToHome();
        }

        public void Redraw()
        {
            Children.Clear();
            _progress.Clear();
            Background = DotBrush();
            if (_model is null)
            {
                _tick.Stop();
                UpdateSize();
                return;
            }

#if TESTBENCH_CANVAS
            if(UsesViewportVirtualization)
            {
                AttachViewport();_realizedBounds=VisibleBounds();
                _realizedBounds.Inflate(ViewOverscan,ViewOverscan);
                foreach(var edge in _model.Edges)DrawEdge(edge);
                foreach(var node in _model.Nodes)
                    if(_realizedBounds.IntersectsWith(new Rect(node.X,node.Y,NodeWidth,HeightOf(node)))||node.Id==_dragging)DrawNode(node);
                UpdateSize();UpdateProgress();
                if(_progress.Count>0)_tick.Start();else _tick.Stop();
                if(_dragging is string dragged)CaptureCard(dragged);
                return;
            }
#endif
            foreach (var edge in _model.Edges) DrawEdge(edge);
            foreach (var node in _model.Nodes) DrawNode(node);
            UpdateSize();
            UpdateProgress();
            if (_progress.Count > 0) _tick.Start();
            else _tick.Stop();
        }

#if TESTBENCH_CANVAS
        private Rect VisibleBounds()
        {
            var scroll=_viewportScroller;
            double width=scroll?.ViewportWidth??0,height=scroll?.ViewportHeight??0;
            if(double.IsInfinity(width)||double.IsNaN(width)||width<=0)width=_viewport.Width>0?_viewport.Width:800;
            if(double.IsInfinity(height)||double.IsNaN(height)||height<=0)height=_viewport.Height>0?_viewport.Height:500;
            return new Rect((scroll?.HorizontalOffset??0)/Zoom,(scroll?.VerticalOffset??0)/Zoom,width/Zoom,height/Zoom);
        }
        private void AttachViewport()
        {
            var current=Scroller;
            if(ReferenceEquals(current,_viewportScroller))return;
            DetachViewport();_viewportScroller=current;
            if(current is not null)current.ScrollChanged+=ViewportScrolled;
        }
        private void DetachViewport()
        {
            if(_viewportScroller is not null)_viewportScroller.ScrollChanged-=ViewportScrolled;
            _viewportScroller=null;_realizedBounds=Rect.Empty;
        }
        private void ViewportScrolled(object sender,ScrollChangedEventArgs e)
        {
            if(UsesViewportVirtualization&&(e.HorizontalChange!=0||e.VerticalChange!=0||e.ViewportWidthChange!=0||e.ViewportHeightChange!=0))
                QueueViewportRefresh();
        }
        private void QueueViewportRefresh()
        {
            if(_viewportRefreshQueued)return;
            _viewportRefreshQueued=true;
            Dispatcher.BeginInvoke(new Action(()=>
            {
                _viewportRefreshQueued=false;
                if(!UsesViewportVirtualization||_viewportScroller is null)return;
                if(!_realizedBounds.Contains(VisibleBounds()))Redraw();
            }),DispatcherPriority.Loaded);
        }
#endif
        private void UpdateSize()
        {
            var zoom = _scale.ScaleX;
            var contentWidth = _model?.Nodes.Select(n => n.X + NodeWidth + 60).DefaultIfEmpty(0).Max() ?? 0;
            #if TESTBENCH_CANVAS
            var contentHeight = _model?.Nodes.Select(n => n.Y + NodeHeight + 60).DefaultIfEmpty(0).Max() ?? 0;
#else
            var contentHeight = _model?.Nodes.Select(n => n.Y + NodeHeight + 90).DefaultIfEmpty(0).Max() ?? 0;
#endif
            // 오른쪽·아래로 보이는 영역의 반만큼 빈 곳을 더 둔다. 끌어서 옮기거나 마우스 자리에서 확대할 때 끝에 막히지 않게.
            var viewWidth = Math.Max(0, _viewport.Width - 2) / zoom;
            var viewHeight = Math.Max(0, _viewport.Height - 2) / zoom;
            #if TESTBENCH_CANVAS
            // Avoid permanently presenting scroll bars when the graph fits the visible workspace.
            Width = Math.Max(contentWidth, viewWidth);
            Height = Math.Max(contentHeight, viewHeight);
#else
            Width = Math.Max(contentWidth > 0 ? contentWidth + viewWidth / 2 : 0, viewWidth);
            Height = Math.Max(contentHeight > 0 ? contentHeight + viewHeight / 2 : 0, viewHeight);
#endif
        }

        // ───────── 노드 ─────────

        private void DrawNode(NodeModel node)
        {
            _states.TryGetValue(node.Id, out var state);
            var selected = node.Id == _selected;
            var running = state == NodeVisualState.Running;
            var failed = state == NodeVisualState.Failed;
            var accent = Brush("Nx.Accent");

            var title = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(node.Label) ? node.Id : node.Label,
                FontWeight = FontWeights.SemiBold,
                FontSize = FontOf("Nx.FontBody"),
                Foreground = Brush("Nx.Text"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
            };
#if TESTBENCH_CANVAS
            title.FontSize=Math.Max(FontOf("Nx.FontSubtitle"),title.FontSize);
#endif
            var icon = new IconWidget
            {
                Size = 16,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(8, 0, 0, 0),
            };
            switch (state)
            {
                case NodeVisualState.Running:
                    icon.Data = NodeIcon(node.TypeId);
                    icon.Foreground = accent;
                    break;
                case NodeVisualState.Succeeded:
                    icon.Data = Icons.Success;
                    icon.Foreground = Brush("Nx.Success");
                    break;
                case NodeVisualState.Warning:
                    icon.Data = Icons.Warning;
                    icon.Foreground = Brush("Nx.Warning");
                    break;
                case NodeVisualState.Failed:
                    icon.Data = Icons.Danger;
                    icon.Foreground = Brush("Nx.Danger");
                    break;
                default:
                    icon.Data = NodeIcon(node.TypeId);
                    icon.Foreground = Brush("Nx.TextSubtle");
                    break;
            }

            var header = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(icon, Dock.Right);
            header.Children.Add(icon);
            header.Children.Add(title);

            var (badgeText, badgeSoft) = BadgeColors(node.TypeId);
            var port = _ports.TryGetValue(node.Id, out var p) && p != "out" ? p : null;
            var badge = new Border
            {
                Background = Brush(badgeSoft),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(6, 1, 6, 2),
                Margin = new Thickness(0, 5, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = (node.Type?.DisplayName ?? node.TypeId) + (port is null ? string.Empty : " → " + port),
                    FontSize = FontOf("Nx.FontCaption"),
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Brush(badgeText),
                },
            };

            // 요약은 두 줄까지. 기다리는 노드가 도는 동안은 한 줄 + 남은 시간 막대.
            var duration = running ? DurationOf(node) : null;
            var summary = new TextBlock
            {
                Text = node.Summary(),
                FontSize = FontOf("Nx.FontCaption"),
                LineHeight = 14,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Foreground = Brush("Nx.TextMuted"),
                TextWrapping = TextWrapping.Wrap,
                TextTrimming = TextTrimming.CharacterEllipsis,
                MaxHeight = duration is null ? 28 : 14,
                Margin = new Thickness(0, 5, 0, 0),
            };

            var panel = new StackPanel();
            panel.Children.Add(header);
#if TESTBENCH_CANVAS
            string stateText=state switch
            {
                NodeVisualState.Running=>"실행 중",NodeVisualState.Succeeded=>"통과",
                NodeVisualState.Failed=>"실패",NodeVisualState.Warning=>"확인 필요",_=>""
            };
            string positionText=selected?(stateText.Length==0?"선택":stateText+" · 선택"):stateText;
            var statusText=new TextBlock{Text=positionText,FontSize=FontOf("Nx.FontSmall"),FontWeight=FontWeights.SemiBold,
                Foreground=Brush(failed?"Nx.Danger":state==NodeVisualState.Warning?"Nx.Warning":state==NodeVisualState.Succeeded?"Nx.Success":"Nx.AccentOnSoft"),
                VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,5,0,0),TextTrimming=TextTrimming.CharacterEllipsis};
            var badgeRow=new DockPanel();
            DockPanel.SetDock(statusText,Dock.Right);
            badgeRow.Children.Add(statusText);badgeRow.Children.Add(badge);
            panel.Children.Add(badgeRow);
            summary.FontSize=Math.Max(FontOf("Nx.FontSmall"),summary.FontSize);
            summary.LineHeight=17;summary.MaxHeight=duration is null?34:17;
#else
            panel.Children.Add(badge);
#endif
            panel.Children.Add(summary);
            if (duration is double total) panel.Children.Add(ProgressRow(node.Id, total, accent));

            // 카드 모서리의 경고 표시. 카드 안에 두어 끌기·고르기·메뉴가 카드와 같다.
            _warnings.TryGetValue(node.Id, out var warnings);
            var content = new Grid { Children = { panel } };
            var padding = new Thickness(selected || running ? 12 : 13, selected || running ? 10 : 11, selected || running ? 12 : 13, 8);
            if (warnings != null) content.Children.Add(WarningMark(padding));

            var shadowColor = selected || running ? ColorOf("Nx.Accent") : ResourceColor("Nx.ShadowColor");
            var card = new NodeCard(this, node.Id)
            {
                Width = NodeWidth,
                Height = HeightOf(node),
                Background = running ? Brush("Nx.AccentFaint") : Brush("Nx.Surface"),
                BorderBrush = selected || running ? accent : failed ? Brush("Nx.Danger") : Brush("Nx.Border"),
                BorderThickness = new Thickness(selected || running ? 2 : 1),
                CornerRadius = new CornerRadius(10),
                Padding = padding,
                Child = content,
                Cursor = Cursors.SizeAll,
                ToolTip = (warnings is null ? string.Empty : string.Join(Environment.NewLine, warnings.Select(w => "⚠ " + w)) + Environment.NewLine + Environment.NewLine) +
                          (node.Type?.Description ?? node.TypeId) + Environment.NewLine + node.Id + " · " + node.Summary(),
                Tag = node.Id,
                Effect = new DropShadowEffect
                {
                    Color = shadowColor,
                    BlurRadius = selected || running ? 18 : 10,
                    ShadowDepth = selected || running ? 0 : 1.5,
                    Direction = 270,
                    Opacity = selected || running ? 0.35 : 0.10,
                },
            };
#if TESTBENCH_CANVAS
            // Failure/warning stays visually dominant even when the same card is selected.
            card.BorderBrush=failed?Brush("Nx.Danger"):state==NodeVisualState.Warning?Brush("Nx.Warning"):selected||running?accent:Brush("Nx.BorderStrong");
            card.BorderThickness=new Thickness(selected||running||failed||state==NodeVisualState.Warning?2:1);
            if (failed||state==NodeVisualState.Warning)card.Effect=null;
#endif
            AutomationProperties.SetAutomationId(card, "node:" + node.Id);
            AutomationProperties.SetName(card, title.Text + " (" + (node.Type?.DisplayName ?? node.TypeId) + ")");
#if TESTBENCH_CANVAS
            AutomationProperties.SetItemStatus(card,positionText+(warnings is null?"":" · 경고: "+string.Join(" / ",warnings)));
#else
            if (warnings != null) AutomationProperties.SetItemStatus(card, "경고: " + string.Join(" / ", warnings));
#endif
            card.MouseLeftButtonDown += OnNodeMouseDown;
            card.MouseMove += OnNodeMouseMove;
            card.MouseLeftButtonUp += OnNodeMouseUp;
            SetLeft(card, node.X);
            SetTop(card, node.Y);
            Children.Add(card);
        }

        /// <summary>카드 오른쪽 위 모서리에 걸치는 ⚠. 카드의 안쪽 여백만큼 밖으로 뺀다.</summary>
        private FrameworkElement WarningMark(Thickness padding)
        {
            const double size = 22;
            return new Border
            {
                Width = size,
                Height = size,
                CornerRadius = new CornerRadius(size / 2),
                Background = Brush("Nx.WarningSoft"),
                BorderBrush = Brush("Nx.Warning"),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -padding.Top - size / 2 + 2, -padding.Right - size / 2 + 4, 0),
                Child = new TextBlock
                {
                    Text = "\uE7BA",
                    FontFamily = IconFont,
                    FontSize = FontOf("Nx.FontCaption"),
                    Foreground = Brush("Nx.Warning"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                },
            };
        }

        private FrameworkElement ProgressRow(string nodeId, double totalMs, Brush accent)
        {
            var fill = new Border { Background = accent, CornerRadius = new CornerRadius(2), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
            var track = new Border
            {
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = Brush("Nx.Border"),
                VerticalAlignment = VerticalAlignment.Center,
                Child = fill,
            };
            var text = new TextBlock { FontSize = FontOf("Nx.FontCaption"), Foreground = Brush("Nx.TextMuted"), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            var row = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(text, Dock.Right);
            row.Children.Add(text);
            row.Children.Add(track);
            _progress.Add(new Progress(nodeId, totalMs, track, fill, text));
            return row;
        }

        private void UpdateProgress()
        {
            if (_progress.Count == 0)
            {
                _tick.Stop();
                return;
            }

            var now = DateTimeOffset.Now;
            foreach (var item in _progress)
            {
                if (!_startedAt.TryGetValue(item.NodeId, out var started)) continue;
                var elapsed = Math.Max(0, (now - started).TotalMilliseconds);
                var fraction = item.TotalMs <= 0 ? 1 : Math.Min(1, elapsed / item.TotalMs);
                var trackWidth = item.Track.ActualWidth > 0 ? item.Track.ActualWidth : 120;
                item.Fill.Width = trackWidth * fraction;
                item.Text.Text = Seconds(Math.Min(elapsed, item.TotalMs)) + " / " + Seconds(item.TotalMs);
            }
        }

        private static string Seconds(double ms) => (ms / 1000).ToString("0.0", CultureInfo.InvariantCulture) + "s";

        /// <summary>기다리는 노드(값 기다리기, 기다리기)의 정해진 시간(ms). 없으면 null.</summary>
        private static double? DurationOf(NodeModel node)
        {
            var name = node.TypeId == "plc.wait" ? "timeoutMs"
                : node.TypeId == "delay" ? node.GetText("maxMs").Trim().Length > 0 ? "maxMs" : "ms"
                : node.TypeId == "plc.pulse" || node.TypeId == "plc.ramp" ? "ms" : null;
            if (name is null) return null;
            return double.TryParse(node.GetText(name), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms) && ms > 0 ? ms : (double?)null;
        }

#if !SECS_CANVAS && !TESTBENCH_CANVAS
        private static Geometry NodeIcon(string typeId) => EmulatorIcons.Of(IconGlyphs.OfNodeType(typeId));
#endif

        private static (string Text, string Soft) BadgeColors(string? typeId) => typeId switch
        {
            "plc.write" or "secs.send" => ("Nx.Success", "Nx.SuccessSoft"),
            "plc.check" or "secs.receive" => ("Nx.Purple", "Nx.PurpleSoft"),
            "plc.wait" or "secs.wait" => ("Nx.AccentOnSoft", "Nx.AccentSoft"),
            "plc.copy" or "plc.add" or "plc.toggle" or "plc.pulse" or "plc.ramp" => ("Nx.Success", "Nx.SuccessSoft"),
            "delay" => ("Nx.Warning", "Nx.WarningSoft"),
            "plc.read" or "var.set" or "var.add" or "var.random" or "var.check" or "flow.chance" or "flow.if" or "flow.switch" => ("Nx.Purple", "Nx.PurpleSoft"),
            "flow.call" or "flow.repeat" => ("Nx.AccentOnSoft", "Nx.AccentSoft"),
            _ => ("Nx.TextMuted", "Nx.SurfaceAlt"),
        };

        // ───────── 연결 ─────────

        private void DrawEdge(EdgeModel edge)
        {
            var from = _model!.FindNode(edge.FromNode);
            var to = _model.FindNode(edge.ToNode);
            if (from is null || to is null) return;

            var outputs = from.OutputPorts;
            var index = Math.Max(0, outputs.ToList().IndexOf(edge.FromPort));
            var start = new Point(from.X + NodeWidth, from.Y + HeightOf(from) * (index + 1) / (outputs.Count + 1));
            var end = new Point(to.X - 2, to.Y + HeightOf(to) / 2);

#if TESTBENCH_CANVAS
            // Fast coarse hull check before allocating WPF geometry/brushes. Enlarged
            // endpoint rectangle contains both the forward Bezier and simplified detours.
            if(UsesViewportVirtualization)
            {
                var coarse=new Rect(new Point(Math.Min(from.X,to.X),Math.Min(from.Y,to.Y)),
                    new Point(Math.Max(from.X+NodeWidth,to.X+NodeWidth),Math.Max(from.Y+HeightOf(from),to.Y+HeightOf(to))));
                coarse.Inflate(EdgeRoute.Clearance+index*EdgeRoute.LaneSpread+16,EdgeRoute.Clearance+16);
                if(!_realizedBounds.IntersectsWith(coarse))return;
            }
#endif
            var taken = _ports.TryGetValue(from.Id, out var port) && port == edge.FromPort;
            var stroke = taken ? Brush("Nx.Success") : Brush("Nx.Edge");

            // 다음 노드가 오른쪽에 있으면 곡선, 왼쪽이나 바로 위·아래면 두 카드를 피해 돌아가는 꺾은선.
            var figure = new PathFigure { StartPoint = start };
            Point labelAt;
            var startAt = new RoutePoint(start.X, start.Y);
            var endAt = new RoutePoint(end.X, end.Y);
            if (EdgeRoute.IsForward(BoxOf(from), BoxOf(to), startAt, endAt))
            {
                var bend = EdgeRoute.CurveBend(startAt, endAt);
                var c1 = new Point(start.X + bend, start.Y);
                var c2 = new Point(end.X - bend, end.Y);
#if TESTBENCH_CANVAS
                if(UsesViewportVirtualization&&!RouteVisible(start,c1,c2,end))return;
#endif
                figure.Segments.Add(new BezierSegment(c1, c2, end, true));
                labelAt = Bezier(start, c1, c2, end, 0.35);
            }
            else
            {
#if TESTBENCH_CANVAS
                if(UsesViewportVirtualization)
                {
                    // The full obstacle-search grid is quadratic at this scale. Retain exact
                    // endpoints and direction; use a deterministic orthogonal visual-only corridor.
                    double exit=from.X+NodeWidth+EdgeRoute.Clearance+index*EdgeRoute.LaneSpread;
                    double entry=to.X-EdgeRoute.Clearance;
                    double middle=(start.Y+end.Y)/2;
                    if(Math.Abs(end.Y-start.Y)<HeightOf(from))
                        middle=Math.Min(from.Y,to.Y)-EdgeRoute.Clearance;
                    var simple=new[]{start,new Point(exit,start.Y),new Point(exit,middle),new Point(entry,middle),new Point(entry,end.Y),end};
                    if(!RouteVisible(simple))return;
                    AddRounded(figure,simple,8);labelAt=new Point(exit,(start.Y+middle)/2);
                }
                else
#endif
                {
                var route = EdgeRoute.Detour(BoxOf(from), BoxOf(to), startAt, endAt, _model.Nodes.Select(BoxOf), index)
                    .Select(p => new Point(p.X, p.Y))
                    .ToList();
                AddRounded(figure, route, 8);
                // 이름표는 앞 노드 옆의 첫 세로 마디 가운데에 둔다.
                labelAt = new Point(route[1].X, (route[1].Y + route[2].Y) / 2);
                }
            }

            var geometry = new PathGeometry();
            geometry.Figures.Add(figure);
#if TESTBENCH_CANVAS
            Children.Add(new Path { Data = geometry, Stroke = stroke, StrokeThickness = taken ? 3 : 2.2,
                Tag=UsesViewportVirtualization?"edge:"+edge.FromNode+":"+edge.ToNode:null });
#else
            Children.Add(new Path { Data = geometry, Stroke = stroke, StrokeThickness = taken ? 2 : 1.5 });
#endif

            Children.Add(new Polygon
            {
                Points = new PointCollection { new Point(end.X + 2, end.Y), new Point(end.X - 7, end.Y - 4.5), new Point(end.X - 7, end.Y + 4.5) },
                Fill = stroke,
            });

            if (outputs.Count > 1 || edge.FromPort != "out")
            {
                var label = new Border
                {
                    Background = taken ? Brush("Nx.SuccessSoft") : Brush("Nx.Surface"),
                    BorderBrush = taken ? stroke : Brush("Nx.Border"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(7, 1, 7, 2),
                    Child = new TextBlock { Text = edge.FromPort, FontSize = FontOf("Nx.FontCaption"), Foreground = taken ? stroke : Brush("Nx.TextMuted") },
                };
                label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                SetLeft(label, labelAt.X - label.DesiredSize.Width / 2);
                SetTop(label, labelAt.Y - label.DesiredSize.Height / 2);
                Children.Add(label);
            }
        }

#if TESTBENCH_CANVAS
        private bool RouteVisible(params Point[] points)
        {
            // Exact route's control-hull bounds conservatively include all Bezier/rounded
            // segments and arrows, including crossings with both endpoints offscreen.
            double minX=points[0].X,maxX=minX,minY=points[0].Y,maxY=minY;
            foreach(var point in points){minX=Math.Min(minX,point.X);maxX=Math.Max(maxX,point.X);minY=Math.Min(minY,point.Y);maxY=Math.Max(maxY,point.Y);}
            var bounds=new Rect(new Point(minX,minY),new Point(maxX,maxY));bounds.Inflate(16,16);
            return _realizedBounds.IntersectsWith(bounds);
        }
#endif
        private static NodeBox BoxOf(NodeModel node) => new NodeBox(node.X, node.Y, NodeWidth, HeightOf(node));

        /// <summary>꺾은선을 그리되, 꺾이는 곳은 반지름 <paramref name="radius"/>로 둥글린다.</summary>
        private static void AddRounded(PathFigure figure, IReadOnlyList<Point> points, double radius)
        {
            for (var i = 1; i < points.Count - 1; i++)
            {
                var into = points[i] - points[i - 1];
                var outOf = points[i + 1] - points[i];
                var r = Math.Min(radius, Math.Min(into.Length, outOf.Length) / 2);
                if (r < 0.5)
                {
                    figure.Segments.Add(new LineSegment(points[i], true));
                    continue;
                }

                into.Normalize();
                outOf.Normalize();
                figure.Segments.Add(new LineSegment(points[i] - into * r, true));
                figure.Segments.Add(new QuadraticBezierSegment(points[i], points[i] + outOf * r, true));
            }

            figure.Segments.Add(new LineSegment(points[points.Count - 1], true));
        }

        private static Point Bezier(Point p0, Point p1, Point p2, Point p3, double t)
        {
            var u = 1 - t;
            return new Point(
                u * u * u * p0.X + 3 * u * u * t * p1.X + 3 * u * t * t * p2.X + t * t * t * p3.X,
                u * u * u * p0.Y + 3 * u * u * t * p1.Y + 3 * u * t * t * p2.Y + t * t * t * p3.Y);
        }

        // ───────── 끌기 ─────────

        private void OnNodeMouseDown(object sender, MouseButtonEventArgs e)
        {
            var box = (Border)sender;
            var id = (string)box.Tag;
            _dragging = id;
            _dragOffset = e.GetPosition(box);
            Focus();
            if (_selected != id) Select(id);
            CaptureCard(id);
            e.Handled = true;
        }

        /// <summary>다시 그리면 카드가 새로 만들어지므로, 끄는 동안에는 같은 노드의 새 카드가 마우스를 잡게 한다.</summary>
        private void CaptureCard(string nodeId) =>
            Children.OfType<Border>().FirstOrDefault(b => b.Tag as string == nodeId)?.CaptureMouse();

        private void OnNodeMouseMove(object sender, MouseEventArgs e)
        {
            if (_dragging is null || e.LeftButton != MouseButtonState.Pressed || _model is null) return;
            var node = _model.FindNode(_dragging);
            if (node is null) return;
            var position = e.GetPosition(this);
            var x = Math.Max(0, Math.Round((position.X - _dragOffset.X) / 10) * 10);
            var y = Math.Max(0, Math.Round((position.Y - _dragOffset.Y) / 10) * 10);
            if (x == node.X && y == node.Y) return;
            node.X = x;
            node.Y = y;
            Redraw();
            CaptureCard(node.Id);
        }

        private void OnNodeMouseUp(object sender, MouseButtonEventArgs e)
        {
            if (_dragging is null) return;
            _dragging = null;
            ((UIElement)sender).ReleaseMouseCapture();
            Mouse.Captured?.ReleaseMouseCapture();
            NodeMoved?.Invoke(this, EventArgs.Empty);
        }

        // ───────── 화면 옮기기 ─────────

        private Point? _panFrom;
        private Vector _panOffset;
        private MouseButton _panButton;
        private bool _panMoved;
        private bool _panOnBackground;

        /// <summary>캔버스를 담은 스크롤 영역.</summary>
        private ScrollViewer? Scroller
        {
            get
            {
                var at = VisualTreeHelper.GetParent(this);
                while (at != null && !(at is ScrollViewer)) at = VisualTreeHelper.GetParent(at);
                return at as ScrollViewer;
            }
        }

        /// <summary>가운데 단추는 노드 카드 위에서도 화면을 옮긴다.</summary>
        protected override void OnPreviewMouseDown(MouseButtonEventArgs e)
        {
            base.OnPreviewMouseDown(e);
            if (e.ChangedButton != MouseButton.Middle || _dragging != null) return;
            Focus();
            BeginPan(e, MouseButton.Middle, false);
            e.Handled = true;
        }

        private void BeginPan(MouseButtonEventArgs e, MouseButton button, bool onBackground)
        {
            var scroller = Scroller;
            if (scroller is null)
            {
                if (onBackground) Select(null);
                return;
            }

            _panFrom = e.GetPosition(scroller);
            _panOffset = new Vector(scroller.HorizontalOffset, scroller.VerticalOffset);
            _panButton = button;
            _panMoved = false;
            _panOnBackground = onBackground;
            CaptureMouse();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_panFrom is null) return;
            var scroller = Scroller;
            var pressed = _panButton == MouseButton.Middle ? e.MiddleButton : e.LeftButton;
            if (scroller is null || pressed != MouseButtonState.Pressed)
            {
                EndPan();
                return;
            }

            var moved = e.GetPosition(scroller) - _panFrom.Value;
            if (!_panMoved && Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _panMoved = true;
            Cursor = Cursors.SizeAll;
            scroller.ScrollToHorizontalOffset(_panOffset.X - moved.X);
            scroller.ScrollToVerticalOffset(_panOffset.Y - moved.Y);
            e.Handled = true;
        }

        protected override void OnMouseUp(MouseButtonEventArgs e)
        {
            base.OnMouseUp(e);
            if (_panFrom is null || e.ChangedButton != _panButton) return;
            var click = !_panMoved && _panOnBackground;
            EndPan();
            if (click) Select(null);
            e.Handled = true;
        }

        protected override void OnLostMouseCapture(MouseEventArgs e)
        {
            base.OnLostMouseCapture(e);
            // 노드 카드가 잡았다 놓은 것도 여기로 올라온다. 캔버스 자신이 놓쳤을 때만 끝낸다.
            if (ReferenceEquals(e.OriginalSource, this)) EndPan();
        }

        private void EndPan()
        {
            if (_panFrom is null) return;
            _panFrom = null;
            ClearValue(CursorProperty);
            if (IsMouseCaptured) ReleaseMouseCapture();
        }

        // ───────── 테마 ─────────

        private static readonly FontFamily IconFont = new FontFamily("Segoe MDL2 Assets");

        private Brush Brush(string key) => TryFindResource(key) as Brush ?? Brushes.Gray;

        private double FontOf(string key) => TryFindResource(key) is double size ? size : 13;

        private Color ColorOf(string key) => (TryFindResource(key) as SolidColorBrush)?.Color ?? Colors.Gray;

        private Color ResourceColor(string key) => TryFindResource(key) is Color color ? color : Colors.Black;

        private Brush DotBrush()
        {
            var group = new DrawingGroup();
            group.Children.Add(new GeometryDrawing(Brush("Nx.Canvas"), null, new RectangleGeometry(new Rect(0, 0, 20, 20))));
            group.Children.Add(new GeometryDrawing(Brush("Nx.CanvasDot"), null, new EllipseGeometry(new Point(1.5, 1.5), 1.1, 1.1)));
            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 20, 20),
                ViewportUnits = BrushMappingMode.Absolute,
                Viewbox = new Rect(0, 0, 20, 20),
                ViewboxUnits = BrushMappingMode.Absolute,
            };
            brush.Freeze();
            return brush;
        }

        /// <summary>
        /// 노드 카드. 화면 읽기 프로그램과 UI 자동화에서 노드를 고를 수 있게 목록 항목으로 드러낸다
        /// (AutomationId "node:노드id", 고르기 = 캔버스에서 누른 것과 같다).
        /// </summary>
        private sealed class NodeCard : Border
        {
            public NodeCard(WorkflowCanvas owner, string nodeId)
            {
                Owner = owner;
                NodeId = nodeId;
            }

            public WorkflowCanvas Owner { get; }

            public string NodeId { get; }

            protected override AutomationPeer OnCreateAutomationPeer() => new NodeCardPeer(this);
        }

        private sealed class NodeCardPeer : FrameworkElementAutomationPeer, ISelectionItemProvider
        {
            public NodeCardPeer(NodeCard card)
                : base(card)
            {
            }

            private NodeCard Card => (NodeCard)Owner;

            public bool IsSelected => Card.Owner.SelectedNodeId == Card.NodeId;

            public IRawElementProviderSimple? SelectionContainer => null;

            public void Select()
            {
                Card.Owner.Focus();
                Card.Owner.Select(Card.NodeId);
            }

            public void AddToSelection() => Select();

            public void RemoveFromSelection()
            {
                if (IsSelected) Card.Owner.Select(null);
            }

            protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.ListItem;

            protected override string GetClassNameCore() => "WorkflowNode";

            public override object? GetPattern(PatternInterface patternInterface) =>
                patternInterface == PatternInterface.SelectionItem ? this : base.GetPattern(patternInterface);
        }

        private sealed class Progress
        {
            public Progress(string nodeId, double totalMs, Border track, Border fill, TextBlock text)
            {
                NodeId = nodeId;
                TotalMs = totalMs;
                Track = track;
                Fill = fill;
                Text = text;
            }

            public string NodeId { get; }

            public double TotalMs { get; }

            public Border Track { get; }

            public Border Fill { get; }

            public TextBlock Text { get; }
        }
    }
}
