using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using NexaOps.Common.Wpf;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public partial class MainWindow : Window
    {
        private readonly DispatcherTimer _play = new() { Interval = TimeSpan.FromMilliseconds(1500) };
        private bool _dark, _closing, _closeApproved, _waveOpen=true;
        private WindowState _lastVisibleState=WindowState.Normal;
        private readonly WindowPrefs _memory;
        private readonly string _memoryPath;
        private readonly LayoutStore _tables;
        private readonly GridLayout[] _tableLayouts;
        internal LayoutStore TableStore=>_tables;
        private readonly DispatcherTimer _clock = new() { Interval=TimeSpan.FromMilliseconds(100) };
        private readonly DispatcherTimer _profileClock = new() { Interval=TimeSpan.FromSeconds(2) };
        private double _speed = 1;
        private readonly ConnectionPage _connections;
        /// <summary>시험에서 검사 프로그램을 실제로 띄우지 않게 바꾼다. 스레드마다 따로다.</summary>
        [ThreadStatic] internal static ISimulatorProcessRunner? SimulatorRunner;
        public BenchViewModel Model { get; }

        public MainWindow(BenchViewModel model)
        {
            Model = model;
            InitializeComponent();
            ConnectionHost.Content = _connections = new ConnectionPage(Model.DataFolder,SimulatorRunner);
            _connections.NativeImportRequested=(plc,secs)=>
            {
                if(!Model.CanEditProfile||Model.Profile is not { } source||Model.Mode is not { } mode)
                {Model.ShowNotice("연결과 시험을 종료한 뒤 프로필을 선택하세요.");return;}
                StopPreview();
                var dialog=new NativeSettingsImportWindow(Model,source,mode,plc,secs){Owner=this};
                if(dialog.ShowDialog()==true&&dialog.SavedPath is string saved&&Model.Open(saved))
                {
                    Model.Mode=Model.Modes.FirstOrDefault(m=>m.Id==dialog.ModeId)??Model.Mode;
                    _connections.Show(ConnectionPage.LinkState);
                    Model.ShowNotice("정의와 설정이 새 프로필에 반영되었습니다. 연결은 별도로 시작하세요.");
                }
            };
            Title=$"NexaTestBench {TesterVersion.Current} — 통합 테스트벤치";
            _memoryPath=Path.Combine(model.DataFolder,"window-wpf.json");
            _memory=WindowPrefs.Load(_memoryPath);
            model.RestoreChoices(_memory);
            DataContext = model;
            void UpdateTrial() => LabelStart.Visibility = model.Scenario?.Id=="label-test" ? Visibility.Visible : Visibility.Collapsed;
            UpdateTrial();
            model.PropertyChanged += (_,e) => { if(e.PropertyName==nameof(BenchViewModel.Scenario) || e.PropertyName==nameof(BenchViewModel.Profile)) UpdateTrial(); };
            _dark=_memory.Dark;ApplyTheme();
            InitializeSharedCanvas();
            InitializeShell();
            // 예전 판의 네 번째 탭은 시뮬레이터 설정이었다. 지금은 연결 화면 안에 있다.
            _connections.Show(_memory.ConnectionSection??(_memory.Tab==3?"plc":ConnectionPage.LinkState));
            Tabs.SelectedIndex=_memory.Tab==3?0:Bcl.Clamp(_memory.Tab,0,2);
            InitializeWorkspaceUx();
            _tables=LayoutStore.Parse(_memory.Tables);
            _tableLayouts=_connections.Remember(_tables).Concat(ResultView.Remember(_tables))
                .Concat(new[]{TableMemory.Keep(TrafficList,"RunLog",_tables,keepsSort:false),TableMemory.Keep(RunList,"RunSteps",_tables,keepsSort:false)}).ToArray();
            Tabs.SelectionChanged+=(_,_)=>ShowStop();
            Model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(BenchViewModel.IsRunning))ShowStop();};
            ShowStop();
            Loaded+=(_,_)=>RestorePlace();
            StateChanged+=(_,_)=>{if(WindowState!=WindowState.Minimized)_lastVisibleState=WindowState;};
            Model.Confirm = (title,text)=>ConfirmDialog.Ask(this,title,text);
            Model.ConfirmStart = question=>ConfirmDialog.Ask(this,question);
            _clock.Tick+=(_,_)=>{if(Model.IsRunning)Model.NotifyRunState();Model.Pulse();};
            _clock.Start();
            _profileClock.Tick+=(_,_)=>Model.PollProfileDisk(IsActive&&IsEnabled&&!_closing);
            Loaded+=(_,_)=>{_profileClock.Start();if(Model.PendingRepair is not null)_=Dispatcher.BeginInvoke(new Action(()=>PresentProfileRepair()));};
            Closing+=CloseWindow;
            PreviewKeyDown+=HandleKeys;
            _play.Tick += (_, _) =>
            {
                if (Model.SelectedRow?.Number == Model.Rows.Count) StopPreview();
                else Model.Move(1);
            };
            Model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BenchViewModel.Plan)) {StopPreview();UpdateWave();} };
            UpdateWave();
            Closed += (_, _) => { _play.Stop();_clock.Stop();_profileClock.Stop(); };
            AllowDrop = true;
            DragEnter+=(_,e)=>{e.Effects=Model.CanChangeSelection&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
            Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) foreach(string file in files)if(!OpenProfilePath(file,dropped:true))break; };
        }

        private ProjectDialog? pending;
        internal MainWindow? Replacement { get; private set; }
        internal BenchProject? Project { get; private set; }

        internal static MainWindow PrepareProject(BenchProject? project, string home, string samples, string? startupInput=null)
        {
            if (project != null) project = new ProjectLibrary(home).Resolve(project);
            var model = new BenchViewModel(project?.Profiles ?? samples, project?.Data ?? home);
            MainWindow? window=null;
            try
            {
                if (project != null && model.Profile == null)
                    throw new InvalidDataException("프로젝트에서 유효한 프로필을 열 수 없습니다.");
                window = new MainWindow(model) { Project = project };
                if(startupInput!=null && !model.OpenStartupInput(startupInput))
                    throw new InvalidDataException("Startup file could not be opened: "+model.Notice);
                if (project != null) window.Title += "  ·  " + project.Name;
                return window;
            }
            catch
            {
                // No connection has been opened during preparation.
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                if(window!=null){window._closeApproved=true;window.Close();}
                throw;
            }
        }

        private void ManageProjects(object sender, RoutedEventArgs e)
        {
            if (!Model.CanChangeSelection || _closing) return;
            var dialog = new ProjectDialog(TesterFolder.Current, Path.Combine(AppContext.BaseDirectory, "profiles"), Model)
                { Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner };
            if (dialog.ShowDialog() != true || !Model.CanChangeSelection) return;
            pending = dialog;
            Close();
        }

        private void OpenProfile(object sender, RoutedEventArgs e)
        {
            var picker = new OpenFileDialog { Filter = "프로필 (*.json)|*.json" };
            if (picker.ShowDialog(this) == true) OpenProfilePath(picker.FileName);
        }

        internal bool OpenProfilePath(string path,bool dropped=false,Func<ProfileEditorWindow,bool?>? showRepair=null)
        {
            if(dropped?Model.OpenDropped(path):Model.Open(path))return true;
            return PresentProfileRepair(showRepair);
        }
        private bool PresentProfileRepair(Func<ProfileEditorWindow,bool?>? showRepair=null)
        {
            if(Model.PendingRepair is not { } workspace)return false;
            StopPreview();
            string? saved=null;
            try
            {
                var editor=new ProfileEditorWindow(workspace);
                if(IsVisible)editor.Owner=this;
                if((showRepair is null?editor.ShowDialog():showRepair(editor))==true)saved=editor.SavedPath;
            }
            finally{Model.EndProfileRepair();}
            return saved is not null&&Model.Open(saved);
        }
        private void ReloadProfile(object sender,RoutedEventArgs e)
        {
            StopPreview();
            if(Model.ReloadProfile())return;
            // False also means a rejected valid revision or a declined safety review.
            // Only a repair explicitly queued by the reload model may open its dialog.
            PresentProfileRepair();
        }
        private void FoldWave(object sender,RoutedEventArgs e) {_waveOpen=!_waveOpen;UpdateWave();}
        private void UpdateWave()
        {
            bool available=Model.Plan?.Scenario.Wave is {Count:>0};
            bool visible=available&&_waveOpen;
            FoldWaveButton.Visibility=available?Visibility.Visible:Visibility.Collapsed;
            FoldWaveButton.Icon=visible?Icons.ChevronDown:Icons.ChevronRight;Say(FoldWaveButton,visible?"신호 차트 접기":"신호 차트 펼치기");
            SignalTab.Visibility=visible?Visibility.Visible:Visibility.Collapsed;
            if(!visible&&LowerPresentation.SelectedIndex==0)LowerPresentation.SelectedIndex=1;
        }

        private void ExportWorkflow(object sender, RoutedEventArgs e)
        {
            if (!Model.CanChangeSelection || Model.Plan is null) return;
            var picker = new SaveFileDialog { Filter = "Framework workflow (*.workflow.json)|*.workflow.json",
                FileName = "scenario.workflow.json", AddExtension = true, DefaultExt = ".workflow.json", OverwritePrompt = false };
            if (picker.ShowDialog(this) == true) Model.ExportWorkflow(picker.FileName);
        }

        private void ReplayLogs(object sender,RoutedEventArgs e)
        {
            if(!Model.CanReplay || Model.Profile is not { } source || Model.Mode is not { } mode)return;
            StopPreview();
            var replay=new ReplayWindow(source.Profile,mode){Owner=this};
            replay.ShowDialog();
            if(replay.SavedPath is string path && replay.ScenarioId is string id && Model.OpenReplay(path,id,replay.StatePath))SelectScenario();
        }
        private void CopyState(object sender,RoutedEventArgs e)
        {
            if(Model.ReplayStatePath is not string path)return;
            try{Clipboard.SetText(path);Model.ShowNotice("상태 파일 경로를 복사했습니다.");}
            catch(System.Runtime.InteropServices.ExternalException){Model.ShowNotice("클립보드가 사용 중입니다. 다시 시도하세요.");}
        }
        private void EditProfile(object sender,RoutedEventArgs e)=>Edit(false);
        private void NewProfile(object sender,RoutedEventArgs e)
        {
            if(!Model.CanCreateProfile)return;
            var choice=MessageDialog.Show(this,new DialogQuestion("새 프로필 시작","빈 프로필은 참여자, 연결, 시험 방식, 시나리오를 직접 구성합니다. 예제는 TCP/PLC 및 T1/T2가 포함됩니다. 어느 쪽도 연결하거나 실행하지 않습니다.")
                {AcceptText="빈 프로필",AlternativeText="예제로 시작",CancelText="취소",Tone=VisualTone.Info});
            if(choice==DialogAnswer.Accept)Edit(true,blank:true);
            else if(choice==DialogAnswer.Alternative)Edit(true);
        }
        private void Edit(bool fresh,bool blank=false)
        {
            if(Model.Editor(fresh,blank) is not { } workspace)return;
            StopPreview();
            var editor=new ProfileEditorWindow(workspace){Owner=this};
            if(editor.ShowDialog()==true && editor.SavedPath is string file)Model.Open(file);
        }

        private void First(object sender, RoutedEventArgs e) { StopPreview(); Model.Move(int.MinValue+1000000); }
        private void Previous(object sender, RoutedEventArgs e) { StopPreview(); Model.Move(-1); }
        private void Next(object sender, RoutedEventArgs e) { StopPreview(); Model.Move(1); }
        private void StopPreview() { _play.Stop(); PlayButton.Icon = Icons.Play; Say(PlayButton, "미리보기 재생"); }
        /// <summary>아이콘 단추의 풍선 도움말과 읽어 주는 이름을 함께 바꾼다.</summary>
        private static void Say(ButtonWidget button, string text)
        {
            button.ToolTip = text;
            System.Windows.Automation.AutomationProperties.SetName(button, text);
        }
        private void Play(object sender, RoutedEventArgs e)
        {
            if (!Model.CanChangeSelection) return;
            if (_play.IsEnabled) { StopPreview(); return; }
            if (Model.Rows.Count == 0) return;
            if (Model.SelectedRow?.Number == Model.Rows.Count) Model.Move(-Model.Rows.Count);
            _play.Start(); PlayButton.Icon = BenchIcons.Pause; Say(PlayButton, "미리보기 멈춤");
        }
        private void Speed(object sender, RoutedEventArgs e)
        {
            _speed = _speed == 1 ? 2 : _speed == 2 ? .5 : 1;
            _play.Interval = TimeSpan.FromMilliseconds(1500 / _speed);
            SpeedButton.Content = $"{_speed:g}배"; System.Windows.Automation.AutomationProperties.SetName(SpeedButton, $"미리보기 속도 {_speed:g}배");
        }

        internal void SetDark(bool dark) { _dark=dark;ApplyTheme(); }
        internal void SelectTab(int tab)=>Tabs.SelectedIndex=tab;

        private void ToggleTheme(object sender, RoutedEventArgs e)
        {
            SetDark(!_dark);
        }

        private void ApplyTheme()
        {
            BenchTheme.Apply(this,_dark);UpdateAuxiliaryTheme();
            ThemeButton.Icon=_dark?BenchIcons.Sun:BenchIcons.Moon;Say(ThemeButton,_dark?"밝은 화면으로":"어두운 화면으로");
            ScenarioCanvas.Redraw();
            InvalidateVisual();
            ScenarioSequence.InvalidateVisual();ScenarioSignals.InvalidateVisual();
        }
        private async void StartRun(object sender,RoutedEventArgs e)=>await StartSelectedAsync();
        // The single-run button and F5 share this UI guard. Group/batch execution has a distinct, explicit range.
        internal async Task<bool> StartSelectedAsync()
        {
            if(!IsSelectedScenarioVisible)
            {
                Model.ShowNotice(Model.Scenario is { } scenario
                    ?$"현재 선택 {scenario.Id}이(가) 검색 또는 그룹 목록에 없습니다. 검색을 지우거나 표시된 시나리오를 선택한 뒤 실행하세요."
                    :"실행할 시나리오를 선택하세요.");
                return false;
            }
            if(!Model.CanStartButton)return false;
            StopPreview();await Model.StartAsync();return true;
        }
        private async void RepeatRun(object sender,RoutedEventArgs e)
        {
            var dialog=new RepeatDialog(_dark){Owner=this};
            if(dialog.ShowDialog()==true) {StopPreview();await Model.RepeatAsync(dialog.Count);}
        }
        private async void SeriesRun(object sender,RoutedEventArgs e)
        {
            StopPreview();await Model.RunRemainingAsync();
        }
        private void StopRun(object sender,RoutedEventArgs e)=>Model.Stop();
        /// <summary>워크플로우 탭에는 중지 단추가 따로 있으므로 다른 탭에서만 보인다.</summary>
        private void ShowStop()=>StopAnywhereButton.Visibility=Model.IsRunning&&Tabs.SelectedIndex!=1?Visibility.Visible:Visibility.Collapsed;
        static MainWindow()=>EventManager.RegisterClassHandler(typeof(Window),PreviewKeyDownEvent,new KeyEventHandler((sender,e)=>
        {
            if(sender is not Window window)return;
            if(e.Key==Key.F5&&Keyboard.Modifiers==ModifierKeys.Shift&&StopFrom(window))e.Handled=true;
            if(e.Key==Key.F1&&HelpTopic.Of(window) is { } topic){ShowHelp(window,topic);e.Handled=true;}
        }));
        /// <summary>다른 창이 덮고 있어도 시험을 멈춘다. 도움말과 질문만 닫고(질문은 취소), 내용을 적는 창은 그대로 둔다.</summary>
        internal static bool StopFrom(Window window)
        {
            Window? at=window.Owner;
            while(at is not null and not MainWindow)at=at.Owner;
            if(window is MainWindow||at is not MainWindow main||!main.Model.IsRunning)return false;
            main.Model.Stop();
            if(window is HelpWindow or ConfirmDialog)window.Close();
            return true;
        }
        private async void TurnOff(object sender,RoutedEventArgs e)=>await Model.TurnOffAsync();
        private void ToggleRecord(object sender,RoutedEventArgs e) {StopPreview();Model.ToggleRecord();}
        private void AnswerPass(object sender,RoutedEventArgs e)=>Answer(StepResult.Pass);
        private void AnswerFail(object sender,RoutedEventArgs e)=>Answer(StepResult.Fail);
        private void AnswerUnknown(object sender,RoutedEventArgs e)=>Answer(StepResult.Unchecked);
        private void Answer(StepResult result) {Model.Answer(result,AnswerNote.Text);AnswerNote.Clear();}
        private void FinishStep(object sender,RoutedEventArgs e)=>Model.Finish();
        private void MissStep(object sender,RoutedEventArgs e)=>Model.Miss();
        private async void CloseWindow(object? sender,CancelEventArgs e)
        {
            if(_closeApproved)return;
            e.Cancel=true;
            if(_closing)return;
            _closing=true;
            try
            {
                if(Model.IsRunning)
                {
                    if(!Model.Confirm("시험 중지 및 닫기","시험을 중지하고 닫을까요? 설비가 물리적으로 정지하지 않습니다."))return;
                    await Model.StopAndWaitAsync();
                }
                bool leave=Model.HasResidual;
                if(leave && !Model.Confirm("남은 신호 확인",$"신호가 남았습니다: {Model.ResidualText}\n닫은 뒤에는 이 테스터에서 끌 수 없습니다.")) return;
                if(!Model.MayLoseUnsaved()) return;
                if(_connections.Unsaved is {Count:>0} unsaved)
                {
                    if(pending!=null)
                    {
                        var answer=MessageBox.Show(this,"프로젝트 전환 전 변경한 설정을 저장하시겠습니까?\n"+string.Join(", ",unsaved)+
                            "\n예: 저장/아니요: 버리기/취소: 현재 프로젝트 유지","미저장 설정",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.Cancel);
                        var choice=answer==MessageBoxResult.Yes?UnsavedSettingsChoice.Save:answer==MessageBoxResult.No?UnsavedSettingsChoice.Discard:UnsavedSettingsChoice.Cancel;
                        if(!_connections.ResolveUnsaved(choice))
                        {
                            if(choice==UnsavedSettingsChoice.Save)Model.ShowNotice("설정을 저장하지 못했습니다. 현재 프로젝트를 유지합니다.");
                            return;
                        }
                    }
                    else if(!Model.Confirm("저장하지 않고 닫기",$"저장하지 않은 시뮬레이터 설정 변경이 있습니다: {string.Join(", ",unsaved)}\n닫으면 변경한 내용은 사라집니다."))return;
                }
                SavePlace();
                if(pending!=null)
                    Replacement=PrepareProject(pending.Choice,TesterFolder.Current,Path.Combine(AppContext.BaseDirectory,"profiles"));
                await Model.CloseAsync(leave);
                _closeApproved=true;
                _ = Dispatcher.BeginInvoke(new Action(Close));
            }
            catch(Exception error) {BenchDialogs.Tell(this,"창을 닫지 못함",error.Message,VisualTone.Danger);}
            finally
            {
                pending=null;
                _closing=false;
                if(!_closeApproved && Replacement!=null)
                {
                    var discarded=Replacement;
                    Replacement=null;
                    await discarded.Model.DisposeAsync();
                    discarded._closeApproved=true;
                    discarded.Close();
                }
            }
        }
        internal void SelectScenario()=>Tabs.SelectedIndex=1;
        /// <summary>연결 상태와 목록을 보인다. 시뮬레이터 설정을 보던 중이어도 목록으로 돌아온다.</summary>
        internal void ShowLinks(){_connections.Show(ConnectionPage.LinkState);Tabs.SelectedIndex=0;}
        internal void ShowSimulatorSettings(){_connections.ShowSettings();Tabs.SelectedIndex=0;}

        private async void HandleKeys(object sender,KeyEventArgs e)
        {
            if(e.Key==Key.F1){Help();e.Handled=true;return;}
            if(e.Key==Key.P&&Keyboard.Modifiers==(ModifierKeys.Control|ModifierKeys.Shift)){ShowPalette(false);e.Handled=true;return;}
            if(e.Key==Key.P&&Keyboard.Modifiers==ModifierKeys.Control){ShowPalette(true);e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key is Key.D1 or Key.D2 or Key.D3 or Key.D4)
            {if(e.Key==Key.D1)ShowLinks();else if(e.Key==Key.D4)ShowSimulatorSettings();else Tabs.SelectedIndex=e.Key==Key.D2?1:2;e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.R && Model.CanReloadProfile)
            {ReloadProfile(sender,e);e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.O && Model.CanChangeSelection)
            {OpenProfile(sender,e);e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.F && SearchNow() is { IsEnabled:true } search)
            {search.Focus();search.SelectAll();e.Handled=true;return;}
            if(Keyboard.Modifiers==ModifierKeys.Shift && e.Key==Key.F5)
            {Model.Stop();e.Handled=true;return;}
            if(e.Key==Key.F5 && Tabs.SelectedIndex==1 && (Model.CanStartButton||!IsSelectedScenarioVisible))
            {e.Handled=true;await StartSelectedAsync();return;}
            if(Keyboard.FocusedElement is TextBox or PasswordBox or ComboBox)return;
            if(Model.IsAnswering && Keyboard.Modifiers==ModifierKeys.None && e.Key is Key.D1 or Key.D2 or Key.D3)
            {Answer(e.Key==Key.D1?StepResult.Pass:e.Key==Key.D2?StepResult.Fail:StepResult.Unchecked);e.Handled=true;return;}
            if(Tabs.SelectedIndex==1 && Model.CanChangeSelection && Keyboard.FocusedElement is not DataGridCell and not ListBoxItem)
            {
                if(e.Key==Key.Left){StopPreview();Model.Move(-1);e.Handled=true;}
                else if(e.Key==Key.Right){StopPreview();Model.Move(1);e.Handled=true;}
            }
        }
        private void RestorePlace()
        {
            Rect room=SystemParameters.WorkArea;
            MinWidth=Math.Min(MinWidth,room.Width);MinHeight=Math.Min(MinHeight,room.Height);
            Width=Math.Min(Width,room.Width);Height=Math.Min(Height,room.Height);
            if(_memory.Place is { Length:4 } place && place[0] is double x && place[1] is double y && place[2] is double width && place[3] is double height &&
                width>=MinWidth && height>=MinHeight &&
                new Rect(SystemParameters.VirtualScreenLeft,SystemParameters.VirtualScreenTop,SystemParameters.VirtualScreenWidth,SystemParameters.VirtualScreenHeight)
                    .IntersectsWith(new Rect(x,y,Math.Min(width,200),Math.Min(height,32))))
            {
                WindowStartupLocation=WindowStartupLocation.Manual;
                Left=x;Top=y;Width=Math.Min(width,room.Width);Height=Math.Min(height,room.Height);
            }
            if(_memory.Maximized)WindowState=WindowState.Maximized;
        }

        private void SavePlace()
        {
            SetFocusLayout(false);
            Model.RememberChoices(_memory);
            SaveCanvasLayout();
            SaveShellLayout();
            _memory.Dark=_dark;_memory.Tab=Tabs.SelectedIndex;_memory.ConnectionSection=_connections.Current;_memory.Maximized=WindowState==WindowState.Maximized;
            Rect area=WindowState==WindowState.Normal?new Rect(Bcl.IsFinite(Left)?Left:0,Bcl.IsFinite(Top)?Top:0,Width,Height):RestoreBounds;
            if(!area.IsEmpty && new[]{area.X,area.Y,area.Width,area.Height}.All(Bcl.IsFinite))_memory.Place=new[]{area.X,area.Y,area.Width,area.Height};
            foreach(var table in _tableLayouts)table.Save(_tables);
            _memory.Tables=$"{_tables}";
            if(_memory.Save(_memoryPath) is string error)Model.ShowNotice(error);
        }

        internal void ComeForward()
        {
            if(WindowState==WindowState.Minimized)WindowState=_lastVisibleState;
            Activate();
        }

        private void Help()
        {
            ShowHelp(this,TopicNow(),TroubleNow());
        }
        /// <summary>보고 있는 탭의 도움말.</summary>
        /// <summary>보고 있는 화면의 찾기 칸. 찾기가 없는 화면이면 null.</summary>
        internal TextBox? SearchNow()=>Tabs.SelectedIndex switch
        {
            0=>TopicNow()==HelpTopic.Links?_connections.Links.Search:null,
            1=>ScenarioSearch,
            _=>ResultView.Search,
        };
        internal HelpTopic TopicNow()=>Tabs.SelectedIndex switch{1=>HelpTopic.Workflow,2=>HelpTopic.Results,_=>_connections.Current==ConnectionPage.LinkState?HelpTopic.Links:HelpTopic.Settings};
        /// <summary>화면에 보이는 시험이 OK로 끝나지 않았으면 그 원인과 할 일.</summary>
        internal Trouble? TroubleNow()=>Tabs.SelectedIndex switch{1=>Model.IsRunning?null:TroubleHelp.Of(Model.Record),2=>Model.SelectedTrouble,_=>null};
        internal static void ShowHelp(Window owner,HelpTopic topic,Trouble? now=null)=>new HelpWindow(topic,now){Owner=owner}.ShowDialog();
    }
}
