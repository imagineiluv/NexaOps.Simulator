using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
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
using NexaOps.Common;

namespace NexaEmulator.Desktop
{
    /// <summary>
    /// 로그에서 워크플로우를 만들기 전에 쓸 태그와 순서를 보여 준다. SECS 시뮬레이터의 변환 창과 넣는 법(붙여 넣기, 열기, 끌어다 놓기)과 고르는 칸이 같다.
    /// 만들기를 누르면 <c>DialogResult</c>가 참이고 <see cref="Made"/>에 결과가 있다. 파일에 쓰는 것은 부른 쪽이다.
    /// </summary>
    public partial class FromLogWindow : Window
    {
        /// <summary>글이 이보다 길면 글 상자에는 앞부분만 보인다(읽는 것은 전체다). 읽는 동안 창이 멈추지 않게 다른 스레드에서 읽는다.</summary>
        public const int ShownTextLimit = 200000;

        /// <summary>로그 값이 이보다 많으면 순서도 다른 스레드에서 만든다.</summary>
        private const int QuickEntryLimit = 5000;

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
        private string? _title;
        private PlcLogFile? _log;
        private LogSteps? _found;
        private bool _loading;

        /// <summary>하고 있는 읽기. 새 일을 시작하거나 창을 닫으면 그만둔다.</summary>
        private CancellationTokenSource? _work;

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
                _work?.Cancel();
                tags.Save(layout);
                lines.Save(layout);
            };
            _typing.Tick += async (s, e) => await LoadTextAsync(LogBox.Text);
            Frame.Description = "장치 " + device + " · 설비가 바꾼 값은 쓰기, 클라이언트가 쓴 값은 기다리기. 트리거는 수동.";
            _ = ShowLogAsync(); // 아직 로그가 없어 바로 끝난다.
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

        /// <summary>글을 읽는다. 형식은 가장 잘 읽히는 것을 고른다. 짧은 글은 돌아오기 전에 다 읽는다.</summary>
        public Task LoadTextAsync(string text) => ReadAsync(null, text.Length > ShownTextLimit, cancel => (text, Detect(text, cancel)));

        public Task LoadFileAsync(string path) => ReadAsync(Path.GetFileName(path), true, cancel =>
        {
            var text = PlcLog.ReadText(path);
            return (text, Detect(text, cancel));
        });

        private PlcLogFile? Detect(string text, CancellationToken cancel) => string.IsNullOrWhiteSpace(text) ? null : PlcLog.Detect(text, _formats, cancel);

        /// <summary>앞의 일을 그만두고 새 일을 시작한다.</summary>
        private CancellationToken StartWork()
        {
            _work?.Cancel();
            _work = new CancellationTokenSource();
            return _work.Token;
        }

        /// <param name="title">파일 이름. 붙여 넣은 글이면 null.</param>
        /// <param name="isLong">오래 걸릴 수 있는지. 다른 스레드에서 읽고, 그동안 창에 읽는 중이라고 보인다.</param>
        private async Task ReadAsync(string? title, bool isLong, Func<CancellationToken, (string Text, PlcLogFile? Log)> read)
        {
            _typing.Stop();
            var cancel = StartWork();
            (string Text, PlcLogFile? Log) result;
            try
            {
                if (isLong) ShowReading(true, title);
                result = isLong ? await Task.Run(() => read(cancel), cancel) : read(cancel);
            }
            catch (OperationCanceledException)
            {
                return; // 새로 시작한 일이 화면을 맡는다.
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                if (cancel.IsCancellationRequested) return;
                ShowReading(false);
                var showing = ShowTagsAsync(); // 앞의 로그로 돌아간다.
                var work = _work;
                await showing;
                if (work == _work) Frame.Note = "로그 파일 열기 실패: " + title + ". " + ErrorText.Of(ex);
                return;
            }

            if (cancel.IsCancellationRequested) return;
            ShowReading(false);
            await ShowTextAsync(result.Text, result.Log, title);
        }

        /// <summary>읽는 동안에는 고르는 칸을 막는다. 파일 열기는 열어 둔다(다른 파일을 열면 앞의 읽기를 그만둔다).</summary>
        private void ShowReading(bool isReading, string? title = null)
        {
            ReadingBar.Visibility = isReading ? Visibility.Visible : Visibility.Collapsed;
            ChoicePanel.IsEnabled = TagPanel.IsEnabled = !isReading;
            LogBox.IsReadOnly = isReading || _text.Length > ShownTextLimit;
            LogHint.Visibility = !isReading && LogBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (!isReading) return;
            Made = null;
            MakeButton.IsEnabled = false;
            Frame.Note = title is null ? "로그 읽는 중" : "로그 읽는 중: " + title;
        }

        private Task ShowTextAsync(string text, PlcLogFile? log, string? title)
        {
            _text = text;
            _title = title;
            _log = log;
            _loading = true;
            if (_log != null) FormatBox.SelectedItem = _formats.FirstOrDefault(f => f == _log.Format) ?? _formats[0];
            var cut = text.Length > ShownTextLimit;
            var shown = cut ? text.Substring(0, ShownTextLimit) : text;
            if (LogBox.Text != shown) LogBox.Text = shown;
            LogBox.IsReadOnly = cut; // 앞부분만 고치면 나머지가 사라진다.
            _loading = false;
            SourceText.Text = title is null ? string.Empty : cut ? title + " (앞부분만 표시, 읽기는 전체)" : title;
            return ShowLogAsync();
        }

