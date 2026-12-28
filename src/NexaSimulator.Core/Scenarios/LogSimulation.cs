using System;
using System.Collections.Generic;
using System.Linq;
using NexaGEM.Abstractions;
using NexaOps.Common;
using NexaSimulator.Secs;

namespace NexaSimulator.Scenarios
{
    /// <summary>로그를 실행하지 않고, 세션별 수동 시나리오와 그 시나리오 전용 SMD를 준비한다.</summary>
    public sealed class LogSimulation
    {
        private readonly List<Scenario> _scenarios = new List<Scenario>();
        private readonly List<string> _excluded = new List<string>();
        private readonly Dictionary<(byte, byte, bool, string, Item?), SmdMessage> _messages =
            new Dictionary<(byte, byte, bool, string, Item?), SmdMessage>();

        private LogSimulation(EquipmentRole role) => Role = role;
        public EquipmentRole Role { get; }
        public SmdFile File { get; } = SmdFile.Create();
        public IReadOnlyList<Scenario> Scenarios => _scenarios;
        public IReadOnlyList<string> Excluded => _excluded;
        public int SendCount { get; private set; }
        public int ReceiveCount { get; private set; }
        public int AnswerCount { get; private set; }

        public static LogSimulation Build(IReadOnlyList<LogEntry> entries, EquipmentRole writer, EquipmentRole role)
        {
            var plan = new LogSimulation(role);
            var pairs = SecsPairs.Find(entries);
            var sessions = new Dictionary<(string?, int, ushort?), Scenario>();
            var previous = new Dictionary<Scenario, string?>();
            var included = new HashSet<int>();
            for (var i = 0; i < entries.Count; i++)
            {
                var request = entries[i];
                if (included.Contains(i)) continue;
                var pair = pairs[i];
                var reason = Invalid(request);
                LogEntry? reply = null;
                if (reason == null && (request.Stream == 9 || (request.Function & 1) == 0))
                    reason = "단독 응답 또는 오류";
                if (reason == null && request.Wait)
                {
                    if (pair.Kind != PairKind.Request) reason = "확정 응답 없음 · " + pair.Text;
                    else
                    {
                        reply = entries[pair.Partner];
                        reason = Invalid(reply);
                        if (reply.Function == 0 || reply.Wait || request.SystemBytes == null ||
                            request.SystemBytes != reply.SystemBytes || request.Direction == reply.Direction ||
                            request.SessionId != reply.SessionId)
                            reason = "중단 또는 응답 식별 불일치";
                    }
                }

                if (reason != null)
                {
                    plan._excluded.Add((i + 1) + "번 " + request.SxFy + " · " + reason);
                    continue;
                }

                var key = (request.ConnectionId, request.ConnectionEpoch, request.SessionId);
                if (!sessions.TryGetValue(key, out var scenario))
                {
                    scenario = new Scenario { Name = "로그 재현 " + (sessions.Count + 1) };
                    sessions.Add(key, scenario);
                    plan._scenarios.Add(scenario);
                }

                var primary = plan.Define(request, writer);
                var secondary = reply == null ? null : plan.Define(reply, writer);
                if (reply != null) included.Add(pair.Partner);
                var sent = (request.Direction == LogDirection.Sent) == (role == writer);
                if (sent)
                {
                    var step = new SecsStep { Send = primary.Name, Reply = secondary?.Name, Values = secondary?.Body != null };
                    if (previous.TryGetValue(scenario, out var before) &&
                        SecsPairs.Between(before, request.Time) is TimeSpan gap && gap >= ScenarioFromMessages.ShortestDelay)
                        step.Delay = DurationText.Format(TimeSpan.FromMilliseconds(Math.Round(gap.TotalMilliseconds / 100) * 100));
                    scenario.Steps.Add(step);
                    plan.SendCount++;
                }
                else
                {
                    scenario.Steps.Add(new SecsStep { Receive = primary.Name, Within = ScenarioFromMessages.ReceiveWithin,
                        Answer = secondary?.Name, Values = primary.Body != null });
                    plan.ReceiveCount++;
                    if (secondary != null) plan.AnswerCount++;
                }
                previous[scenario] = (reply ?? request).Time;
            }

            foreach (var scenario in plan._scenarios)
            {
                scenario.ValidateWorkflow();
                var problem = scenario.Problems(plan.File).FirstOrDefault();
                if (problem != null) throw new FormatException(problem.ToString());
            }
            return plan;
        }

        private static string? Invalid(LogEntry entry)
        {
            if (entry.Problem != null || entry.Notes.Count > 0) return "본문 또는 개수 확인 필요";
            if (entry.Direction == LogDirection.Unknown) return "송수신 방향 없음";
            if (entry.WireState == WireObservation.Attempted) return "전송 시도만 기록됨";
            return entry.Body != null && UnsafeText(entry.Body) ? "문자 손실 또는 치환식 포함" : null;
        }

        private static bool UnsafeText(NamedItem item) => item.HasLostText ||
            (!item.Children.Any() && (item.Item.Format == SecsFormat.ASCII || item.Item.Format == SecsFormat.JIS8)
                && SmdValues.HasPlaceholder(item.Item.GetString())) || item.Children.Any(UnsafeText);

        private SmdMessage Define(LogEntry entry, EquipmentRole writer)
        {
            var direction = (entry.Direction == LogDirection.Sent) == (writer == EquipmentRole.Host) ? "H->E" : "H<-E";
            var key = (entry.Stream, entry.Function, entry.Wait, direction, entry.Body?.Item);
            if (_messages.TryGetValue(key, out var existing)) return existing;
            // 가변 리스트를 병합하면 원본 항목 수나 회차별 값이 달라질 수 있으므로 본문이 같은 정의만 재사용한다.
            var name = "S" + entry.Stream + "F" + entry.Function + "_Log" + (_messages.Count + 1);
            var message = File.Add(name, entry.Stream, entry.Function, entry.Wait, direction);
            message.SetBody(entry.Body?.Item, entry.Body);
            if (!Equals(message.Body?.ToItem(), entry.Body?.Item))
                throw new FormatException(entry.SxFy + " 원본 본문을 그대로 변환할 수 없습니다.");
            _messages.Add(key, message);
            return message;
        }
    }
}
