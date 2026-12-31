using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media.Imaging;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public partial class MainWindow
    {
        private bool _syncWorkflowList,_evidenceExpanded;
        private double _lastEvidenceRatio=1d/3;

        private sealed class ScenarioGroups:GroupDescription
        {
            public override object GroupNameFromItem(object item,int level,CultureInfo culture)=>
                item is Scenario scenario?ScenarioGroupChoice.Normalize(scenario.Group)??"그룹 없음":"그룹 없음";
        }
        private void InitializeShell()
        {
            AppVersion.Text=TesterVersion.Current;
            // .ico에서 가장 큰 그림을 골라 줄인다. 그냥 쓰면 작은 그림을 늘려 흐려진다.
            AppIcon.Source=BitmapDecoder.Create(new Uri("pack://application:,,,/NexaTestBench;component/Assets/TestBench.ico"),BitmapCreateOptions.None,BitmapCacheOption.OnLoad)
                .Frames.MaxBy(frame=>frame.PixelWidth);
            NoticeButton.Visibility=string.IsNullOrWhiteSpace(Model.Notice)?Visibility.Collapsed:Visibility.Visible;
            RefreshWorkflowList();
            Model.PropertyChanged+=(_,e)=>
            {
                if(e.PropertyName==nameof(BenchViewModel.Notice))NoticeButton.Visibility=string.IsNullOrWhiteSpace(Model.Notice)?Visibility.Collapsed:Visibility.Visible;
                if(e.PropertyName==nameof(BenchViewModel.VisibleScenarios)||e.PropertyName==nameof(BenchViewModel.GroupFilter))RefreshWorkflowList();
                else if(e.PropertyName==nameof(BenchViewModel.Scenario))SyncWorkflowSelection();
                else if(e.PropertyName==nameof(BenchViewModel.IsAnswering)&&Model.IsAnswering)InspectorTabs.SelectedIndex=2;
            };
            ScenarioCanvas.ZoomChanged+=(_,_)=>UpdateZoomText();
            UpdateZoomText();
            _lastEvidenceRatio=Bcl.Clamp(_memory.LowerRatio,.15,.65);
            SetEvidenceExpanded(_memory.EvidenceExpanded);
        }
        private void RefreshWorkflowList()
        {
            _syncWorkflowList=true;
            try
            {
                var view=new ListCollectionView(Model.VisibleScenarios.ToList());
                if(Model.GroupFilter.Kind==ScenarioGroupKind.All)view.GroupDescriptions.Add(new ScenarioGroups());
                string query=ScenarioSearch.Text.Trim();
                if(query.Length>0)view.Filter=item=>item is Scenario scenario&&Matches(scenario,query);
                // 거른 목록이 그룹 시험의 범위로 읽히지 않게, 걸러 보는 동안에는 그렇지 않다고 적어 둔다.
                WorkflowList.ItemsSource=view;
                ShowChosenScenario();
            }
            finally{_syncWorkflowList=false;}
        }
        private void SyncWorkflowSelection()
        {
            _syncWorkflowList=true;
            try{ShowChosenScenario();}
            finally{_syncWorkflowList=false;}
        }
        /// <summary>고른 시나리오가 걸러져 안 보이면 아무것도 칠하지 않는다. 목록이 첫 항목을 칠하면 시험할 시나리오로 잘못 읽힌다.</summary>
        internal bool IsSelectedScenarioVisible=>Model.Scenario is { } current&&WorkflowList.Items.Contains(current);
        private void ShowChosenScenario()
        {
            bool visible=IsSelectedScenarioVisible;
            WorkflowList.SelectedItem=visible?Model.Scenario:null;
            bool searching=ScenarioSearch.Text.Trim().Length>0;
            int count=WorkflowList.Items.Count;
            bool hidden=Model.Scenario is not null&&!visible;
            string summary=count==0?"검색 결과 없음":$"{Model.VisibleScenarios.Count}개 중 {count}개 표시";
            if(hidden)summary+=$" / 현재 선택 {Model.Scenario!.Id} (목록에 없음) · 선택 실행 불가";
            if(searching||hidden)summary+=" · 그룹 시험 범위는 그대로";
            SearchCount.Text=summary;
            SearchCount.Visibility=searching||hidden?Visibility.Visible:Visibility.Collapsed;
        }
        private void CardScenarioSelected(object sender,SelectionChangedEventArgs e)
        {
            if(_syncWorkflowList||!Model.CanChangeSelection)return;
            if(WorkflowList.SelectedItem is Scenario scenario)Model.Scenario=scenario;
        }
        private void OpenCommandMenu(object sender,RoutedEventArgs e)
        {
            if(sender is not Button button||button.ContextMenu is not { } menu)return;
            menu.PlacementTarget=button;menu.Placement=PlacementMode.Bottom;
            menu.DataContext=Model;
            menu.SetResourceReference(FrameworkElement.StyleProperty,"Nx.ContextMenu");
            menu.IsOpen=true;
        }
        private void OpenLinkCard(object sender,RoutedEventArgs e)
        {
            if(sender is Button { DataContext:LinkRow row })Model.SelectedLink=row;
            ShowLinks();
        }
        private void OpenHelp(object sender,RoutedEventArgs e)=>Help();
        private void ValidateCurrentPlan(object sender,RoutedEventArgs e)
        {
            if(!Model.CanChangeSelection||Model.Profile is not { } profile||Model.Plan is null)return;
            var result=ProfileFile.Read(profile.Profile.Written);
            Model.ShowNotice(result.Profile is not null?"프로필 검사 통과. 시험과 설비 연결은 하지 않았습니다.":string.Join(" | ",result.Problems));
        }
        private void OpenNotice(object sender,RoutedEventArgs e)
        {
            if(!string.IsNullOrWhiteSpace(Model.Notice))BenchDialogs.Tell(this,"알림",Model.Notice);
        }
        private void UpdateZoomText()=>CanvasZoomText.Text=$"{ScenarioCanvas.Zoom:P0}";
        private void CanvasResetLayout(object sender,RoutedEventArgs e){_canvasPlan=null;RefreshCanvas();}
        private void ToggleEvidence(object sender,RoutedEventArgs e)=>SetEvidenceExpanded(!_evidenceExpanded);
        private void SetEvidenceExpanded(bool expanded)
        {
            if(_evidenceExpanded&&!expanded)
            {
                double total=WaveRow.ActualHeight+WorkflowCanvasRow.ActualHeight;
                if(total>0)_lastEvidenceRatio=Bcl.Clamp(WaveRow.ActualHeight/total,.15,.65);
            }
            _evidenceExpanded=expanded;
            EvidenceBody.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            WaveSplitter.Visibility=expanded?Visibility.Visible:Visibility.Collapsed;
            WaveSplitterRow.Height=expanded?GridLength.Auto:new GridLength(0);
            WaveRow.Height=expanded?new GridLength(_lastEvidenceRatio,GridUnitType.Star):GridLength.Auto;
            WorkflowCanvasRow.Height=new GridLength(expanded?1-_lastEvidenceRatio:1,GridUnitType.Star);
            EvidenceToggle.Icon=expanded?Icons.ChevronDown:Icons.ChevronRight;
            System.Windows.Automation.AutomationProperties.SetName(EvidenceToggle,expanded?"통신 로그, 결과, 신호 접기":"통신 로그, 결과, 신호 펼치기");
        }
        private void SaveShellLayout()
        {
            _memory.EvidenceExpanded=_evidenceExpanded;
            if(_evidenceExpanded)
            {
                double total=WaveRow.ActualHeight+WorkflowCanvasRow.ActualHeight;
                if(total>0)_lastEvidenceRatio=Bcl.Clamp(WaveRow.ActualHeight/total,.15,.65);
            }
            _memory.LowerRatio=_lastEvidenceRatio;
        }
    }
}
