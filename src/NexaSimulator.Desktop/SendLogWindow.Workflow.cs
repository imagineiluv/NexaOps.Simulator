using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop
{
    // 연습 창은 실제 SecsWindow와 세션을 공유하지 않는다.
    internal sealed class PracticeHost : ISendLogHost
    {
        public SmdFile Smd { get; } = SmdFile.Create();
        public EquipmentRole Role => EquipmentRole.Host;
        public bool IsStarted => false;
        public bool IsConnected => false;
        public int ConnectionVersion => 0;
        public string? DraftFolder => null;
        public string Endpoint => "연습 모드 · 호스트 → 장비";
        public bool StartSession() => false;
        public bool Confirm(string message) => MessageBox.Show(message, "연습", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
        public bool Review(SendLogWindow owner, string summary, IReadOnlyList<TransmissionRecord> rows) => false;
        public void AddFormat(LogFormat format) { }
        public bool MakeScenario(IReadOnlyList<LogEntry> requests, IReadOnlyList<LogEntry> all, bool verify) => false;
        public bool ReplayActive => false;
        public string? ReplayNotice => null;
        public bool EnsureReplayReady() => false;
        public IReadOnlyList<ReplayReceipt> ReadReplayHistory() => new ReplayReceipt[0];
        public Task<SendOutcome> SendAsync(System.Guid operationId, LogEntry entry, string? name) =>
            Task.FromResult(new SendOutcome("연습 모드", "muted", "실제 전송 없음"));
    }

    public partial class SecsWindow
    {
        private void OnPractice(object sender, RoutedEventArgs e) => SendLogWindow.CreatePractice(this).ShowDialog();
    }

    public partial class SendLogWindow
    {
        public static SendLogWindow CreatePractice(Window owner)
        {
            var window = new SendLogWindow(new PracticeHost(), new[] { LogFormat.Auto }, EquipmentRole.Host)
            { Owner = owner, Title = "예제로 연습 · 실제 전송 없음" };
            window.LoadText("10:00:00 SEND S2F41 W SB=0x0C\n<L [2]\n  <A 'START'>\n  <L [1]\n" +
                "    <L [2]\n      <A 'LOTID'>\n      <A 'LOT001'>\n    >\n  >\n>\n" +
                "10:00:01 RECV S2F42 SB=0x0C\n<L [2] <B 0x00> <L [0]>>", "연습용 로그");
            window.Input.IsLocked = true;
            window.RepeatBox.Text = "3";
            window.IncrementBox.IsChecked = true;
            window.FieldGrid.SelectedIndex = 1;
            return window;
        }

        private void OnPractice(object sender, RoutedEventArgs e) => CreatePractice(this).ShowDialog();

        private void OnPasteLog(object sender, RoutedEventArgs e)
        {
            try
            {
                var text = Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(text)) { Input.LoadText(text, "붙여넣은 로그"); return; }
                _summary = "먼저 다른 프로그램에서 로그를 복사하세요.";
            }
            catch (System.Runtime.InteropServices.ExternalException) { _summary = "클립보드를 열 수 없습니다."; }
            ShowState();
        }

        private void OnLocate(object sender, RoutedEventArgs e)
        {
            var row = _rows.FirstOrDefault(r => r.Error != null || r.Blocked);
            if (row == null) return;
            SearchField.Clear();
            OnlyEdited.IsChecked = false;
            RowGrid.SelectedItem = row;
            RowGrid.ScrollIntoView(row);
            EditTabs.SelectedIndex = row.Error == null ? 1 : 0;
            FilterFields();
            var field = row.Fields.FirstOrDefault(f => f.Invalid);
            if (field == null) return;
            FieldGrid.SelectedItem = field;
            FieldGrid.ScrollIntoView(field);
        }

        private void OnPreview(object sender, RoutedEventArgs e)
        {
            var dialog = CreatePreview();
            dialog?.ShowDialog();
        }

        public TransmissionWindow? CreatePreview()
        {
            Input.Flush();
            Recheck();
            if (IsSending || Blocked) return null;
            var rows = _rows.Where(r => r.IsPicked && r.CanSend).ToList();
            if (rows.Count == 0) return null;
            var plan = MakePlan(rows);
            if (plan == null) return null;
            var dialog = new TransmissionWindow(ReviewRows(plan, rows.Count), _host.Endpoint + "\n" + plan.Summary + MismatchNote(rows));
            if (IsVisible) dialog.Owner = this;
            dialog.PreviewOnly();
            return dialog;
        }

        private void OnFormatWizard(object sender, RoutedEventArgs e)
        {
            if (IsSending) return;
            Input.Flush();
            if (HasChanges) { ChangeSummary.Text = "수정값을 저장하고 원복한 뒤 형식을 바꾸세요."; return; }
            var dialog = new LogFormatWindow(Input.SourceTextValue ?? "", Input.Formats) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Result == null) return;
            _host.AddFormat(dialog.Result);
            if (Input.IsEmpty) Input.LoadText(dialog.SampleText, "업체 형식 샘플");
            Input.SelectFormat(dialog.Result);
        }

        /// <summary>시뮬레이터 역할에서 본 방향으로 바꾼 사본. 로그에 방향이 없으면 화면에 보인 보낸 쪽으로 채운다.</summary>
        private LogEntry Seen(LogEntry entry, EquipmentRole side) =>
            entry.Direction == LogDirection.Unknown ? entry.WithDirection(side == _host.Role ? LogDirection.Sent : LogDirection.Received)
            : Input.Writer != _host.Role ? entry.ReverseDirection() : entry;

        private void OnScenario(object sender, RoutedEventArgs e)
        {
            if (IsSending || _pending != null) return;
            Input.Flush();
            Recheck();
            if (Blocked) { ShowState(); return; }
            var all = new List<LogEntry>();
            var chosen = new List<LogEntry>();
            var known = new HashSet<LogEntry>(_rows.Select(r => r.Original));
            var used = new HashSet<SendLogRow>();
            var left = new List<string>();
            var redefined = 0;
            foreach (var row in _rows)
            {
                var entry = Seen(row.Entry, row.Side);
                all.Add(entry);
                if (row.Recorded is LogEntry back && !known.Contains(back))
                    all.Add(Seen(back, row.Side == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host));
                if (entry.Stream == 9) { left.Add("S9 오류"); continue; }
                if (entry.Function % 2 == 0)
                {
                    if (row.Request == null) left.Add("짝 없는 응답");
                    else if (!used.Contains(row.Request)) left.Add("제외한 요청의 응답");
                    continue;
                }
                // 받는 것은 번호만으로 기다리므로 본문을 읽지 못해도 넣는다. 보내는 것은 SMD와 모양이 달라도 로그의 본문으로 정의를 만들어 넣는다.
                if (entry.Direction == LogDirection.Sent && !(row.IsPicked && row.CanSend) && !(row.DiffersOnlyFromSmd && !row.TurnedOff))
                {
                    left.Add(row.CanSend ? "직접 끔" : entry.Problem != null ? "읽지 못한 송신" : "본문이 잘못된 송신");
                    continue;
                }
                if (entry.Direction == LogDirection.Sent && row.DiffersOnlyFromSmd) redefined++;
                used.Add(row);
                chosen.Add(entry);
            }
            var leftText = string.Join(", ", left.GroupBy(r => r).Select(g => g.Key + " " + g.Count()));
            if (chosen.Count == 0) { ChangeSummary.Text = "사용할 요청이 없습니다." + (left.Count == 0 ? string.Empty : " 제외: " + leftText); return; }
            var received = chosen.Count(c => c.Direction == LogDirection.Received);
            if (!_host.Confirm("송신 " + (chosen.Count - received) + "건 · 수신 대기 " + received +
                "건을 로그 순서대로 추가합니다.\n" + (left.Count == 0 ? string.Empty : "제외 " + left.Count + "건: " + leftText + "\n") +
                "응답은 따로 단계가 되지 않고 요청 단계에 연결합니다. 없는 메시지는 SMD에 추가합니다.\n" +
                (redefined == 0 ? string.Empty : "SMD 정의와 형식이 다른 송신 " + redefined + "건은 로그의 본문으로 새 정의를 추가합니다.\n") +
                "변수는 현재 편집값을 사용하며 반복 설정은 제외합니다. 시나리오를 만들까요?")) return;
            if (_host.MakeScenario(chosen, all, true))
            {
                WindowState = WindowState.Minimized;
                Owner?.Activate();
            }
        }
    }
}
