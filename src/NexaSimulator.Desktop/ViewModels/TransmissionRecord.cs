using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Text;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop.ViewModels
{
    public sealed class TransmissionRecord : INotifyPropertyChanged
    {
        public Guid OperationId { get; }
        public string Target { get; }
        public int Pass { get; }
        public int Number { get; }
        public string Message { get; }
        public string Started { get; }
        public string Status { get; private set; }
        public string InitialStatus { get; }
        public string Comparison => TextOf(Compared);
        public ReplyComparison Compared { get; }
        public string Duration { get; }
        public string Changes { get; }
        public string Detail { get; private set; }
        private readonly string _initialDetail;
        public event PropertyChangedEventHandler? PropertyChanged;

        internal TransmissionRecord(string target, int pass, int number, SendLogRow row, LogEntry sent,
            SendOutcome? result = null, long elapsed = 0, DateTime? started = null, Guid operationId = default)
        {
            OperationId = operationId;
            Target = target;
            Pass = pass;
            Number = number;
            Message = sent.SxFy;
            Started = started?.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) ?? "";
            Duration = started == null ? "" : elapsed + " ms";
            Status = InitialStatus = result?.Text ?? "미전송";
            var old = row.Recorded;
            var reply = result?.Reply;
            Compared = ReplayRule.Compare(old, reply);
            var differences = new List<string>();
            if (!ReferenceEquals(row.Original, sent) && row.Original.Body != null && sent.Body != null)
                Compare(row, row.Original.Body, sent.Body, "1", differences);
            Changes = string.Join("\n", differences);
            var body = sent.Body == null ? "(본문 없음)" : SmlText.Write(sent.Body.Item);
            var actual = reply == null ? result?.Tip ?? "" :
                "S" + reply.Stream + "F" + reply.Function + "  SB=0x" + reply.SystemBytes.ToString("X8") +
                "\n" + (reply.Root == null ? "(본문 없음)" : SmlText.Write(reply.Root));
            Detail = (OperationId == Guid.Empty ? "" : "Receipt " + OperationId + "\n") + target + "  ·  " + Message + "  ·  " + pass + "회차\n" +
                (Changes.Length == 0 ? "변경 없음" : Changes) + "\n\n전송 본문\n" + body +
                "\n\n기록된 응답\n" + (old?.ToText() ?? "없음") +
                (result == null ? "" : "\n\n이번 결과  " + Status + "  " + Comparison + "\n" + actual);
            _initialDetail = Detail;
        }

        internal TransmissionRecord(ReplayReceipt receipt, int number)
        {
            OperationId = receipt.Id; Target = receipt.Endpoint; Pass = 0; Number = number;
            Message = "S" + receipt.Stream + "F" + receipt.Function + (receipt.Wait ? " W" : "");
            Started = receipt.CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);
            InitialStatus = Status = receipt.InitialUncertainDetail ?? receipt.State;
            Compared = ReplyComparison.NoReply; Duration = ""; Changes = "";
            _initialDetail = Detail = "영속 전송 영수증 (원문/기준 비교는 보존하지 않음)";
            UpdateReceipt(receipt);
        }

        internal void UpdateReceipt(ReplayReceipt receipt)
        {
            if (receipt.Id != OperationId) return;
            Status = InitialStatus;
            if (receipt.InitialUncertainUtc.HasValue && receipt.PeerReplyObserved && receipt.Resolved)
                Status += " · 지연 응답 확인 (" + receipt.State + (receipt.AckCode.HasValue ? " ACK=" + receipt.AckCode : "") + ")";
            else if (receipt.State != "Acknowledged" && receipt.State != "Written")
                Status += " · 영속 상태: " + receipt.State;
            Detail = _initialDetail + "\n\n영속 영수증 " + receipt.Id +
                "\n대상 " + receipt.Endpoint + "\n상태 " + receipt.State +
                "\n연결 " + (receipt.ConnectionId ?? "미확인") + " / SID=" + receipt.SessionId + " / SB=" + receipt.SystemBytes +
                "\n송신 완료 관찰 " + receipt.WireWritten + " / 응답 관찰 " + receipt.PeerReplyObserved +
                "\n응답 코드 " + receipt.AckCode + "\n응답 관찰 UTC " + receipt.ReplyObservedUtc?.ToString("O") +
                "\n초기 불확실 UTC " + receipt.InitialUncertainUtc?.ToString("O") + " " + receipt.InitialUncertainDetail +
                "\n" + receipt.Detail + "\n실제 장비·공정의 완료는 보증 안 함.";
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Detail)));
        }

        private static string TextOf(ReplyComparison comparison) => comparison switch
        {
            ReplyComparison.Same => "일치",
            ReplyComparison.Different => "다름",
            ReplyComparison.NoBaseline => "기준 없음",
            ReplyComparison.BaselineUnreadable => "기준 읽기 실패",
            _ => "—",
        };

        private static void Compare(SendLogRow row, NamedItem before, NamedItem after, string path, List<string> changes)
        {
            if (ReferenceEquals(before, after)) return;
            if (before.Item.Format == SecsFormat.List)
            {
                for (int i = 0; i < before.Children.Count; i++)
                    Compare(row, before.Children[i], after.Children[i], path + "." + (i + 1), changes);
            }
            else if (!Equals(before.Item, after.Item))
            {
                var name = row.Fields.FirstOrDefault(f => f.Path == path)?.Name ?? path;
                changes.Add(name + " [" + path + "]  " + SmlText.ValueOf(before.Item) + " → " + SmlText.ValueOf(after.Item));
            }
        }

        public static string Report(IEnumerable<TransmissionRecord> records)
        {
            var html = new StringBuilder("<!doctype html><html lang='ko'><meta charset='utf-8'><title>SECS 전송 기록</title>" +
                "<style>body{font:14px/1.6 'Malgun Gothic',sans-serif;color:#192d47;margin:32px}table{width:100%;border-collapse:collapse}th,td{padding:10px;text-align:left;border-bottom:1px solid #d6dfeb;vertical-align:top}th{background:#edf3fc}pre{white-space:pre-wrap;overflow-wrap:anywhere}summary{cursor:pointer;color:#265bbd}</style>" +
                "<h1>SECS 전송 기록</h1><p>전송 시각은 이 PC 기준. 비교 대상은 응답 SxFy와 본문.</p>" +
                "<table><thead><tr><th>시각 / 대상</th><th>회차</th><th>요청</th><th>처리 결과</th><th>응답 비교</th><th>소요 시간</th><th>상세</th></tr></thead><tbody>");
            foreach (var r in records)
            {
                html.Append("<tr>");
                foreach (var cell in new[] { r.Started + " " + r.Target, r.Pass.ToString(), r.Message, r.Status, r.Comparison, r.Duration })
                    html.Append("<td>").Append(WebUtility.HtmlEncode(cell)).Append("</td>");
                html.Append("<td><details><summary>본문과 변경값</summary><pre>").Append(WebUtility.HtmlEncode(r.Detail)).Append("</pre></details></td></tr>");
            }
            return html.Append("</tbody></table></html>").ToString();
        }
    }
}
