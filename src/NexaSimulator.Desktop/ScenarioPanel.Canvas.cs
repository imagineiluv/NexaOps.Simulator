using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using NexaFramework.Design.Wpf;
using NexaSimulator.Desktop.Controls;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Scenarios;

namespace NexaSimulator.Desktop.Controls
{
    // The canvas edits layout only. Sequence order always comes from the SECS steps.
    public sealed class ScenarioNode
    {
        internal const string Met = "맞으면";
        internal const string Unmet = "아니면";
        private static readonly string[] Single = { "out" };
        private static readonly string[] Branches = { Met, Unmet };

        internal ScenarioNode(ScenarioStepRow row, int index, int columns)
        {
            Row = row;
            X = 40 + index % columns * 270;
            Y = 40 + index / columns * 170 + Math.Min(3, Id.Count(c => c == '-')) * 32;
        }

        public ScenarioStepRow Row { get; }
        public string Id => Row.Number;
        public string Label => Id + "  " + Row.What;
        public double X { get; set; }
        public double Y { get; set; }
        public string TypeId => Row.Step.WorkflowTypeId;
        public ScenarioNode Type => this;
        public string DisplayName => Row.KindText;
        public string Description => Row.Tip;
        public string Summary() => Row.StateText.Length > 0 ? Row.StateText : Row.More.Trim();
        public string GetText(string key) => Row.Step.DelayValue.TotalMilliseconds.ToString(CultureInfo.InvariantCulture);
        public IReadOnlyList<string> OutputPorts => Row.Step.IsIf ? Branches : Single;
    }

    public sealed class ScenarioEdge
    {
        internal ScenarioEdge(string from, string to, string port = "out")
        {
            FromNode = from;
            ToNode = to;
            FromPort = port;
        }

        public string FromNode { get; }
        public string ToNode { get; }
        public string FromPort { get; }
    }

    public sealed class ScenarioWarning
    {
        internal ScenarioWarning(ScenarioStepRow row) { NodeId = row.Number; Message = row.StateText; }
        public string NodeId { get; }
        public string Message { get; }
    }

    public sealed class ScenarioGraph
    {
        private readonly Dictionary<string, ScenarioNode> _index;
        public IReadOnlyList<ScenarioNode> Nodes { get; }
        public IReadOnlyList<ScenarioEdge> Edges { get; }
        public ScenarioNode? FindNode(string id) => _index.TryGetValue(id, out var node) ? node : null;

        internal ScenarioGraph(IReadOnlyCollection<ScenarioStepRow> rows, double width, double height)
        {
            // Keep short flows on one row. For longer flows use the canvas aspect ratio.
            var aspect = width > 0 && height > 0 ? width / height : 1.4;
            var columns = Math.Max(3, (int)Math.Ceiling(Math.Sqrt(rows.Count * aspect * 170 / 270)));
            Nodes = rows.Select((r, i) => new ScenarioNode(r, i, columns)).ToList();
            _index = Nodes.ToDictionary(n => n.Id);
            var edges = new List<ScenarioEdge>();
            var groups = new Stack<ScenarioNode>();
            // Ends that still need a next card. A condition leaves two: the last card inside it and the skipped way.
            var ends = new List<(ScenarioNode Node, string Port)>();
            foreach (var node in Nodes)
            {
                while (groups.Count > 0 && !node.Id.StartsWith(groups.Peek().Id + "-", StringComparison.Ordinal)) Close();
                edges.AddRange(ends.Select(end => new ScenarioEdge(end.Node.Id, node.Id, end.Port)));
                ends.Clear();
                var step = node.Row.Step;
                ends.Add((node, step.IsRepeat ? "실행" : step.IsIf ? ScenarioNode.Met : "out"));
                if (step.IsGroup) groups.Push(node);
            }
            while (groups.Count > 0) Close();
            Edges = edges;

            void Close()
            {
                var group = groups.Pop();
                ends.RemoveAll(end => end.Node == group);
                if (group.Row.Step.IsIf)
                {
                    ends.Add((group, ScenarioNode.Unmet));
                    return;
                }

                edges.AddRange(ends.Select(end => new ScenarioEdge(end.Node.Id, group.Id, end.Port == "out" ? "반복" : end.Port)));
                ends.Clear();
                ends.Add((group, "완료"));
            }
        }
    }

