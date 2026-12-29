using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using NexaEmulator.Logs;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;

namespace NexaEmulator.Desktop
{
    /// <summary>
    /// 로그에서 워크플로우를 만들기 전에 쓸 태그와 순서를 보여 준다. SECS 시뮬레이터의 변환 창과 넣는 법(붙여 넣기, 열기, 끌어다 놓기)과 고르는 칸이 같다.
    /// 만들기를 누르면 <c>DialogResult</c>가 참이고 <see cref="Made"/>에 결과가 있다. 파일에 쓰는 것은 부른 쪽이다.
    /// </summary>
    public partial class FromLogWindow : Window
    {
        /// <summary>파일이 이보다 길면 글 상자에는 앞부분만 보인다(읽는 것은 전체다).</summary>
        public const int ShownTextLimit = 200000;

        private readonly string _device;
        private readonly TagCatalog _catalog;
        private readonly IReadOnlyList<WorkflowModel?> _others;
        private readonly string _id;
        private readonly string _name;
        private readonly IReadOnlyList<PlcLogFormat> _formats;
        private readonly DispatcherTimer _typing = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };

        /// <summary>끈 태그. 로그나 시각을 바꿔도 이어진다.</summary>
        private readonly HashSet<string> _off = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private string _text = string.Empty;
        private PlcLogFile? _log;
        private LogSteps? _found;
        private bool _loading;

        /// <param name="others">이 장치의 워크플로우들. 같은 태그에 저절로 쓰는 것이 있으면 알린다.</param>
        /// <param name="id">만들 워크플로우의 id.</param>
        /// <param name="layout">표의 열 너비·순서를 되살리고, 닫을 때 바뀐 것을 넣는다.</param>
        public FromLogWindow(string device, TagCatalog catalog, IReadOnlyList<WorkflowModel?> others, string id, string name, IReadOnlyList<PlcLogFormat> formats, LayoutStore layout)
        {
            _device = device;
            _catalog = catalog;
            _others = others;
            _id = id;
            _name = name;
            _formats = formats;
            _loading = true;
            InitializeComponent();
            FormatBox.ItemsSource = formats;
            FormatBox.SelectedIndex = 0;
            _loading = false;
            var tags = new GridLayout(TagGrid, "FromLogTags", layout);
            var lines = new GridLayout(LineGrid, "FromLogLines", layout);
            Closed += (s, e) =>
            {
                _typing.Stop();
                tags.Save(layout);
                lines.Save(layout);
            };
            _typing.Tick += (s, e) => LoadText(LogBox.Text);
            Frame.Description = "장치 " + device + " · 설비가 바꾼 값은 쓰기, 클라이언트가 쓴 값은 기다리기. 트리거는 수동.";
            ShowLog();
            DesignTheme.Follow(this);
            Loaded += (s, e) => LogBox.Focus();
        }

        /// <summary>만든 워크플로우. 쓸 줄이 없거나 만들 수 없으면 null.</summary>
        public WorkflowFromLog? Made { get; private set; }