        /// <summary>읽은 로그의 드라이버를 보이고 순서를 다시 만든다.</summary>
        private Task ShowLogAsync()
        {
            var drivers = _log?.Devices ?? Array.Empty<string>();
            _loading = true;
            DriverBox.ItemsSource = drivers;
            DriverBox.SelectedItem = drivers.FirstOrDefault(d => string.Equals(d, _device, StringComparison.OrdinalIgnoreCase));
            _loading = false;
            DriverPanel.Visibility = drivers.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
            WriterBox.IsEnabled = _log?.Format != PlcLogFormat.Comm;
            LogHint.Visibility = LogBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            return ShowTagsAsync();
        }

        private async Task ShowTagsAsync()
        {
            var cancel = StartWork();
            _found = null;
            var problem = _log is null ? null : _log.Entries.Count == 0 ? "태그 값이 적힌 줄 없음. 로그 형식 확인." : null;
            var entries = _log is null ? null : DriverBox.Items.Count > 1 && DriverBox.SelectedItem is null ? null : WorkflowFromLog.EntriesOf(_log, DriverBox.SelectedItem as string ?? _device);
            if (_log != null && problem is null && entries is null) problem = "로그에 드라이버가 여럿. 이 장치의 드라이버 선택 필요.";
            var (from, to) = (Range(FromBox), Range(ToBox));
            if (entries != null && problem is null)
            {
                var writerIsEquipment = WriterBox.SelectedIndex == 1;
                LogSteps Resolve() => WorkflowFromLog.Resolve(PlcLog.Select(entries, from, to), _catalog, writerIsEquipment, cancel);
                try
                {
                    if (entries.Count > QuickEntryLimit)
                    {
                        TagGrid.IsEnabled = AllBox.IsEnabled = MakeButton.IsEnabled = false;
                        Made = null;
                        Frame.Note = "순서 만드는 중";
                        var found = await Task.Run(Resolve, cancel);
                        if (cancel.IsCancellationRequested) return;
                        _found = found;
                    }
                    else
                    {
                        _found = Resolve();
                    }
                }
                catch (OperationCanceledException)
                {
                    return; // 새로 시작한 일이 화면을 맡는다.
                }
                catch (ArgumentException)
                {
                    problem = "시각을 읽지 못함. HH:mm:ss 또는 yyyy-MM-dd HH:mm:ss로 입력(날짜는 로그에 있을 때만).";
                }
            }

            TagGrid.IsEnabled = true;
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

        private async void OnFormatChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading || _log is null || !(FormatBox.SelectedItem is PlcLogFormat format)) return;
            var (text, title) = _typing.IsEnabled ? (LogBox.Text, null) : (_text, _title); // 방금 적은 글을 잃지 않는다.
            await ReadAsync(title, text.Length > ShownTextLimit, cancel =>
            {
                try
                {
                    return (text, new PlcLogFile(format, PlcLog.Read(text, format, cancel)));
                }
                catch (RegexMatchTimeoutException)
                {
                    return (text, new PlcLogFile(format, Array.Empty<PlcLogEntry>()));
                }
            });
        }

        private async void OnChoiceChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_loading) await ShowTagsAsync();
        }

        private async void OnRangeChanged(object sender, TextChangedEventArgs e)
        {
            if (!_loading) await ShowTagsAsync();
        }

        private async void OnOpenFile(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "로그 파일 (*.log;*.txt;*.csv)|*.log;*.txt;*.csv|모든 파일 (*.*)|*.*", Title = "로그 열기" };
            if (dialog.ShowDialog(this) == true) await LoadFileAsync(dialog.FileName);
        }

        protected override void OnPreviewDragOver(DragEventArgs e)
        {
            base.OnPreviewDragOver(e);
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            e.Effects = DragDropEffects.Copy;
            e.Handled = true;
        }

        protected override async void OnPreviewDrop(DragEventArgs e)
        {
            base.OnPreviewDrop(e);
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0) return;
            e.Handled = true;
            await LoadFileAsync(files[0]);
        }

        private async void OnMake(object sender, RoutedEventArgs e)
        {
            if (_typing.IsEnabled) await LoadTextAsync(LogBox.Text); // 방금 적은 글까지 읽는다.
            if (Made != null && IsVisible) DialogResult = true;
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
        private readonly LogStep? _step;
        private readonly string _reason = string.Empty;

        /// <param name="unchanged">앞 값과 같아 노드로 만들지 않는 줄인지.</param>
        public LogLineRow(LogStep step, bool unchanged) : this(step.Entry, unchanged ? "변화 없음" : step.ByClient ? "기다리기" : "값 쓰기",
            unchanged ? VisualTone.Neutral : step.ByClient ? VisualTone.Info : VisualTone.Success, step.Block.Name) => _step = step;

        public LogLineRow(ExcludedLine line) : this(line.Entry, "제외", VisualTone.Danger, line.Entry.Tag) => _reason = line.Reason;

        private LogLineRow(PlcLogEntry entry, string kind, VisualTone tone, string tag)
        {
            Line = entry.Line;
            var time = entry.Time ?? string.Empty;
            time = time.Substring(time.LastIndexOfAny(new[] { ' ', 'T', ',' }) + 1);
            Time = time.Length > 12 ? time.Substring(0, 12) : time;
            Kind = kind;
            Tone = tone;
            Tag = tag;
        }

        public int Line { get; }

        /// <summary>날짜를 뺀 시각(밀리초까지).</summary>
        public string Time { get; }

        public string Kind { get; }

        public VisualTone Tone { get; }

        public string Tag { get; }

        /// <summary>값이나 제외한 이유. 줄이 수십만일 수 있어 보일 때 만든다.</summary>
        public string Text => _step?.ValuesText ?? _reason;
    }
}