    public sealed partial class WorkflowCanvas
    {
        private static Geometry NodeIcon(string typeId) => typeId == "secs.send" ? Icons.Play :
            typeId == "secs.receive" ? Icons.Check : Icons.Edit;

        internal void SyncResults()
        {
            if (_model == null) return;
            foreach (var n in _model.Nodes)
            {
                var state = n.Row.Tone == "accent" ? NodeVisualState.Running :
                    n.Row.Tone == "danger" ? NodeVisualState.Failed :
                    n.Row.Tone == "success" ? NodeVisualState.Succeeded : NodeVisualState.None;
                _states[n.Id] = state;
                if (state != NodeVisualState.Running) _startedAt.Remove(n.Id);
                else if (!_startedAt.ContainsKey(n.Id)) _startedAt[n.Id] = DateTimeOffset.Now;
                if (n.Row.Matched is bool matched) _ports[n.Id] = matched ? ScenarioNode.Met : ScenarioNode.Unmet;
                else if (state == NodeVisualState.Succeeded) _ports[n.Id] = "out";
                else _ports.Remove(n.Id);
            }
            SetWarnings(_model.Nodes.Where(n => n.Row.Tone == "warning").Select(n => new ScenarioWarning(n.Row)));
            Redraw();
        }
    }
}

namespace NexaSimulator.Desktop
{
    public partial class ScenarioPanel
    {
        private bool _syncSelection;

        // Keep the scenario object used by the engine. Only restore steps in this editor.
        private readonly List<List<SecsStep>> _history = new List<List<SecsStep>>();
        private int _cursor;
        private bool _restoring;
        private SecsStep? _clipboard;

        private void ResetHistory()
        {
            _history.Clear();
            _cursor = -1;
            RememberSteps();
        }

        private void RememberSteps()
        {
            if (_restoring) return;
            if (Row?.Scenario is Scenario scenario)
            {
                _history.RemoveRange(_cursor + 1, _history.Count - _cursor - 1);
                _history.Add(scenario.Clone().Steps);
                if (_history.Count > 50) _history.RemoveAt(0);
                _cursor = _history.Count - 1;
            }
            RefreshHistory();
        }

        private void RefreshHistory()
        {
            UndoButton.IsEnabled = _cursor > 0;
            RedoButton.IsEnabled = _cursor + 1 < _history.Count;
        }

        private void OnUndo(object sender, RoutedEventArgs e) => RestoreSteps(_cursor - 1);
        private void OnRedo(object sender, RoutedEventArgs e) => RestoreSteps(_cursor + 1);

        private void RestoreSteps(int index)
        {
            if (index < 0 || index >= _history.Count || !(Row?.Scenario is Scenario scenario)) return;
            var selected = Math.Max(0, StepGrid.SelectedIndex);
            _restoring = true;
            try
            {
                _cursor = index;
                scenario.Steps = _history[index].Select(s => s.Clone()).ToList();
                var flat = ScenarioEdit.Flatten(scenario.Steps);
                ShowSteps(flat.Skip(Math.Min(selected, Math.Max(0, flat.Count - 1))).Take(1).Select(x => x.Step));
                Edited(true);
                RefreshHistory();
            }
            finally { _restoring = false; }
        }

