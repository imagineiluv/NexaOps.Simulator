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
        private ReplayLedger? _replay;
        private volatile bool _replayActive;
        private volatile string? _replayStorageFault;
        private ReplayLedger Replay => _replay ??= new ReplayLedger(System.IO.Path.Combine(_logWriter.Folder, "replay-receipts.json"));
        bool ISendLogHost.ReplayActive => _replayActive;
        string? ISendLogHost.ReplayNotice
        {
            get
            {
                if (_replayStorageFault != null) return "전송 영수증 저장 실패: " + _replayStorageFault;
                try
                {
                    var pending = Replay.PendingAny();
                    var notice = pending == null ? null : "미확정 전송 " + pending.Id + " (" + pending.State + ") " + pending.Endpoint;
                    if (_logWriter.Failure != null)
                        notice = (notice == null ? "" : notice + " · ") + "SECS 원문 로그 누락: " + _logWriter.Failure;
                    return notice;
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
                { return "전송 영수증 확인 실패: " + ex.Message; }
            }
        }

        bool ISendLogHost.EnsureReplayReady()
        {
            if (_replayActive || _replayStorageFault != null) return false;
            try
            {
                var pending = Replay.PendingAny();
                if (pending == null) return true;
                // Only explicit operator reconciliation can release an unresolved operation. No resend on startup.
                if (!AskYesNo("기존 전송 " + pending.Id + " (" + pending.State + ") " + pending.Endpoint + " S" + pending.Stream + "F" + pending.Function + " SB=" + pending.SystemBytes + " UTC=" + pending.CreatedUtc.ToString("O") + " 의 처리 여부와 필요한 경우 실제 완료를 장비/호스트에서 확인했습니까? 확인한 경우에만 재전송을 선택하세요.", "미확정 전송 확인")) return false;
                Replay.Reconcile(pending.Id, "Operator confirmed previous operation status before a new replay.");
                return true;
            }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
            {
                _replayStorageFault = ex.Message;
                return false;
            }
        }

        System.Collections.Generic.IReadOnlyList<ReplayReceipt> ISendLogHost.ReadReplayHistory() => Replay.ReadHistory();

        private void ObserveReplayResponse(LogEntry response)
        {
            if (_replay == null || response.Direction != LogDirection.Received || (response.Function % 2 != 0 && response.Stream != 9)) return;
            ReplayReceipt? changed = null;
            try { changed = _replay.ObserveReply(response); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
            { _replayStorageFault = ex.Message; }
            if (changed != null || _replayStorageFault != null)
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (_closed || _sendLog == null) return;
                    if (changed != null) _sendLog.ApplyDurableReceipt(changed);
                    else _sendLog.ShowState();
                }));
        }

        string? ISendLogHost.DraftFolder => AskOverride == null ? SimulatorProduct.DataFolder : null;
        void ISendLogHost.AddFormat(LogFormat format)
        {
            _formats.Add(format);
            FormatBox.Items.Refresh();
        }
        int ISendLogHost.ConnectionVersion => _connectionVersion;
        string ISendLogHost.Endpoint => (_session?.Settings.Role ?? SelectedRole()) == EquipmentRole.Host
            ? "호스트 · " + AddressBox.Text + ":" + PortBox.Text
            : "장비 · " + AddressBox.Text + ":" + PortBox.Text;
        bool ISendLogHost.Confirm(string message) => AskYesNo(message, "전송 내용 확인");

        bool ISendLogHost.Review(SendLogWindow owner, string summary, System.Collections.Generic.IReadOnlyList<ViewModels.TransmissionRecord> rows)
        {
            if (AskOverride != null) return AskOverride(summary) == MessageBoxResult.Yes;
            return new TransmissionWindow(rows, summary) { Owner = owner }.ShowDialog() == true;
        }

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

        async Task<SendOutcome> ISendLogHost.SendAsync(Guid operationId, LogEntry entry, string? name)
        {
            var session = _session;
            if (session is null || !_connected) return new SendOutcome("보내지 못함", "danger", "연결되어 있지 않음");
            if (_replayActive || _replayStorageFault != null) return new SendOutcome("전송 확인 필요", "warning");
            var settings = session.Settings;
            var address = settings.Address.Trim();
            if (string.Equals(address, "localhost", StringComparison.OrdinalIgnoreCase)) address = "127.0.0.1";
            if (System.Net.IPAddress.TryParse(address, out var ip)) address = ip.ToString();
            var endpoint = settings.Role + "/" + settings.Mode + " " + address.ToLowerInvariant() + ":" + settings.Port + " DeviceId=" + settings.DeviceId;
            try { Replay.Begin(operationId, endpoint, entry); }
            catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is System.Text.Json.JsonException)
            { return new SendOutcome("전송 차단", "warning", ex.Message); }

            _replayActive = true;
            LogEntry? attempt = null;
            void Written(LogEntry observed)
            {
                if (!ReferenceEquals(attempt, observed)) return;
                try { Replay.MarkWritten(operationId); }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
                { _replayStorageFault = ex.Message; }
            }
            session.SendCompleted += Written;
            var clock = Stopwatch.StartNew();
            try
            {
                var reply = await session.SendTrackedAsync(entry.Stream, entry.Function, entry.Wait, entry.Body?.Item, name, observed =>
                {
                    Replay.MarkAttempt(operationId, observed);
                    attempt = observed;
                });
                var receipt = Replay.Find(operationId);
                if (_replayStorageFault != null || receipt == null || (!receipt.Resolved && receipt.State != "AcceptedPending"))
                    return new SendOutcome("전송 확인 필요", "warning", "전송/응답 증거를 확인할 수 없음", receipt?.PeerReplyObserved == true ? reply : null);
                if (reply is null) return new SendOutcome("보냄", "success");
                var took = " · " + clock.ElapsedMilliseconds + "ms";
                if (reply.Function == 0)
                    return new SendOutcome("S" + reply.Stream + "F0 받음" + took, "warning", "상대가 중단(F0)으로 답함", reply);
                return SendOutcome.FromReply(reply, took);
            }
            catch (InvalidOperationException ex)
            {
                return new SendOutcome("보내지 못함", "danger", ex.Message);
            }
            catch (OperationCanceledException)
            {
                return new SendOutcome("중지", "warning", "연결 중지. 요청은 이미 나갔을 수 있음");
            }
            catch (SecsTimeoutException ex) when (SecsSession.ErrorReply(ex) is string error)
            {
                return new SendOutcome(error, "warning", SecsSession.Explain(ex));
            }
            catch (SecsTimeoutException ex) when (SecsSession.IsNoReply(ex))
            {
                try { Replay.NoteTimeout(operationId, "T3 " + session.Settings.T3 + "s exceeded; initial response timeout."); }
                catch (Exception storage) when (storage is System.IO.IOException || storage is UnauthorizedAccessException ||
                                                storage is System.Text.Json.JsonException || storage is InvalidOperationException)
                { _replayStorageFault = storage.Message; }
                // 요청은 이미 나갔다. 보내지 못했다고 하면 같은 것을 다시 보내게 된다.
                return new SendOutcome("답 없음", "warning", "요청은 보냄. T3 " + session.Settings.T3 + "초 안에 답 없음");
            }
            catch (Exception ex) when (ex is SecsException || ex is System.IO.IOException || ex is ObjectDisposedException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException)
            {
                return new SendOutcome("보내지 못함", "danger", SecsSession.Explain(ex));
            }
            finally
            {
                session.SendCompleted -= Written;
                try
                {
                    if (Replay.Find(operationId)?.Resolved != true)
                        Replay.MarkUnknown(operationId, "Transport outcome is incomplete; reconciliation required.");
                }
                catch (Exception ex) when (ex is System.IO.IOException || ex is UnauthorizedAccessException || ex is System.Text.Json.JsonException || ex is InvalidOperationException)
                { _replayStorageFault = ex.Message; }
                Replay.EndOperation(operationId);
                _replayActive = false;
                _sendLog?.ShowState();
            }
        }
    }
}
