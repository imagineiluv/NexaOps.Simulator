using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf
{
    public partial class MainWindow
    {
        private bool _canvasSync;
        private ScenarioPlan? _canvasPlan;
        private void InitializeSharedCanvas()
        {
            ScenarioCanvas.SelectionChanged+=(_,id)=>
            {
                if(_canvasSync)return;
                if(Model.CanChangeSelection&&id is not null&&ScenarioCanvas.Model?.FindNode(id) is { } node)
                    Model.SelectedRow=Model.Rows.FirstOrDefault(row=>row.Index==node.OriginalIndex);
                SyncCanvasSelection();
            };
            CanvasViewport.SizeChanged+=(_,_)=>UpdateCanvasViewport(CanvasViewport,ScenarioCanvas);
            // 가장 좁은 창에서도 탭 이름을 덮지 않게, 자리가 모자라면 배율 숫자를 접는다.
            ScenarioPresentation.SizeChanged+=(_,e)=>CanvasZoomText.Visibility=e.NewSize.Width<460?Visibility.Collapsed:Visibility.Visible;
            CanvasViewport.ScrollChanged+=(_,e)=>{if(e.ViewportWidthChange!=0||e.ViewportHeightChange!=0)UpdateCanvasViewport(CanvasViewport,ScenarioCanvas);};
            Model.PropertyChanged+=(_,e)=>
            {
                if(e.PropertyName is nameof(BenchViewModel.Plan) or nameof(BenchViewModel.Rows))RefreshCanvas();
                else if(e.PropertyName==nameof(BenchViewModel.SelectedRow))SyncCanvasSelection();
            };
            ScenarioLeftColumn.Width=new GridLength(Math.Clamp(_memory.LeftPane,195,350));
            ScenarioRightColumn.Width=new GridLength(Math.Clamp(_memory.RightPane,250,380));
            ScenarioPresentation.SelectedIndex=Math.Clamp(_memory.Presentation,0,1);
            LowerPresentation.SelectedIndex=Math.Clamp(_memory.LowerTab,0,2);

            ScenarioCanvas.Zoom=_memory.CanvasZoom;
            RefreshCanvas();
        }
        internal static void UpdateCanvasViewport(ScrollViewer viewer,WorkflowCanvas canvas)
        {
            double width=double.IsFinite(viewer.ViewportWidth)&&viewer.ViewportWidth>0?viewer.ViewportWidth:viewer.ActualWidth;
            double height=double.IsFinite(viewer.ViewportHeight)&&viewer.ViewportHeight>0?viewer.ViewportHeight:viewer.ActualHeight;
            if(Math.Abs(canvas.Viewport.Width-width)>.5||Math.Abs(canvas.Viewport.Height-height)>.5)
                canvas.Viewport=new Size(Math.Max(0,width),Math.Max(0,height));
        }
        private void SaveCanvasLayout()
        {
            _memory.LeftPane=ScenarioLeftColumn.ActualWidth>0?ScenarioLeftColumn.ActualWidth:ScenarioLeftColumn.Width.Value;
            _memory.RightPane=ScenarioRightColumn.ActualWidth>0?ScenarioRightColumn.ActualWidth:ScenarioRightColumn.Width.Value;
            _memory.Presentation=ScenarioPresentation.SelectedIndex;
            _memory.LowerTab=LowerPresentation.SelectedIndex;

            _memory.CanvasZoom=ScenarioCanvas.Zoom;
        }
        private void RefreshCanvas()
        {
            if(!ReferenceEquals(_canvasPlan,Model.Plan)||ScenarioCanvas.Model is null)
            {
                _canvasPlan=Model.Plan;
                _canvasSync=true;
                ScenarioCanvas.Model=CanvasGraph.ForRows(Model.Rows,Model.Plan);
                _canvasSync=false;
            }
            ScenarioCanvas.ApplyObservedRows(Model.Rows,Model.ActiveCanvasStepIndex);
            SyncCanvasSelection();
        }
        private void SyncCanvasSelection()
        {
            _canvasSync=true;
            string? id=Model.SelectedRow is { } row?"step:"+row.Index:null;
            ScenarioCanvas.Select(id);
            if(id is not null&&ScenarioCanvas.IsLoaded)ScenarioCanvas.ScrollToNode(id);
            _canvasSync=false;
        }
        private void ShowLinkDetails(object sender,RoutedEventArgs e)=>ShowLinks();
        private void CanvasZoomIn(object sender,RoutedEventArgs e)=>ScenarioCanvas.ZoomAround(ScenarioCanvas.Zoom+.1);
        private void CanvasZoomOut(object sender,RoutedEventArgs e)=>ScenarioCanvas.ZoomAround(ScenarioCanvas.Zoom-.1);
        private void CanvasFit(object sender,RoutedEventArgs e)=>ScenarioCanvas.FitToViewport(1.4);
        private void ScenarioSearchKey(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.Enter)FindScenario(sender,e);
            else if(e.Key==Key.Escape&&ScenarioSearch.Text.Length>0)ScenarioSearch.Clear();
            else return;
            e.Handled=true;
        }
        private void ScenarioSearchChanged(object sender,TextChangedEventArgs e)=>RefreshWorkflowList();
        private static bool Matches(Scenario scenario,string query)
            =>scenario.Id.Contains(query,StringComparison.OrdinalIgnoreCase)||scenario.Name.Contains(query,StringComparison.OrdinalIgnoreCase);
        private void FindScenario(object sender,RoutedEventArgs e)
        {
            if(!Model.CanChangeSelection)return;
            string query=ScenarioSearch.Text.Trim();
            if(query.Length==0)return;
            var match=Model.VisibleScenarios.FirstOrDefault(scenario=>Matches(scenario,query));
            if(match is null)Model.ShowNotice("선택한 그룹에서 일치하는 시나리오를 찾지 못했습니다.");
            else Model.Scenario=match;
        }
    }
}