        private void InitGraph()
        {
            FlowCanvas.ContextMenu = StepGrid.ContextMenu;
            FlowCanvas.PreviewMouseLeftButtonDown += (s, e) =>
            {
                var item = e.OriginalSource as DependencyObject;
                while (item is Visual && item != FlowCanvas)
                {
                    if (item is Border card && card.Tag is string id && FlowCanvas.Model?.FindNode(id) != null)
                    {
                        InspectorTabs.SelectedIndex = 0;
                        break;
                    }
                    item = VisualTreeHelper.GetParent(item);
                }
            };
            FlowCanvas.ZoomChanged += (s, e) => ZoomLabel.Content = FlowCanvas.Zoom.ToString("0%", CultureInfo.InvariantCulture);
            FlowCanvas.SelectionChanged += (s, id) =>
            {
                if (_syncSelection) return;
                var row = id == null ? null : FlowCanvas.Model?.FindNode(id)?.Row;
                StepGrid.SelectedItem = row;
                if (row != null) InspectorTabs.SelectedIndex = 0;
            };
        }

        private void SyncSelection()
        {
            _syncSelection = true;
            try
            {
                var id = StepGrid.SelectedItems.Count == 1 ? (StepGrid.SelectedItem as ScenarioStepRow)?.Number : null;
                FlowCanvas.Select(id);
                if (id != null && !FlowCanvas.IsKeyboardFocusWithin) FlowCanvas.ScrollToNode(id);
            }
            finally { _syncSelection = false; }
        }

        private void OnFlowSearch(object sender, TextChangedEventArgs e)
        {
            if (ScenarioGrid == null) return;
            var text = FlowSearch.Text.Trim();
            SearchHint.Visibility = FlowSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ScenarioGrid.Items.Filter = item => ((ScenarioRow)item).Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void OnCheckGraph(object sender, RoutedEventArgs e)
        {
            Check();
            var problem = Row?.Problems.FirstOrDefault();
            if (problem?.Step != null)
            {
                StepGrid.SelectedItem = _steps.FirstOrDefault(s => s.Step == problem.Step);
                InspectorTabs.SelectedIndex = 0;
            }
            if (problem != null || HasFieldProblem || Row?.Scenario == null)
            {
                RunHint.Text = problem?.Text ?? "입력값을 확인하세요.";
                return;
            }
            try
            {
                Row.Scenario.ValidateWorkflow();
                RunHint.Text = "워크플로우 컴파일 통과 · 노드 " + _steps.Count + "개";
            }
            catch (FormatException ex)
            {
                RunHint.Text = ex.Message;
                RunButton.IsEnabled = false;
            }
        }

        private void OnViewport(object sender, SizeChangedEventArgs e)
        {
            FlowCanvas.Viewport = e.NewSize;
            if (e.PreviousSize.Width == 0 && FlowCanvas.Model?.Nodes.Count > 0)
                FlowCanvas.FitToViewport(1);
        }
        private void OnCanvasWheel(object sender, MouseWheelEventArgs e)
        {
            FlowCanvas.ZoomAround(FlowCanvas.Zoom * (e.Delta > 0 ? 1.12 : 1 / 1.12), e.GetPosition(CanvasScroll));
            e.Handled = true;
        }
        private void OnFit(object sender, RoutedEventArgs e) => FlowCanvas.FitToViewport(1);
        private void OnActualSize(object sender, RoutedEventArgs e) => FlowCanvas.ZoomAround(1);
        private void OnZoomIn(object sender, RoutedEventArgs e) => FlowCanvas.ZoomAround(FlowCanvas.Zoom + 0.1);
        private void OnZoomOut(object sender, RoutedEventArgs e) => FlowCanvas.ZoomAround(FlowCanvas.Zoom - 0.1);
        private void OnArrange(object sender, RoutedEventArgs e)
        {
            FlowCanvas.Model = new ScenarioGraph(_steps, CanvasScroll.ActualWidth, CanvasScroll.ActualHeight);
            SyncSelection();
            FlowCanvas.SyncResults();
            FlowCanvas.FitToViewport(1);
        }

        private void OnInspect(object sender, RoutedEventArgs e) => InspectorTabs.SelectedIndex = 0;

        private void OnAddMenu(object sender, RoutedEventArgs e)
        {
            var menu = AddNodeButton.ContextMenu;
            menu.PlacementTarget = AddNodeButton;
            menu.Placement = PlacementMode.Top;
            menu.IsOpen = true;
        }
    }
}
