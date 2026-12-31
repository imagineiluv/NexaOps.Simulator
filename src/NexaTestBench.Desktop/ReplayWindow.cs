using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Traces;

namespace NexaTestBench.Desktop
{
    /// <summary>Creates an offline replay scenario from local logs; never connects or starts a run.</summary>
    internal sealed class ReplayWindow : Window
    {
        private readonly Profile _profile;
        private readonly TestMode _mode;
        private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        private readonly TextBlock _notice = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4) };
        private readonly ButtonWidget _close = BenchDialogs.Button("닫기");
        private ReplayMaker? _maker;
        private bool _closed, _filling, _saving;

        internal LogInput Log { get; } = new("재생할 로그");
        internal DataGrid Points { get; } = new()
        {
            AutoGenerateColumns = false, IsReadOnly = true, CanUserAddRows = false,
            CanUserDeleteRows = false, CanUserSortColumns = false, SelectionMode = DataGridSelectionMode.Single,
            SelectionUnit = DataGridSelectionUnit.FullRow, EnableRowVirtualization = true
        };
        internal ButtonWidget MakeButton { get; } = BenchDialogs.Button("시나리오 만들기");
        internal ButtonWidget SaveButton { get; } = BenchDialogs.Button("저장하고 열기", Icons.Save);
        internal TextBox Since { get; }
        internal bool Busy { get; private set; }
        internal ReplayDraft? Draft { get; private set; }
        internal string NoticeText => _notice.Text;
        internal Func<string, string?> PickFile { get; set; }

        public string? SavedPath { get; private set; }
        public string? StatePath { get; private set; }
        public string ScenarioId { get; }

        private bool Allowed => _mode.Caution is null;
        private ReplayPoint? Point => (Points.SelectedItem as PointRow)?.Point;

        public ReplayWindow(Profile profile, TestMode mode)
        {
            _profile = profile;
            _mode = mode;
            ScenarioId = ReplayMaker.FreeId(profile);
            PickFile = ChooseFile;

            Title = $"로그 재생 · {mode.Name}";
            Width = 1080; Height = 640; MinWidth = 650; MinHeight = 460;
            BenchDialogs.Dress(this);
            _close.IsCancel = true;

            // A checkpoint fixes the start time.
            Since = Log.SinceBox;
            Log.AddHandler(TextBox.TextChangedEvent, new TextChangedEventHandler((_, _) => Clear()));
            Log.Changed += async () => await TakeAsync();
            Points.SelectionChanged += (_, _) => { if (!_filling) Clear(); };
            MakeButton.Click += async (_, _) => await MakeAsync();
            SaveButton.Click += async (_, _) => await SaveAsync();
            _close.Click += (_, _) => Close();
            Closing += (_, e) => { if (_saving) e.Cancel = true; };
            Closed += (_, _) => { _closed = true; };

            foreach (var (label, binding, width) in new[]
            {
                ("시작 시점", nameof(PointRow.Time), new DataGridLength(225)),
                ("바로 뒤에 오간 것", nameof(PointRow.Next), new DataGridLength(1, DataGridLengthUnitType.Star)),
                ("남은 건수", nameof(PointRow.Left), new DataGridLength(100))
            })
                Points.Columns.Add(new DataGridTextColumn { Header = label, Binding = new Binding(binding), Width = width });

            TableMemory.Follow(this, Points, "ReplayPoints");
            var root = new DockPanel { Margin = new Thickness(14) };
            DockPanel.SetDock(Log, Dock.Top);
            root.Children.Add(Log);
            var bottom = new StackPanel();
            bottom.Children.Add(_summary);
            bottom.Children.Add(new ScrollViewer
            {
                MaxHeight = 120, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Content = _notice
            });
            bottom.Children.Add(BenchDialogs.Footer(BenchDialogs.HelpButton(this), _close, MakeButton, SaveButton));
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            root.Children.Add(Points);
            Content = root;
            Clear();
        }

        private async Task TakeAsync()
        {
            if (!Allowed || Busy || _closed) return;
            string[] places = Log.Value.Places.ToArray();
            Fill(Array.Empty<ReplayPoint>());
            Clear();
            if (places.Length == 0) return;
            Lock(true, "로그를 읽는 중");
            try
            {
                var found = await Task.Run(() => ReplayPoint.Find(_profile, _mode, places, TimeZoneInfo.Local));
                if (_closed) return;
                Fill(found.Points);
                Lock(false);
                Clear();
                if (found.Problem is not null) _notice.Text = found.Problem;
                else if (found.Points.Count == 1)
                    _notice.Text = "상태 사본 없음. 글라스 위치와 진행 작업은 로그 시작 시점과 같게 맞춰야 합니다.\nIndexer의 field-config.json에서 WireTrace의 StateCopies를 켜면 상태 사본이 기록됩니다.";
            }
            finally { if (!_closed && Busy) Lock(false); }
        }

        private async Task MakeAsync()
        {
            if (!Allowed || Busy || _closed || Point is not ReplayPoint point) return;
            Clear();
            TraceSide side = Log.Value;
            var options = new ReplayOptions
            {
                Id = ScenarioId,
                Name = point.Copy is { } copy ? $"로그 재생 {TimeOf(copy.At, "MM-dd HH:mm:ss")}" : "로그 재생"
            };
            Lock(true, "로그를 시나리오로 바꾸는 중");
            try
            {
                var made = await Task.Run(() => ReplayMaker.Try(_profile, _mode, side, point.Copy, options, DateTimeOffset.Now, TimeZoneInfo.Local));
                if (_closed) return;
                Lock(false);
                Clear();
                if (made.Draft is not { } draft)
                {
                    _notice.Text = made.Problem ?? "시나리오를 만들 수 없습니다.";
                    return;
                }
                (_maker, Draft) = (made.Maker, draft);
                _summary.Text = $"{ScenarioId} · {draft.Steps:N0}단계 · 작업 완료 {draft.Works:N0}건. 저장 전";
                string[] notes =
                (draft.IsPartial ? new[] { ReplayDraft.PartialMeans } : Array.Empty<string>()).Concat(_maker!.OnlineUnknown ? new[] { ReplayDraft.OnlineUnknown } : Array.Empty<string>()).Concat(draft.Notes.OrderByDescending(note => note.Blocks).Select(note => note.Text)).ToArray();
                _notice.Text = string.Join("\n", notes);
                UpdateCommands();
            }
            finally { if (!_closed && Busy) Lock(false); }
        }

        private async Task SaveAsync()
        {
            if (!Allowed || Busy || _closed || _maker is not { } maker) return;
            if (PickFile($"{_profile.Id}-재생-{DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.json") is not string path) return;
            string summary = _summary.Text;
            _saving = true;
            Lock(true, "저장하는 중");
            try
            {
                string? problem = await Task.Run(() => maker.TrySave(path));
                if (_closed) return;
                _saving = false;
                Lock(false, summary);
                if (problem is not null) { _notice.Text = problem; return; }
                SavedPath = path;
                StatePath = maker.Copy is null ? null : ReplayMaker.StateOf(path);
                Close();
            }
            finally
            {
                _saving = false;
                if (!_closed && Busy) Lock(false, summary);
            }
        }

        private void Fill(IReadOnlyList<ReplayPoint> points)
        {
            _filling = true;
            Points.ItemsSource = points.Select(point => new PointRow(
                point, point.Copy is null ? "상태 사본 없이 시작" : TimeOf(point.Copy.At, "yyyy-MM-dd HH:mm:ss.fff"),
                point.Left == 0 ? "남은 것 없음" : point.NextText,
                point.Left?.ToString("N0", CultureInfo.InvariantCulture) ?? "")).ToArray();
            Points.SelectedIndex = points.Count == 0 ? -1 : 0;
            _filling = false;
        }

        private void Clear()
        {
            if (Busy || _closed) return;
            (_maker, Draft) = (null, null);
            _notice.Text = Allowed ? "" : "실제 설비에 보내는 시험 방식이라 로그 재생 불가. 다른 시험 방식을 선택하세요.";
            _summary.Text = !Allowed || Point is null ? "" : "시점을 선택한 뒤 시나리오 만들기";
            TableAppearance.SetEmptyText(Points, !Allowed ? "로그 재생 불가" :
                Log.Value.Places.Count == 0 ? "로그를 넣으면 시작 시점 표시" : "시작 시점 없음");
            UpdateCommands();
        }

        private void Lock(bool busy, string? summary = null)
        {
            Busy = busy;
            if (summary is not null) _summary.Text = summary;
            UpdateCommands();
        }

        private void UpdateCommands()
        {
            Log.IsEnabled = Points.IsEnabled = Allowed && !Busy;
            Since.IsEnabled = Allowed && !Busy && Point?.Copy is null;
            MakeButton.IsEnabled = Allowed && !Busy && Point is not null;
            SaveButton.IsEnabled = Allowed && !Busy && Draft is not null && _maker is not null;
            // 다음에 할 일 하나만 강조한다.
            MakeButton.IsDefault = MakeButton.IsEnabled && !SaveButton.IsEnabled;
            SaveButton.IsDefault = SaveButton.IsEnabled;
            MakeButton.Variant = SaveButton.IsEnabled ? ButtonVariant.Secondary : ButtonVariant.Primary;
            SaveButton.Variant = SaveButton.IsEnabled ? ButtonVariant.Primary : ButtonVariant.Secondary;
            _close.IsEnabled = !_saving;
        }

        private string? ChooseFile(string name)
        {
            string first = Path.GetFullPath(Log.Value.Places[0]);
            var dialog = new SaveFileDialog
            {
                Title = "재생 프로필 저장", Filter = "프로필 (*.json)|*.json", FileName = name,
                DefaultExt = ".json", AddExtension = true, OverwritePrompt = false,
                InitialDirectory = Directory.Exists(first) ? first : Path.GetDirectoryName(first)
            };
            return dialog.ShowDialog(this) == true ? dialog.FileName : null;
        }

        private static string TimeOf(DateTimeOffset at, string format) => at.ToLocalTime().ToString(format, CultureInfo.InvariantCulture);
        private sealed record PointRow(ReplayPoint Point, string Time, string Next, string Left);
    }
}
