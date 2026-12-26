using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using NexaGEM.Abstractions;
using NexaGEM.Abstractions.Exceptions;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop
{
    /// <summary>SECS 창: 로그로 보내기 창을 띄우고, 그 창이 고른 메시지를 지금 연결로 보낸다.</summary>
    public partial class SecsWindow : ISendLogHost
    {
        private SendLogWindow? _sendLog;
        private int _connectionVersion;
        int ISendLogHost.ConnectionVersion => _connectionVersion;
        string ISendLogHost.Endpoint => (_session?.Settings.Role ?? SelectedRole()) == EquipmentRole.Host
            ? "호스트 · " + AddressBox.Text + ":" + PortBox.Text
            : "장비 · " + AddressBox.Text + ":" + PortBox.Text;
        bool ISendLogHost.Confirm(string message) => AskYesNo(message, "전송 내용 확인");

        SmdFile ISendLogHost.Smd => _smd;

        EquipmentRole ISendLogHost.Role => _session?.Settings.Role ?? SelectedRole();

        private void OnSendLog(object sender, RoutedEventArgs e) => ShowSendLog(fromViewer: false);

        private void OnSendViewerLog(object sender, RoutedEventArgs e) => ShowSendLog(fromViewer: true);

        private void OnEditViewerRows(object sender, RoutedEventArgs e)
        {
            var selected = ViewerGrid.SelectedItems.Cast<ViewModels.SecsLogRow>()
                .Select(r => r.Pair.Kind == PairKind.Reply || r.Pair.Kind == PairKind.ErrorReply
                    ? _viewerRows[r.Pair.Partner] : r).ToHashSet();
            var requests = _viewerRows.Where(selected.Contains).ToList();
            if (requests.Count == 0) return;
            var window = CreateSendLog(false);
            if (window.CanReplace())
            {
                var entries = requests.Select(r => r.Entry).ToList();
                window.Input.LoadEntries(entries, "선택한 로그 " + entries.Count + "건",
                    string.Concat(entries.Select(r => r.ToText())), _formats.FirstOrDefault(), ViewerWriter());
                for (int i = 0; i < requests.Count; i++)
                {
                    var pair = requests[i].Pair;
                    window.Rows[i].Recorded = pair.Kind == PairKind.Request || pair.Kind == PairKind.ErrorRequest
                        ? _viewerRows[pair.Partner].Entry : null;
                }
                window.RefreshDetail();
            }
            window.Show();
            window.Activate();
        }

        /// <summary>창을 띄운다. 이미 떠 있으면 앞으로 가져온다. 메인 창을 막지 않아서 보내면서 주고받은 메시지를 볼 수 있다.</summary>
        private void ShowSendLog(bool fromViewer)
        {
            CommitFocusedEdit();
            var window = CreateSendLog(fromViewer);
            window.Show();
            window.Activate();
        }

        /// <summary>로그로 보내기 창. 하나만 둔다. <paramref name="fromViewer"/>면 로그 뷰어가 읽은 메시지를 채운다. 띄우는 것은 부르는 쪽이 한다.</summary>
        public SendLogWindow CreateSendLog(bool fromViewer)
        {
            var window = _sendLog;
            if (window is null)
            {
                window = _sendLog = new SendLogWindow(this, _formats, ViewerWriter());
                if (IsVisible) window.Owner = this;
                window.Closed += (s, e) => _sendLog = null;
            }

            if (fromViewer && _viewerTitle is not null && window.CanReplace())
                window.Input.LoadEntries(_viewerEntries, _viewerTitle, _viewerText, FormatBox.SelectedItem as LogFormat, ViewerWriter());
            return window;
        }

        async Task<SendOutcome> ISendLogHost.SendAsync(LogEntry entry, string? name)
        {
            var session = _session;
            if (session is null || !_connected) return new SendOutcome("보내지 못함", "danger", "연결되어 있지 않음");
            var clock = Stopwatch.StartNew();
            try
            {
                var reply = await session.SendAsync(entry.Stream, entry.Function, entry.Wait, entry.Body?.Item, name);
                if (reply is null) return new SendOutcome("보냄", "success");
                var took = " · " + clock.ElapsedMilliseconds + "ms";
                if (reply.Function == 0)
                    return new SendOutcome("S" + reply.Stream + "F0 받음" + took, "warning", "상대가 중단(F0)으로 답함", reply);
                if (reply.Stream == 2 && reply.Function == 42)
                {
                    var ack = reply.Root?.Format == SecsFormat.List ? reply.Root.Items.FirstOrDefault() : null;
                    if (ack?.Format != SecsFormat.Binary || ack.Count != 1)
                        return new SendOutcome("S2F42 확인 필요", "warning", "HCACK 형식을 확인하세요.", reply);
                    var code = ack.GetValue<byte>();
                    if (code != 0 && code != 4)
                        return new SendOutcome("HCACK " + code, "warning", "명령 처리 결과를 확인하세요.", reply);
                }
                return new SendOutcome("S" + reply.Stream + "F" + reply.Function + " 받음" + took, "success", null, reply);
            }
            catch (InvalidOperationException ex)
            {
                return new SendOutcome("보내지 못함", "danger", ex.Message);
            }
            catch (OperationCanceledException)
            {
                return new SendOutcome("중지", "muted", "연결 중지. 요청은 이미 나갔을 수 있음");
            }
            catch (SecsTimeoutException ex) when (SecsSession.ErrorReply(ex) is string error)
            {
                return new SendOutcome(error, "warning", SecsSession.Explain(ex));
            }
            catch (SecsTimeoutException ex) when (SecsSession.IsNoReply(ex))
            {
                // 요청은 이미 나갔다. 보내지 못했다고 하면 같은 것을 다시 보내게 된다.
                return new SendOutcome("답 없음", "warning", "요청은 보냄. T3 " + session.Settings.T3 + "초 안에 답 없음");
            }
            catch (Exception ex) when (ex is SecsException || ex is System.IO.IOException || ex is ObjectDisposedException)
            {
                return new SendOutcome("보내지 못함", "danger", SecsSession.Explain(ex));
            }
        }
    }
}
