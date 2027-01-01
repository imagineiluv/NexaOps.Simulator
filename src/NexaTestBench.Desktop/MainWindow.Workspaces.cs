using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal enum BenchWorkspace { Edit, Communications, Run, Results }
    internal enum BenchDensity { Standard, Compact, Comfortable }

    /// <summary>A local UI command; permission is checked again after the chooser closes.</summary>
    internal sealed class PaletteEntry
    {
        public string Title {get;}
        public string Category {get;}
        public string Keywords {get;}
        private readonly Func<bool> _allow;
        private readonly Action _invoke;
        public bool Allowed=>_allow();
        public string Display=>$"{Category}   ·   {Title}"+(Allowed?"":"   [현재 사용 불가]");
        public PaletteEntry(string title,string category,string keywords,Func<bool> allow,Action invoke)
        {Title=title;Category=category;Keywords=keywords;_allow=allow;_invoke=invoke;}
        internal bool TryInvoke(){if(!Allowed)return false;_invoke();return true;}
        internal static IReadOnlyList<PaletteEntry> Search(IEnumerable<PaletteEntry> entries,string query)
        {
            var term=query.Trim();
            var words=term.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
            return entries.Where(entry=>words.All(word=>(entry.Title+" "+entry.Category+" "+entry.Keywords).IndexOf(word,StringComparison.OrdinalIgnoreCase)>=0))
                .OrderBy(entry=>string.Equals(entry.Title,term,StringComparison.OrdinalIgnoreCase)?0:
                    entry.Title.StartsWith(term,StringComparison.OrdinalIgnoreCase)?1:2)
                .ThenBy(entry=>entry.Title,StringComparer.OrdinalIgnoreCase).Take(100).ToArray();
        }
    }

    internal sealed class CommandPaletteWindow : Window
    {
        private readonly TextBox _query=new(){MinHeight=34,Margin=new Thickness(0,6,0,9)};
        private readonly ListBox _list=new(){DisplayMemberPath=nameof(PaletteEntry.Display)};
        private readonly TextBlock _count=new(){Margin=new Thickness(0,5,0,0)};
        private readonly PaletteEntry[] _entries;
        internal PaletteEntry? Picked {get;private set;}
        public CommandPaletteWindow(IEnumerable<PaletteEntry> entries,bool navigate)
        {
            _entries=entries.ToArray();Title=navigate?"빠른 이동 · 시나리오 / 신호 / 메시지":"명령 팔레트";
            Width=660;Height=490;MinWidth=420;MinHeight=320;BenchDialogs.Dress(this);
            var root=new DockPanel{Margin=new Thickness(16)};
            var header=new StackPanel();
            header.Children.Add(new TextBlock{Text=Title,FontWeight=FontWeights.SemiBold,FontSize=18});
            header.Children.Add(BenchDialogs.Muted(navigate?"현재 프로필의 메시지·항목명·신호 정의만 찾습니다. 실행·값 쓰기·수신 기록 확인은 하지 않습니다.":"명령 이름을 검색하세요. 실행 명령은 해당 화면의 기존 검증 절차를 거칩니다."));
            AutomationProperties.SetName(_query,navigate?"빠른 이동 검색":"명령 검색");header.Children.Add(_query);
            DockPanel.SetDock(header,Dock.Top);root.Children.Add(header);
            var footer=new DockPanel();var hint=BenchDialogs.Muted("↑↓ 선택  ·  Enter 이동  ·  Esc 닫기");
            DockPanel.SetDock(hint,Dock.Right);footer.Children.Add(hint);footer.Children.Add(_count);
            DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);
            _list.SetResourceReference(StyleProperty,"Nx.CardList");_list.SetValue(VirtualizingPanel.IsVirtualizingProperty,true);
            AutomationProperties.SetName(_list,"검색 결과");root.Children.Add(_list);Content=root;
            _query.TextChanged+=(_,_)=>RefreshList();
            _list.MouseDoubleClick+=(_,_)=>Pick();
            PreviewKeyDown+=(_,e)=>
            {
                if(e.Key==Key.Escape){e.Handled=true;Close();}
                else if(e.Key==Key.Enter){e.Handled=true;Pick();}
                else if(e.Key==Key.Down||e.Key==Key.Up)
                {
                    if(_list.Items.Count==0)return;
                    _list.SelectedIndex=Bcl.Clamp(_list.SelectedIndex+(e.Key==Key.Down?1:-1),0,_list.Items.Count-1);
                    _list.ScrollIntoView(_list.SelectedItem);e.Handled=true;
                }
            };
            Loaded+=(_,_)=>_query.Focus();RefreshList();
        }
        private void RefreshList()
        {
            var found=PaletteEntry.Search(_entries,_query.Text);_list.ItemsSource=found;_list.SelectedIndex=found.Count>0?0:-1;
            _count.Text=found.Count==0?"검색 결과 없음":$"{found.Count}건 표시"+(found.Count==100?" · 검색어를 더 입력하세요":"");
        }
        private void Pick(){if(_list.SelectedItem is not PaletteEntry entry||!entry.Allowed)return;Picked=entry;DialogResult=true;}
    }

    /// <summary>Read-only detachable view; bound to current profile's existing log, never initiates communication.</summary>
    internal sealed class DetachedBenchLog : Window
    {
        internal DetachedBenchLog(BenchViewModel model)
        {
            Title="TestBench 통신 로그 · 관찰 전용";Width=980;Height=580;MinWidth=560;MinHeight=300;BenchDialogs.Dress(this);
            DataContext=model;
            var panel=new DockPanel{Margin=new Thickness(12)};
            var header=new StackPanel();header.Children.Add(new TextBlock{Text="통신 로그",FontSize=19,FontWeight=FontWeights.SemiBold});
            header.Children.Add(BenchDialogs.Muted("읽기 전용 · 현재 프로필 및 연결 화면의 검색 필터와 연동됩니다. 송신·PLC 쓰기 없음."));
            var filter=new TextBlock();filter.SetBinding(TextBlock.TextProperty,new Binding("LogFilter"){StringFormat="현재 검색어: {0}"});header.Children.Add(filter);
            DockPanel.SetDock(header,Dock.Top);panel.Children.Add(header);
            var table=new DataGrid{IsReadOnly=true,AutoGenerateColumns=false,EnableRowVirtualization=true,EnableColumnVirtualization=true};
            table.Columns.Add(new DataGridTextColumn{Header="시각",Binding=new Binding("At"){StringFormat="HH:mm:ss.fff"},Width=120});
            table.Columns.Add(new DataGridTextColumn{Header="연결",Binding=new Binding("Who"),Width=150});
            table.Columns.Add(new DataGridTextColumn{Header="내용",Binding=new Binding("Text"),Width=new DataGridLength(1,DataGridLengthUnitType.Star)});
            table.SetBinding(ItemsControl.ItemsSourceProperty,new Binding("Log"){Mode=BindingMode.OneWay});
            AutomationProperties.SetName(table,"읽기 전용 통신 기록");
            panel.Children.Add(table);Content=panel;
        }
    }

    public partial class MainWindow
    {
        private BenchWorkspace _workspace=BenchWorkspace.Edit,_workflowWorkspace=BenchWorkspace.Edit;
        private bool _focusLayout,_focusEvidence,_workspaceSetup;
        private double _focusLeft=220,_focusRight=270;
        private DetachedBenchLog? _detachedLog;
        private RunMonitorWindow? _runMonitor;

        private void InitializeWorkspaceUx()
        {
            _workflowWorkspace=_memory.WorkflowWorkspace==BenchWorkspace.Run?BenchWorkspace.Run:BenchWorkspace.Edit;
            _workspace=Tabs.SelectedIndex==0?BenchWorkspace.Communications:Tabs.SelectedIndex==2?BenchWorkspace.Results:_workflowWorkspace;
            _workspaceSetup=true;
            DensityChoice.ItemsSource=new[]{new DensityOption(BenchDensity.Standard,"기본"),new DensityOption(BenchDensity.Compact,"촘촘하게"),new DensityOption(BenchDensity.Comfortable,"크고 편하게")};
            SetVisualDensity(_memory.Density);
            Tabs.SizeChanged+=(_,e)=>UpdateWorkspaceStripWidth(e.NewSize.Width);
            Tabs.SelectionChanged+=(_,e)=>
            {
                if(!ReferenceEquals(e.Source,Tabs))return;
                if(Tabs.SelectedIndex!=1){SetFocusLayout(false);_workspace=Tabs.SelectedIndex==0?BenchWorkspace.Communications:BenchWorkspace.Results;}
                else _workspace=_workflowWorkspace;
                UpdateWorkspaceButtons();
            };
            Model.PropertyChanged+=(_,e)=>
            {
                if(e.PropertyName==nameof(BenchViewModel.IsRunning)||e.PropertyName==nameof(BenchViewModel.HasResidual))
                {
                    if(Model.IsRunning||Model.HasResidual)SetFocusLayout(false);
                    UpdateWorkspaceButtons();
                }
            };
            Closed+=(_,_)=>{if(_detachedLog?.IsVisible==true)_detachedLog.Close();if(_runMonitor?.IsVisible==true)_runMonitor.Close();};
            UpdateWorkspaceButtons();
        }
        private void UpdateWorkspaceStripWidth(double width)
        {
            bool narrow=width<1120;
            WorkspaceEdit.Icon=narrow?null:Icons.Edit;
            WorkspaceRun.Icon=narrow?null:Icons.Play;
            WorkspaceResult.Icon=narrow?null:BenchIcons.Checklist;
        }
        private sealed record DensityOption(BenchDensity Value,string Name);
        private void UpdateWorkspaceButtons()
        {
            if(!_workspaceSetup)return;
            foreach(var pair in new[]{(WorkspaceEdit,BenchWorkspace.Edit),(WorkspaceCommunication,BenchWorkspace.Communications),(WorkspaceRun,BenchWorkspace.Run),(WorkspaceResult,BenchWorkspace.Results)})
                pair.Item1.Variant=pair.Item2==_workspace?ButtonVariant.Primary:ButtonVariant.Secondary;
            FocusLayoutButton.IsEnabled=Tabs.SelectedIndex==1&&!Model.IsRunning&&!Model.HasResidual;
            FocusLayoutButton.Content=_focusLayout?"집중 해제":"집중";
        }
        internal void ApplyWorkspace(BenchWorkspace workspace)
        {
            SetFocusLayout(false);
            _workspace=workspace;
            if(workspace==BenchWorkspace.Edit||workspace==BenchWorkspace.Run)_memory.WorkflowWorkspace=_workflowWorkspace=workspace;
            switch(workspace)
            {
                case BenchWorkspace.Communications: ShowLinks();break;
                case BenchWorkspace.Results: Tabs.SelectedIndex=2;break;
                case BenchWorkspace.Edit:
                    Tabs.SelectedIndex=1;ScenarioPresentation.SelectedIndex=0;SetEvidenceExpanded(false);break;
                case BenchWorkspace.Run:
                    Tabs.SelectedIndex=1;LowerPresentation.SelectedIndex=2;SetEvidenceExpanded(true);break;
            }
            _workspace=workspace;UpdateWorkspaceButtons();
        }
        private void EditWorkspaceClick(object sender,RoutedEventArgs e)=>ApplyWorkspace(BenchWorkspace.Edit);
        private void CommunicationWorkspaceClick(object sender,RoutedEventArgs e)=>ApplyWorkspace(BenchWorkspace.Communications);
        private void RunWorkspaceClick(object sender,RoutedEventArgs e)=>ApplyWorkspace(BenchWorkspace.Run);
        private void ResultWorkspaceClick(object sender,RoutedEventArgs e)=>ApplyWorkspace(BenchWorkspace.Results);

        internal bool SetFocusLayout(bool enabled)
        {
            if(_focusLayout==enabled)return true;
            if(enabled&&(Tabs.SelectedIndex!=1||Model.IsRunning||Model.HasResidual))return false;
            if(enabled)
            {
                _focusLeft=ScenarioLeftColumn.Width.Value;_focusRight=ScenarioRightColumn.Width.Value;_focusEvidence=_evidenceExpanded;
                ScenarioLeftColumn.MinWidth=0;ScenarioRightColumn.MinWidth=0;
                ScenarioLeftColumn.Width=new GridLength(0);ScenarioRightColumn.Width=new GridLength(0);
                LeftDividerColumn.Width=new GridLength(0);RightDividerColumn.Width=new GridLength(0);
                ScenarioLeftPanel.Visibility=ScenarioRightPanel.Visibility=Visibility.Collapsed;SetEvidenceExpanded(false);
            }
            else
            {
                ScenarioLeftColumn.MinWidth=195;ScenarioRightColumn.MinWidth=250;
                ScenarioLeftColumn.Width=new GridLength(Bcl.Clamp(_focusLeft,195,350));ScenarioRightColumn.Width=new GridLength(Bcl.Clamp(_focusRight,250,380));
                LeftDividerColumn.Width=new GridLength(8);RightDividerColumn.Width=new GridLength(8);
                ScenarioLeftPanel.Visibility=ScenarioRightPanel.Visibility=Visibility.Visible;SetEvidenceExpanded(_focusEvidence);
            }
            _focusLayout=enabled;UpdateWorkspaceButtons();return true;
        }
        private void ToggleFocusLayout(object sender,RoutedEventArgs e)=>SetFocusLayout(!_focusLayout);
        internal void ResetWorkspaceLayout()
        {
            SetFocusLayout(false);
            ScenarioLeftColumn.Width=new GridLength(220);ScenarioRightColumn.Width=new GridLength(270);
            _lastEvidenceRatio=.39;SetEvidenceExpanded(true);ScenarioCanvas.Zoom=.95;UpdateWorkspaceButtons();
        }
        private void ResetWorkspaceClick(object sender,RoutedEventArgs e)=>ResetWorkspaceLayout();
        internal void SetVisualDensity(BenchDensity density)
        {
            if(!Enum.IsDefined(typeof(BenchDensity),density))density=BenchDensity.Standard;
            _memory.Density=density;BenchTheme.SetDensity(this,density);
            if(_detachedLog is { } log)BenchTheme.SetDensity(log,density);if(_runMonitor is { } monitor)BenchTheme.SetDensity(monitor,density);
            if(_workspaceSetup&&DensityChoice.ItemsSource is IEnumerable<DensityOption> options)
                DensityChoice.SelectedItem=options.First(option=>option.Value==density);
        }
        private void ChooseDensity(object sender,SelectionChangedEventArgs e)
        {if(_workspaceSetup&&DensityChoice.SelectedItem is DensityOption option&&option.Value!=_memory.Density)SetVisualDensity(option.Value);}
        private void ShowDetachedLog(object sender,RoutedEventArgs e)
        {
            if(_detachedLog is {IsVisible:true}){_detachedLog.Activate();return;}
            var window=new DetachedBenchLog(Model){Owner=this};_detachedLog=window;
            window.Closed+=(_,_)=>{if(ReferenceEquals(_detachedLog,window))_detachedLog=null;};window.Show();
        }
        private ProcessMonitorWindow? _processMonitor;
        private void ShowProcessMonitor(object sender,RoutedEventArgs e)
        {
            if(_processMonitor is {IsVisible:true}){_processMonitor.Activate();return;}
            var monitor=new ProcessMonitorWindow(Model,_dark){Owner=this};
            BenchTheme.SetDensity(monitor,_memory.Density);
            _processMonitor=monitor;
            monitor.Closed+=(_,_)=>_processMonitor=null;
            monitor.Show();
        }
        private void ShowRunMonitor(object sender,RoutedEventArgs e)
        {
            if(_runMonitor is {IsVisible:true}){_runMonitor.Activate();return;}
            var monitor=new RunMonitorWindow(Model,_dark){Owner=this};
            BenchTheme.SetDensity(monitor,_memory.Density);
            _runMonitor=monitor;
            monitor.Closed+=(_,_)=>{if(ReferenceEquals(_runMonitor,monitor))_runMonitor=null;};
            monitor.Show();
        }
        private void UpdateAuxiliaryTheme()
        {
            if(_detachedLog is { } log)BenchTheme.Apply(log,_dark);
            _runMonitor?.SetDark(_dark);
            _processMonitor?.SetDark(_dark);
        }
        private void OpenCommandPalette(object sender,RoutedEventArgs e)=>ShowPalette(false);
        private void OpenNavigationPalette(object sender,RoutedEventArgs e)=>ShowPalette(true);
        private void ShowPalette(bool navigate)
        {
            if(Model.IsRunning)return; // A modal selector must not bury active manual checks or execution STOP.
            var dialog=new CommandPaletteWindow(BuildPaletteEntries(navigate),navigate){Owner=this};
            if(dialog.ShowDialog()==true&&dialog.Picked is PaletteEntry picked&&!picked.TryInvoke())Model.ShowNotice("현재 사용할 수 없는 명령입니다.");
        }
        // Search static schema names once per declared template. Never expand repeat counts or infer live step identity.
        private static IEnumerable<string> DeclaredSecsNames(SecsShape shape)
        {
            if(shape.Name is string name)yield return name;
            if(shape.RepeatName is string repeat)yield return repeat;
            if(shape.RepeatItem is { } template)
                foreach(var child in DeclaredSecsNames(template))yield return child;
            if(shape.Items is { } items)
                foreach(var item in items)
                    foreach(var child in DeclaredSecsNames(item))yield return child;
        }
        internal IReadOnlyList<PaletteEntry> BuildPaletteEntries(bool navigate)
        {
            var result=new List<PaletteEntry>();
            bool Change()=>Model.CanChangeSelection;
            bool EditAllowed()=>Model.CanEditProfile;
            bool View()=>!Model.IsRunning;
            void Add(string name,string group,string tags,Func<bool> can,Action run)=>result.Add(new PaletteEntry(name,group,tags,can,run));
            var args=new RoutedEventArgs();
            if(!navigate)
            {
                Add("프로필 열기","프로필","open Ctrl+O",Change,()=>OpenProfile(this,args));
                Add("새 프로필","프로필","new",()=>Model.CanCreateProfile,()=>NewProfile(this,args));
                Add("프로필 다시 읽기","프로필","reload Ctrl+R",()=>Model.CanReloadProfile,()=>ReloadProfile(this,args));
                Add("프로필 편집","프로필","edit",EditAllowed,()=>EditProfile(this,args));
                Add("워크플로우 편집기","편집","workflow",EditAllowed,()=>OpenWorkflowEditor(this,args));
                Add("프로필 검사","검증","validate",Change,()=>ValidateCurrentPlan(this,args));
                Add("연결 상태","통신","PLC SECS status",View,()=>ApplyWorkspace(BenchWorkspace.Communications));
                Add("PLC / SECS 설정","설정","connection",View,ShowSimulatorSettings);
                Add("워크플로우 보기","작업 환경","edit",View,()=>ApplyWorkspace(BenchWorkspace.Edit));
                Add("시험 실행 화면","작업 환경","run F5",View,()=>ApplyWorkspace(BenchWorkspace.Run));
                Add("시험 기록","작업 환경","result",View,()=>ApplyWorkspace(BenchWorkspace.Results));
                Add("분리 통신 로그","통신","log detach",View,()=>ShowDetachedLog(this,args));
                Add("공정 모니터","시험","process monitor 라벨",View,()=>ShowProcessMonitor(this,args));
                Add("장시간 시험 모니터","시험","monitor 진행 상태",View,()=>ShowRunMonitor(this,args));
                Add("레이아웃 초기화","작업 환경","reset",View,ResetWorkspaceLayout);
                Add("Framework 워크플로우 내보내기","파일","export",Change,()=>ExportWorkflow(this,args));
                Add("오프라인 리허설","검증","preview",Change,()=>OpenPlanRehearsal(this,args));
                Add("통합 통신 근거","결과","PLC SECS timeline",Change,()=>OpenUnifiedEvidence(this,args));
                Add("도움말","도움","F1 help",View,Help);
                return result;
            }
            var source=Model.Profile;var mode=Model.Mode;
            if(source is null||mode is null)return result;
            bool Same()=>Change()&&ReferenceEquals(Model.Profile,source)&&ReferenceEquals(Model.Mode,mode);
            foreach(var scenario in Model.Scenarios)
            {
                void Jump(int? index)
                {
                    if(!Same())return;
                    StopPreview();ScenarioSearch.Text="";Model.Scenario=scenario;SelectScenario();
                    if(index is int i&&Model.Rows.FirstOrDefault(row=>row.Index==i) is { } row)Model.SelectedRow=row;
                    else if(index is not null)Model.ShowNotice("이 시험 방식에는 선택 단계가 없습니다.");
                }
                Add(scenario.Id+" · "+scenario.Name,"시나리오",scenario.Group??"",Same,()=>Jump(null));
                for(int i=0;i<scenario.Steps.Count;i++)
                {
                    var idx=i;var step=scenario.Steps[i];
                    string? key=step.Signal??step.PlcItem??step.Message;
                    if(string.IsNullOrWhiteSpace(key))continue;
                    string details=step.Text??"";
                    if(step.Signal is string signal&&source.Profile.Signals.TryGetValue(signal,out var addr))details+=" "+addr;
                    if(step.PlcItem is string item&&source.Profile.PlcItems.TryGetValue(item,out var definition))details+=" "+definition.Address;
                    if(step.Message is string msg&&source.Profile.Messages.TryGetValue(msg,out var message))
                    {
                        details+=" "+message.Title;
                        if(step.Frame is { } frame&&message.Fields is { Count: > 0 } fields)
                            details+=" "+string.Join(" ",frame.IsRequest?fields:message.ReplyFields??new[]{fields[0],"표시"});
                        if(message.Body is { } body)
                            details+=" "+string.Join(" ",DeclaredSecsNames(body));
                    }
                    Add(key+" · "+scenario.Id+" / "+(idx+1),step.Message is not null?"메시지":"PLC 신호",details,Same,()=>Jump(idx));
                }
            }
            foreach(var link in Model.Links)Add(link.Name,"연결",link.Kind+" "+link.Address,()=>Same()&&Model.Links.Contains(link),
                ()=>{ShowLinks();Model.SelectedLink=link;});
            return result;
        }
    }
}