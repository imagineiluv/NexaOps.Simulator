using System;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaOps.Common;
using NexaOps.Common.Wpf;
using NexaSimulator.Configuration;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop
{
    /// <summary>
    /// SECS 시뮬레이터 창. 시뮬레이터 탭은 SMD를 고치고 HSMS로 메시지를 주고받는다. 로그 뷰어 탭은 로그 파일을 열어 보고
    /// SMD와 비교하고, 로그에서 SMD를 만든다. 시나리오 탭은 정해 둔 순서로 메시지를 주고받는다. GEM 절차는 하지 않고 메시지만 다룬다.
    /// </summary>
    public partial class SecsWindow : Window
    {
        private const string SmdFilter = "SMD 파일 (*.smd;*.xml)|*.smd;*.xml|모든 파일 (*.*)|*.*";
        private const string LogFilter = "로그 파일 (*.log;*.txt)|*.log;*.txt|모든 파일 (*.*)|*.*";

        private readonly LayoutStore _layout;
        private readonly SecsLogWriter _logWriter;
        private readonly GridLayout[] _gridLayouts = Array.Empty<GridLayout>();

        /// <summary>창을 닫았는지. 닫은 뒤에 도착한 통신 사건은 버린다.</summary>
        private bool _closed;

        /// <summary>칸을 코드로 채우는 동안 참이다. 그동안의 변경 사건은 사람이 고친 것으로 보지 않는다.</summary>
        private bool _loading;
        public bool IsEditOnly { get; }

        /// <param name="layout">연결 설정과 칸 너비를 기억하는 곳(창이 닫힌 뒤 SimulatorStartup이 파일에 쓴다).</param>
        /// <param name="logFolder">주고받은 메시지를 적을 폴더. 비우면 사용자 폴더의 logs(%LOCALAPPDATA%\NexaSimulator\logs).</param>
        /// <param name="formatFolders">로그 형식 파일(*.json)을 찾을 폴더들. 비우면 사용자 폴더와 예제 폴더.</param>
        /// <param name="keepDays">기록 파일을 두는 날수. 비우면 14일.</param>
        /// <param name="scenarioFolder">기억한 폴더가 없을 때 열 시나리오 폴더. 비우면 사용자 폴더의 scenarios.</param>
        public SecsWindow(LayoutStore layout, string? logFolder = null, string[]? formatFolders = null, int? keepDays = null, string? scenarioFolder = null, bool editOnly = false)
        {
            IsEditOnly = editOnly;
            _layout = layout ?? throw new ArgumentNullException(nameof(layout));
            _logWriter = new SecsLogWriter(logFolder, keepDays ?? LogSettings.DefaultKeepDays);
            InitializeComponent();
            _side = new SideFold(MessageColumn, SideButton, ShowSidebar);
            ScenarioSidebar.Child = ScenarioPane.TakeSidePart();
            DesignTheme.Follow(this);
            VersionText.Text = BuildInfo.Display;
            System.Windows.Automation.AutomationProperties.SetName(VersionText, "버전 " + BuildInfo.Display);
            VersionText.ToolTip = SimulatorProduct.Line;
            Title = "NexaSimulator " + BuildInfo.Version + " — SECS 시뮬레이터";
            SourceInitialized += (s, e) =>
            {
                ThemeManager.ApplyTitleBar(this);
                ScreenFit.Apply(this);
            };
            WindowPlace.Restore(this, _layout, "secs.window");
            _logWriter.Failed += text => Dispatcher.BeginInvoke(new Action(() => Notify(NoticeLevel.Warning, text)));

            _loading = true;
            try
            {
                (ThemeManager.IsDark ? DarkThemeButton : LightThemeButton).IsChecked = true;
                InitSession();
                InitSmd();
                InitViewer(formatFolders ?? DefaultFormatFolders());
                InitScenarios(scenarioFolder);
            }
            finally
            {
                _loading = false;
            }

            // 표의 열 너비·순서·숨김을 기억한다.
            _gridLayouts = new[]
            {
                new GridLayout(MessageGrid, "SecsMessages", _layout),
                new GridLayout(LiveGrid, "SecsLive", _layout, keepsSort: false),
                new GridLayout(ViewerGrid, "SecsViewer", _layout),
                new GridLayout(ScenarioPane.StepGrid, "SecsScenarioSteps", _layout),
            };

            Notices.Cleared += (s, e) => NoticeBar.Close();
            Tabs.SelectionChanged += OnTabChanged;
            PreviewKeyDown += OnWindowKeyDown;
            Closing += OnWindowClosing;
            Closed += OnWindowClosed;
        }

        /// <summary>밝은 화면과 어두운 화면을 바꾼다. 고른 것은 다음에 띄울 때도 쓴다(사용자 폴더의 theme.txt).</summary>
        internal void ShowOfflineWorkspace(OfflineWorkspace workspace)
        {
            Title += " · " + workspace.Link.Name + " (편집 전용)";
            OfflineWorkspaceBanner.Visibility = Visibility.Visible;
            OfflineWorkspaceText.Text = "편집 전용 · 연결/전송/시나리오 실행 차단 · " + workspace.Link.Name +
                " · YAML 설정 읽기 전용 (TestBench 설정에서 편집). SMD·시나리오 파일만 명시적 저장";
            OfflineWorkspaceBanner.ToolTip = workspace.SettingsPath;
            if (workspace.ScenarioFolder == null)
            {
                ScenarioTab.IsEnabled = false;
                OfflineWorkspaceText.Text += " · scenarioFolder 미설정";
            }
            if (workspace.SmdPath == null) OfflineWorkspaceText.Text += " · smdFile 미설정";
        }

        private void OnThemeChecked(object sender, RoutedEventArgs e)
        {
            if (!_loading)
            {
                ThemeManager.Apply(sender == DarkThemeButton);
                ScenarioPane.FlowCanvas.Redraw();
            }
        }

        // 지금 쓰는 창 위에 묻는다(로그로 보내기 창, 로그 변환 창에서도 부른다).
        private readonly IDialogs _dialogs = new WindowDialogs();

        /// <summary>
        /// 물음에 대신 답한다(시험용). 제목과 내용을 받는다. 예는 하기, 취소는 그만두기, 아니요는 저장하지 않고 진행하기(그런 단추가 없으면 그만두기)다.
        /// </summary>
        public Func<string, MessageBoxResult>? AskOverride { get; set; }

        /// <summary>사용자 형식 폴더와 프로그램 옆 예제 폴더(SecsCommands.DefaultFormatFolders).</summary>
        public static string[] DefaultFormatFolders() => SecsCommands.DefaultFormatFolders();

        /// <summary>알린다(메시지 상자 대신). 상태 줄에 보이고 알림 목록에 남긴다. 성공·경고·오류는 창 위 알림 막대에도 띄운다.</summary>
        private void Notify(NoticeLevel level, string title, string? detail = null) => Notify(level, title, detail, null, null);

        /// <summary>알림 막대에 단추 하나를 붙여 알린다.</summary>
        private void Notify(NoticeLevel level, string title, string? detail, string? action, Action? run)
        {
            var notice = Notices.Add(level, title, detail);
            StatusText.Text = notice.Time.ToString("HH:mm:ss ", CultureInfo.InvariantCulture) + title;
            StatusText.SetResourceReference(
                TextBlock.ForegroundProperty,
                level == NoticeLevel.Error ? "Nx.Danger" : level == NoticeLevel.Warning ? "Nx.Warning" : "Nx.TextMuted");
            if (!notice.ShowsBar) return;
            // 할 일이 따로 없으면 지나간 알림을 여는 단추다.
            NoticeBar.ActionText = action ?? "알림 목록";
            NoticeBar.ActionCommand = new RelayCommand(run ?? Notices.Open);
            NoticeBar.Show(DesignTheme.ToneOf(level), title, notice.Detail);
        }

        private DialogAnswer Ask(DialogQuestion question)
        {
            if (AskOverride is null) return _dialogs.Ask(question);
            var answer = AskOverride(question.Detail is null ? question.Title : question.Title + "\n" + question.Detail);
            return answer == MessageBoxResult.Yes ? DialogAnswer.Accept
                : answer == MessageBoxResult.No && question.AlternativeText != null ? DialogAnswer.Alternative
                : DialogAnswer.Cancel;
        }

        private void OnTabChanged(object sender, SelectionChangedEventArgs e)
        {
            // 탭 안의 표·목록이 일으킨 선택 사건도 여기로 올라온다.
            if (!ReferenceEquals(e.OriginalSource, Tabs)) return;
            ShowSidebar();
            if (ReferenceEquals(Tabs.SelectedItem, ViewerTab)) RefreshViewerIfStale();
        }

        private void OnRootSizeChanged(object sender, SizeChangedEventArgs e)
        {
            VersionText.Visibility = e.NewSize.Width < SideFold.VersionWidth ? Visibility.Collapsed : Visibility.Visible;
            _side.Resize(e.NewSize.Width);
        }

        private void ShowSidebar()
        {
            bool viewer = ReferenceEquals(Tabs.SelectedItem, ViewerTab);
            bool scenario = ReferenceEquals(Tabs.SelectedItem, ScenarioTab);
            // 로그 뷰어는 한 줄이 길어 옆 칸 없이 다 쓴다. 다른 탭은 옆 칸의 내용만 바뀐다.
            bool wide = viewer || _side.IsFolded;
            SideButton.IsEnabled = !viewer;
            ConnectionSidebar.Visibility = wide || scenario ? Visibility.Collapsed : Visibility.Visible;
            ScenarioSidebar.Visibility = scenario && !wide ? Visibility.Visible : Visibility.Collapsed;
            SidebarSplitter.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumn(Tabs, wide ? 0 : 1);
            Grid.SetColumnSpan(Tabs, wide ? 2 : 1);
        }

        /// <summary>닫아도 되는지 묻는다(저장 안 한 SMD와 시나리오). 그만두면 거짓.</summary>
        public bool ConfirmClose()
        {
            if (!ConfirmDiscardSmd() || !ScenarioPane.ConfirmDiscard()) return false;
            _smdDirty = false; // 버리기로 했다. 닫을 때 다시 묻지 않는다.
            _bodyTextPending = false;
            ScenarioPane.ForgetChanges();
            return true;
        }

        // 줄 목록을 바꾸면 표가 정렬을 버린다. 창을 만드는 동안에는 GridLayout이 아직 없고, 만들 때 스스로 되살린다.
        private void ApplySort(DataGrid grid) => _gridLayouts.FirstOrDefault(g => ReferenceEquals(g.Grid, grid))?.ApplySort();

        private void OnWindowClosing(object? sender, CancelEventArgs e)
        {
            if (!ConfirmDiscardSmd() || !ScenarioPane.ConfirmDiscard())
            {
                e.Cancel = true;
                return;
            }

            WindowPlace.Save(this, _layout, "secs.window");
            SaveSessionLayout();
            foreach (var grid in _gridLayouts) grid.Save(_layout);
            SaveSmdLayout();
            SaveViewerLayout();
            ScenarioPane.SaveLayout(_layout);
        }

        /// <summary>이름·Stream처럼 칸을 떠날 때 적용하는 값을 지금 적용한다(단축키는 칸을 떠나지 않는다).</summary>
        private void CommitFocusedEdit()
        {
            if (KindBox.IsKeyboardFocusWithin) KindBox.Commit();
            if (Keyboard.FocusedElement is TextBox box && (ReferenceEquals(box, NameBox) || ReferenceEquals(box, DescriptionBox)))
                OnHeaderEdited(box, new RoutedEventArgs());
        }

        private void OnWindowClosed(object? sender, EventArgs e)
        {
            _closed = true;
            StopSession();
            _engine.StopAll("창 닫음");
            _logWriter.Dispose();
        }

        private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

        private static string RoleName(NexaGEM.Abstractions.EquipmentRole role) => role == NexaGEM.Abstractions.EquipmentRole.Host ? "호스트" : "장비";
    }
}