        /// <summary>배율이 크거나 모니터가 작아도 아래쪽 단추가 화면 안에 있게 한다.</summary>
        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            ScreenFit.Apply(this);
        }

        /// <summary>글을 읽는다. 형식은 가장 잘 읽히는 것을 고른다.</summary>
        public void LoadText(string text, string? title = null)
        {
            _typing.Stop();
            _text = text;
            _log = text.Trim().Length == 0 ? null : PlcLog.Detect(text, _formats);
            _loading = true;
            if (_log != null) FormatBox.SelectedItem = _formats.FirstOrDefault(f => f == _log.Format) ?? _formats[0];
            var cut = text.Length > ShownTextLimit;
            var shown = cut ? text.Substring(0, ShownTextLimit) : text;
            if (LogBox.Text != shown) LogBox.Text = shown;
            LogBox.IsReadOnly = cut; // 앞부분만 고치면 나머지가 사라진다.
            _loading = false;
            SourceText.Text = title is null ? string.Empty : cut ? title + " (앞부분만 표시, 읽기는 전체)" : title;
            ShowLog();
        }

        public void LoadFile(string path)
        {
            var name = Path.GetFileName(path);
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                LoadText(PlcLog.ReadText(path), name);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Frame.Note = "로그 파일 열기 실패: " + name + ". " + ex.Message;
            }
            finally
            {
                Mouse.OverrideCursor = null;
            }
        }

        /// <summary>읽은 로그의 드라이버를 보이고 순서를 다시 만든다.</summary>
        private void ShowLog()
        {
            var drivers = _log?.Devices ?? Array.Empty<string>();
            _loading = true;
            DriverBox.ItemsSource = drivers;
            DriverBox.SelectedItem = drivers.FirstOrDefault(d => string.Equals(d, _device, StringComparison.OrdinalIgnoreCase));
            _loading = false;
            DriverPanel.Visibility = drivers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            WriterBox.IsEnabled = _log?.Format != PlcLogFormat.Comm;
            LogHint.Visibility = LogBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            ShowTags();
        }

        private void ShowTags()
        {
            _found = null;
            var problem = _log is null ? null : _log.Entries.Count == 0 ? "태그 값이 적힌 줄 없음. 로그 형식 확인." : null;
            var entries = _log is null ? null : DriverBox.Items.Count > 1 && DriverBox.SelectedItem is null ? null : WorkflowFromLog.EntriesOf(_log, DriverBox.SelectedItem as string ?? _device);
            if (_log != null && problem is null && entries is null) problem = "로그에 드라이버가 여럿. 이 장치의 드라이버 선택 필요.";
            var (from, to) = (Range(FromBox), Range(ToBox));
            if (entries != null && problem is null)
            {
                try
                {
                    _found = WorkflowFromLog.Resolve(PlcLog.Select(entries, from, to), _catalog, WriterBox.SelectedIndex == 1);
                }
                catch (ArgumentException)
                {
                    problem = "시각을 읽지 못함. HH:mm:ss 또는 yyyy-MM-dd HH:mm:ss로 입력(날짜는 로그에 있을 때만).";
                }
            }

            foreach (var row in TagRows) row.PropertyChanged -= OnTagSwitched;
            var rows = (_found?.Steps ?? Array.Empty<LogStep>()).GroupBy(s => s.Block)
                .Select(g => new LogTagRow(g.Key, g.Count(s => !s.ByClient), g.Count(s => s.ByClient), !_off.Contains(g.Key.Name))).ToList();
            foreach (var row in rows) row.PropertyChanged += OnTagSwitched;
            TagGrid.ItemsSource = rows;
            ShowLines(problem);
        }

        private IEnumerable<LogTagRow> TagRows => TagGrid.ItemsSource as IEnumerable<LogTagRow> ?? Enumerable.Empty<LogTagRow>();

        /// <summary>고른 태그의 순서와 만들 노드 수를 보인다.</summary>
        private void ShowLines(string? problem = null)
        {
            var on = new HashSet<PlcBlock>(TagRows.Where(r => r.IsOn).Select(r => r.Block));
            var steps = _found?.Steps.Where(s => on.Contains(s.Block)).ToList() ?? new List<LogStep>();
            var excluded = _found?.Excluded ?? Array.Empty<ExcludedLine>();
            Made = null;
            if (steps.Count > 0)
            {
                try
                {
                    Made = WorkflowFromLog.Build(steps, _id, _name);
                }
                catch (FormatException)
                {
                    problem = "노드가 " + WorkflowFromLog.MaxNodes + "개를 넘음. 태그나 시각을 골라 줄이기.";
                }
            }

            ExcludedOnlyBox.IsEnabled = excluded.Count > 0;
            ExcludedOnlyBox.Content = excluded.Count > 0 ? "제외한 줄만(" + excluded.Count + "건)" : "제외한 줄만";
            if (excluded.Count == 0) ExcludedOnlyBox.IsChecked = false;
            var lines = excluded.Select(e => new LogLineRow(e));
            if (ExcludedOnlyBox.IsChecked != true) lines = lines.Concat(steps.Select(s => new LogLineRow(s, Made?.Unchanged.Contains(s) == true)));
            LineGrid.ItemsSource = lines.OrderBy(r => r.Line).ToList();

            var total = TagRows.Count();
            AllBox.IsEnabled = total > 0;
            AllBox.IsChecked = total > 0 && on.Count == total ? true : on.Count == 0 ? false : (bool?)null;
            MakeButton.IsEnabled = Made != null;
            Frame.Note = problem ?? (Made is null ? _log is null ? string.Empty : "만들 값 없음. 태그 선택 확인." : Summary(Made));
        }

        private string Summary(WorkflowFromLog made)
        {
            var text = "'" + _name + "' · 노드 " + made.Model.Nodes.Count + "개(값 쓰기 " + made.WriteCount + "건, 기다리기 " + made.WaitCount + "건, 시간 간격 " + made.DelayCount + "개)" +
                (made.Unchanged.Count == 0 ? string.Empty : " · 변화 없는 값 " + made.Unchanged.Count + "건 제외");
            var overlaps = WorkflowFromLog.WritersOfSame(made.Model, _others, _catalog);
            return overlaps.Count == 0 ? text : text + Environment.NewLine + "같은 태그에 저절로 쓰는 워크플로우 있음. 실행 전에 자동 실행 끄기: " + string.Join(", ", overlaps.Take(3)) + (overlaps.Count > 3 ? " 외 " + (overlaps.Count - 3) + "개" : string.Empty);
        }

        private static string? Range(TextBox box) => box.Text.Trim().Length == 0 ? null : box.Text;

        private void OnTagSwitched(object? sender, PropertyChangedEventArgs e)
        {
            Remember((LogTagRow)sender!);
            if (!_loading) ShowLines();
        }

        private void Remember(LogTagRow row)
        {
            if (row.IsOn) _off.Remove(row.Name);
            else _off.Add(row.Name);
        }

        private void Switch(IEnumerable<LogTagRow> rows, bool on)
        {
            _loading = true;
            foreach (var row in rows.ToList()) row.IsOn = on;
            _loading = false;
            ShowLines();
        }

        private void OnAllClicked(object sender, RoutedEventArgs e) => Switch(TagRows, TagRows.Any(r => !r.IsOn));

        /// <summary>Space로 고른 줄을 켜고 끈다(SECS 시뮬레이터의 변환 창과 같다).</summary>
        private void OnTagKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Space || TagGrid.SelectedItems.Count == 0) return;
            var rows = TagGrid.SelectedItems.OfType<LogTagRow>().ToList();
            Switch(rows, rows.Any(r => !r.IsOn));
            e.Handled = true;
        }

        private void OnExcludedOnly(object sender, RoutedEventArgs e) => ShowLines();

        private void OnLogChanged(object sender, TextChangedEventArgs e)
        {
            if (_loading) return;
            LogHint.Visibility = LogBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            _typing.Stop();
            _typing.Start();
        }

        private void OnFormatChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _log is null || !(FormatBox.SelectedItem is PlcLogFormat format)) return;
            try
            {
                _log = new PlcLogFile(format, PlcLog.Read(_text, format));
            }
            catch (RegexMatchTimeoutException)
            {
                _log = new PlcLogFile(format, Array.Empty<PlcLogEntry>());
            }

            ShowLog();
        }

        private void OnChoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_loading) ShowTags();
        }

        private void OnRangeChanged(object sender, TextChangedEventArgs e)
        {
            if (!_loading) ShowTags();
        }

        private void OnOpenFile(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "로그 파일 (*.log;*.txt;*.csv)|*.log;*.txt;*.csv|모든 파일 (*.*)|*.*", Title = "로그 열기" };
            if (dialog.ShowDialog(this) == true) LoadFile(dialog.FileName);
        }

        protected override void OnPreviewDragOver(DragEventArgs e)
        {
            base.OnPreviewDragOver(e);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        protected override void OnPreviewDrop(DragEventArgs e)
        {
            base.OnPreviewDrop(e);
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0) return;
            e.Handled = true;
            LoadFile(files[0]);
        }

        private void OnMake(object sender, RoutedEventArgs e)
        {
            if (_typing.IsEnabled) LoadText(LogBox.Text); // 방금 적은 글까지 읽는다.
            if (Made != null) DialogResult = true;
        }
    }

    /// <summary>로그에 나온 태그 한 줄.</summary>
    public sealed class LogTagRow : INotifyPropertyChanged
    {
        private bool _isOn;

        public LogTagRow(PlcBlock block, int writes, int waits, bool isOn)
        {
            Block = block;
            Writes = writes;
            Waits = waits;
            _isOn = isOn;
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public PlcBlock Block { get; }

        public string Name => Block.Name;

        public int Writes { get; }

        public int Waits { get; }

        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value) return;
                _isOn = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsOn)));
            }
        }
    }

    /// <summary>로그 한 줄이 할 일, 또는 제외한 이유.</summary>
    public sealed class LogLineRow
    {
        /// <param name="unchanged">앞 값과 같아 노드로 만들지 않는 줄인지.</param>
        public LogLineRow(LogStep step, bool unchanged) : this(step.Entry, unchanged ? "변화 없음" : step.ByClient ? "기다리기" : "값 쓰기",
            unchanged ? VisualTone.Neutral : step.ByClient ? VisualTone.Info : VisualTone.Success, step.Block.Name, step.ValuesText)
        {
        }

        public LogLineRow(ExcludedLine line) : this(line.Entry, "제외", VisualTone.Danger, line.Entry.Tag, line.Reason)
        {
        }

        private LogLineRow(PlcLogEntry entry, string kind, VisualTone tone, string tag, string text)
        {
            Line = entry.Line;
            var time = entry.Time ?? string.Empty;
            time = time.Substring(time.LastIndexOfAny(new[] { ' ', 'T', ',' }) + 1);
            Time = time.Length > 12 ? time.Substring(0, 12) : time;
            Kind = kind;
            Tone = tone;
            Tag = tag;
            Text = text;
        }

        public int Line { get; }

        /// <summary>날짜를 뺀 시각(밀리초까지).</summary>
        public string Time { get; }

        public string Kind { get; }

        public VisualTone Tone { get; }

        public string Tag { get; }

        public string Text { get; }
    }
}
