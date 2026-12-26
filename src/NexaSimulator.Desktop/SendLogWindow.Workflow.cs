using System.Collections.Generic;
using System.Linq;
using System.Windows;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop
{
    public partial class SendLogWindow
    {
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

        private void OnScenario(object sender, RoutedEventArgs e)
        {
            if (IsSending || _pending != null) return;
            Input.Flush();
            Recheck();
            if (Blocked) { ShowState(); return; }
            var all = new List<LogEntry>();
            var chosen = new List<LogEntry>();
            var known = new HashSet<LogEntry>(_rows.Select(r => r.Original));
            foreach (var row in _rows)
            {
                var entry = row.Entry;
                if (Input.Writer != _host.Role) entry = entry.ReverseDirection();
                all.Add(entry);
                if (row.Recorded is LogEntry back && !known.Contains(back))
                    all.Add(Input.Writer == _host.Role ? back : back.ReverseDirection());
                if (entry.Problem != null || entry.Notes.Count > 0 || entry.Stream == 9 || entry.Function % 2 == 0) continue;
                if ((row.IsPicked && row.CanSend) || entry.Direction == LogDirection.Received)
                    chosen.Add(entry);
            }
            if (chosen.Count == 0) { ChangeSummary.Text = "사용할 요청이 없습니다."; return; }
            var received = chosen.Count(c => c.Direction == LogDirection.Received);
            if (!_host.Confirm("송신 " + (chosen.Count - received) + "건 · 수신 대기 " + received +
                "건을 로그 순서대로 추가합니다.\n수신 요청에는 대응하는 응답을 연결합니다. 없는 메시지는 SMD에 추가합니다.\n" +
                "변수는 현재 편집값을 사용하며 반복 설정은 제외합니다. 시나리오를 만들까요?")) return;
            if (_host.MakeScenario(chosen, all, true))
            {
                WindowState = WindowState.Minimized;
                Owner?.Activate();
            }
        }
    }
}
