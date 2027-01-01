using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using NexaTestBench.Core;
using System.ComponentModel;
using System.IO;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Wpf;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _play = new() { Interval = TimeSpan.FromMilliseconds(1500) };
    private bool _dark, _closing, _closeApproved, _waveOpen=true;
    private WindowState _lastVisibleState=WindowState.Normal;
    private readonly WindowPrefs _memory;
    private readonly string _memoryPath;
    private readonly DispatcherTimer _clock = new() { Interval=TimeSpan.FromMilliseconds(100) };
    private double _speed = 1;
    public BenchViewModel Model { get; }

    public MainWindow(BenchViewModel model)
    {
        Model = model;
        InitializeComponent();
        SimulatorSettingsHost.Content = new SimulatorSettingsPage(Model.DataFolder);
        Title=$"NexaTestBench • WPF {TesterVersion.Current}";
        _memoryPath=Path.Combine(model.DataFolder,"window-wpf.json");
        _memory=WindowPrefs.Load(_memoryPath);
        model.RestoreChoices(_memory);
        DataContext = model;
        _dark=_memory.Dark;ApplyTheme();
        InitializeSharedCanvas();
        InitializeShell();
        void ShowLabelStart()
        {
            LabelStart.Visibility = Model.Scenario?.Id == "label-test" ? Visibility.Visible : Visibility.Collapsed;
            RealityLineStart.Visibility = Model.Scenario?.Id == "label-test" && Model.Profile?.Profile.Id == "label-combined"
                ? Visibility.Visible : Visibility.Collapsed;
        }
        ShowLabelStart();
        Model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BenchViewModel.Scenario) || e.PropertyName == nameof(BenchViewModel.Profile)) ShowLabelStart(); };
        Tabs.SelectedIndex=Math.Clamp(_memory.Tab,0,3);
        Loaded+=(_,_)=>RestorePlace();
        StateChanged+=(_,_)=>{if(WindowState!=WindowState.Minimized)_lastVisibleState=WindowState;};
        Model.Confirm = (title,text)=>ConfirmDialog.Ask(this,title,text);
        _clock.Tick+=(_,_)=>{if(Model.IsRunning)Model.NotifyRunState();Model.Pulse();};
        _clock.Start();
        Closing+=CloseWindow;
        PreviewKeyDown+=HandleKeys;
        _play.Tick += (_, _) =>
        {
            if (Model.SelectedRow?.Number == Model.Rows.Count) StopPreview();
            else Model.Move(1);
        };
        Model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(BenchViewModel.Plan)) {StopPreview();UpdateWave();} };
        UpdateWave();
        Closed += (_, _) => { _play.Stop();_clock.Stop(); };
        AllowDrop = true;
        DragEnter+=(_,e)=>{e.Effects=Model.CanChangeSelection&&e.Data.GetDataPresent(DataFormats.FileDrop)?DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;};
        Drop += (_, e) => { if (e.Data.GetData(DataFormats.FileDrop) is string[] files) foreach(string file in files)if(!Model.OpenDropped(file))break; };
    }

    private ProjectDialog? pending;
    internal MainWindow? Replacement { get; private set; }
    internal BenchProject? Project { get; private set; }

    internal static MainWindow PrepareProject(BenchProject? project, string home, string samples)
    {
        if (project != null) project = new ProjectLibrary(home).Resolve(project);
        var model = new BenchViewModel(project?.Profiles ?? samples, project?.Data ?? home);
        try
        {
            if (project != null && model.Profile == null)
                throw new InvalidDataException("프로젝트에서 유효한 프로필을 열 수 없습니다.");
            var window = new MainWindow(model) { Project = project };
            if (project != null) window.Title += "  ·  " + project.Name;
            return window;
        }
        catch
        {
            // No connection has been opened during preparation.
            model.DisposeAsync().AsTask().GetAwaiter().GetResult();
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
        if (picker.ShowDialog(this) == true) Model.Open(picker.FileName);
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
    private void NewProfile(object sender,RoutedEventArgs e)=>Edit(true);
    private void Edit(bool fresh)
    {
        if(Model.Editor(fresh) is not { } workspace)return;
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
        BenchTheme.Apply(this,_dark);
        ThemeButton.Icon=_dark?BenchIcons.Sun:BenchIcons.Moon;Say(ThemeButton,_dark?"밝은 화면으로":"어두운 화면으로");
        ScenarioCanvas.Redraw();
        InvalidateVisual();
        ScenarioSequence.InvalidateVisual();ScenarioSignals.InvalidateVisual();
    }
    private async void StartRun(object sender,RoutedEventArgs e) { StopPreview(); await Model.StartAsync(); }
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
            SavePlace();
            if (pending != null)
                Replacement = PrepareProject(pending.Choice, TesterFolder.Current, Path.Combine(AppContext.BaseDirectory, "profiles"));
            await Model.CloseAsync(leave);
            _closeApproved=true;
            _ = Dispatcher.BeginInvoke(new Action(Close));
        }
        catch(Exception error) {MessageBox.Show(this,error.Message,"닫지 못했습니다");}
        finally
        {
            _closing = false;
            pending = null;
            if (!_closeApproved && Replacement != null)
            {
                await Replacement.Model.DisposeAsync();
                Replacement._closeApproved = true;
                Replacement.Close();
                Replacement = null;
            }
        }
    }
    internal void SelectScenario()=>Tabs.SelectedIndex=1;

    private async void HandleKeys(object sender,KeyEventArgs e)
    {
        if(e.Key==Key.F1){Help();e.Handled=true;return;}
        if(Keyboard.Modifiers==ModifierKeys.Control && e.Key is Key.D1 or Key.D2 or Key.D3 or Key.D4)
        {Tabs.SelectedIndex=e.Key==Key.D1?0:e.Key==Key.D2?1:e.Key==Key.D3?2:3;e.Handled=true;return;}
        if(Keyboard.Modifiers==ModifierKeys.Control && e.Key==Key.O && Model.CanChangeSelection)
        {OpenProfile(sender,e);e.Handled=true;return;}
        if(Keyboard.Modifiers==ModifierKeys.Shift && e.Key==Key.F5)
        {Model.Stop();e.Handled=true;return;}
        if(e.Key==Key.F5 && Tabs.SelectedIndex==1 && Model.CanStartButton)
        {StopPreview();e.Handled=true;await Model.StartAsync();return;}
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
        if(_memory.Place is [double x,double y,double width,double height] &&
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
        Model.RememberChoices(_memory);
        SaveCanvasLayout();
        SaveShellLayout();
        _memory.Dark=_dark;_memory.Tab=Tabs.SelectedIndex;_memory.Maximized=WindowState==WindowState.Maximized;
        Rect area=WindowState==WindowState.Normal?new Rect(double.IsFinite(Left)?Left:0,double.IsFinite(Top)?Top:0,Width,Height):RestoreBounds;
        if(!area.IsEmpty && new[]{area.X,area.Y,area.Width,area.Height}.All(double.IsFinite))_memory.Place=[area.X,area.Y,area.Width,area.Height];
        if(_memory.Save(_memoryPath) is string error)Model.ShowNotice(error);
    }

    internal void ComeForward()
    {
        if(WindowState==WindowState.Minimized)WindowState=_lastVisibleState;
        Activate();
    }

    private void Help()
    {
        MessageBox.Show(this,"Ctrl+1/2/3 연결·시나리오·결과\nCtrl+O 프로필 열기\nF5 시험 시작, Shift+F5 중지\n1/2/3 판정 응답\n←/→ 단계 이동\n\n미리보기는 실제 통신하지 않습니다. 시험 중지는 설비의 물리적 정지가 아닙니다.","NexaTestBench 도움말");
    }
}
