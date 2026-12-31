using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Runtime.InteropServices;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed partial class WorkflowEditorWindow
    {
        private readonly TabControl _scenarioTabs=new(){Height=38,Margin=new Thickness(8,0,8,0)};
        private readonly TextBlock _selectionStatus=new(){VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(5,0,5,0)};
        private readonly Dictionary<string,int[]> _scenarioSelections=new(StringComparer.Ordinal);
        private readonly Dictionary<string,string> _scenarioSaved=new(StringComparer.Ordinal);
        private int[] _selected=Array.Empty<int>();
        private string? _internalClipboard;
        internal int[] SelectedSteps=>_selected.ToArray();
        private string? ScenarioId=>_scenario>=0&&_scenario<_workspace.Draft.ItemsOf(DraftList.Scenarios).Count?
            _workspace.Draft.ItemsOf(DraftList.Scenarios)[_scenario].Id:null;

        private void CaptureScenarioSaved()
        {
            _scenarioSaved.Clear();
            foreach(var item in _workspace.Draft.ItemsOf(DraftList.Scenarios))_scenarioSaved[item.Id]=item.Node!.ToJsonString();
        }
        private void FillScenarioTabs(Choice[] choices)
        {
            _scenarioTabs.Items.Clear();
            AutomationProperties.SetName(_scenarioTabs,"시나리오 편집 탭");
            foreach(var choice in choices)_scenarioTabs.Items.Add(new TabItem{Header=choice.Id,ToolTip=choice.Name,Tag=choice.Id});
            _scenarioTabs.SelectedIndex=_scenario;
            UpdateScenarioHeaders();
        }
        private void UpdateScenarioHeaders()
        {
            var scenarios=_workspace.Draft.ItemsOf(DraftList.Scenarios);
            for(int i=0;i<_scenarioTabs.Items.Count&&i<scenarios.Count;i++)
            {
                var item=scenarios[i];var tab=(TabItem)_scenarioTabs.Items[i];
                bool dirty=!_scenarioSaved.TryGetValue(item.Id,out var saved)||saved!=item.Node!.ToJsonString()||i==_scenario&&Pending;
                tab.Header=item.Id+(dirty?" *":"");
                tab.ToolTip=(ProfileDraft.TextOf(item.Node,"name")??item.Id)+(dirty?" — 저장되지 않은 편집":"");
            }
        }
        private void UpdateCurrentScenarioHeader()
        {
            if(_refreshing||_scenario<0||_scenario>=_scenarioTabs.Items.Count)return;
            if(_scenarioTabs.Items[_scenario] is TabItem tab&&ScenarioId is string id){bool dirty=Pending||!_scenarioSaved.TryGetValue(id,out var saved)||saved!=_workspace.Draft.ItemsOf(DraftList.Scenarios)[_scenario].Node!.ToJsonString();tab.Header=id+(dirty?" *":"");}
        }
        private void ApplySelection(int[] wanted)
        {
            _cards.SelectedItems.Clear();
            _selected=wanted.Distinct().OrderBy(i=>i).Where(i=>i>=0&&i<_cards.Items.Count).ToArray();
            foreach(int i in _selected)_cards.SelectedItems.Add(_cards.Items[i]);
            _index=_selected.Length==0?-1:_selected[0];
        }
        internal void SelectSteps(IEnumerable<int> steps)
        {
            bool before=_refreshing;_refreshing=true;
            try{ApplySelection(steps.ToArray());}
            finally{_refreshing=before;}
            SyncDraftCanvasSelection();RenderInspector();UpdateSelectionStatus();
        }
        private void UpdateSelectionStatus()=>_selectionStatus.Text=_selected.Length>1?$"{_selected.Length}개 선택 · 첫 단계 상세":"";
        internal void SelectScenarioTab(int target)
        {
            if(target<0||target>=_workspace.Draft.ItemsOf(DraftList.Scenarios).Count||target==_scenario)return;
            if(!ApplyInspector())
            {
                _refreshing=true;_scenarioTabs.SelectedIndex=_scenario;_scenarios.SelectedIndex=_scenario;_refreshing=false;
                return; // invalid pending field stays on screen, never discarded
            }
            if(ScenarioId is string previous)_scenarioSelections[previous]=SelectedSteps;
            _refreshing=true;_scenario=target;_scenarios.SelectedIndex=target;_scenarioTabs.SelectedIndex=target;_refreshing=false;
            _index=-1;_selected=ScenarioId is string id&&_scenarioSelections.TryGetValue(id,out var remembered)?remembered:Array.Empty<int>();
            Refresh();
        }
        private void CopySelected(bool system)
        {
            if(!ApplyInspector())return;
            string? error=_workspace.CopyBatch(_scenario,SelectedSteps,out var clip);
            if(error is not null){_notice.Text=error;return;}
            _internalClipboard=clip;
            if(system)
            {
                try{Clipboard.SetText(clip!);}
                catch(COMException){_notice.Text="클립보드 사용 중입니다. 내부 복사는 유지됩니다.";return;}
            }
            _notice.Text=$"{SelectedSteps.Length}개 단계 복사됨";
        }
        private void PasteSelected(bool system)
        {
            if(!ApplyInspector())return;
            string? clip=_internalClipboard;
            if(system)
            {
                try{clip=Clipboard.ContainsText()?Clipboard.GetText():null;}
                catch(COMException){_notice.Text="클립보드를 읽을 수 없습니다.";return;}
            }
            if(clip is null){_notice.Text="복사한 단계가 없습니다.";return;}
            string? error=_workspace.PasteBatch(_scenario,SelectedSteps.Length==0?-1:SelectedSteps.Last(),clip,out var inserted);
            if(error is not null){_notice.Text=error;return;}
            Refresh();SelectSteps(inserted);_notice.Text="선택 위치에 상대 시간을 유지하여 붙여넣었습니다. 실행 전 검토하세요.";
        }
        private void DuplicateSelected()
        {
            if(!ApplyInspector())return;
            string? error=_workspace.CopyBatch(_scenario,SelectedSteps,out var clip);
            int[] inserted=Array.Empty<int>();
            if(error is null)error=_workspace.PasteBatch(_scenario,SelectedSteps.Length==0?-1:SelectedSteps.Last(),clip!,out inserted);
            else{_notice.Text=error;return;}
            if(error is not null){_notice.Text=error;return;}
            Refresh();SelectSteps(inserted);_notice.Text="선택 단계 복제됨. 계획 시간 및 결과를 검토하세요.";
        }
        private void ClipboardMenu()
        {
            var menu=new ContextMenu();
            var copy=new MenuItem{Header="시스템 클립보드로 복사"};copy.Click+=(_,_)=>CopySelected(true);menu.Items.Add(copy);
            var paste=new MenuItem{Header="시스템 클립보드에서 붙여넣기"};paste.Click+=(_,_)=>PasteSelected(true);menu.Items.Add(paste);
            menu.IsOpen=true;
        }
        private void BulkTimeout()
        {
            if(!ApplyInspector()||SelectedSteps.Length==0)return;
            var input=new TextBox{MinWidth=160,Margin=new Thickness(8),Text="5"};
            var panel=new StackPanel{Margin=new Thickness(12)};
            panel.Children.Add(new TextBlock{Text=$"{SelectedSteps.Length}개 단계의 기존 제한 시간(초)",TextWrapping=TextWrapping.Wrap});
            panel.Children.Add(input);
            var dialog=new Window{Title="제한 시간 일괄 변경",Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,SizeToContent=SizeToContent.WidthAndHeight,ShowInTaskbar=false,Content=panel};
            var button=Act("적용",null,()=>dialog.DialogResult=true);panel.Children.Add(button);
            BenchTheme.Apply(dialog,TryFindResource("Nx.Window") is System.Windows.Media.SolidColorBrush brush&&brush.Color.R<80);
            if(dialog.ShowDialog()!=true)return;
            string? error=_workspace.TimeoutBatch(_scenario,SelectedSteps,input.Text);
            if(error is not null){_notice.Text=error;return;}
            Refresh();_notice.Text="기존 제한 시간 일괄 변경 완료.";
        }
    }
}
