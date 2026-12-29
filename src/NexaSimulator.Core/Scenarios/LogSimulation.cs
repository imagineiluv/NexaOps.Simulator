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

        /// <summary>응답을 바라지만 쓸 수 있는 응답이 로그에 없는 요청.</summary>
        public int UnansweredCount { get; private set; }

        /// <summary>로그에 방향이 없어 보낸 쪽을 추정한 메시지.</summary>
        public int GuessedCount { get; private set; }

        /// <param name="entries">로그의 메시지(적힌 순서).</param>
        /// <param name="writer">로그를 남긴 쪽.</param>
        /// <param name="role">재현할 역할.</param>
        /// <param name="known">로그에 방향이 없을 때 보낸 쪽을 추정하는 데 쓸 정의. 없으면 표준 메시지의 방향만 본다.</param>
        public static LogSimulation Build(IReadOnlyList<LogEntry> entries, EquipmentRole writer, EquipmentRole role, SmdFile? known = null)
        {
            var plan = new LogSimulation(role);
            entries = plan.FillDirections(entries, writer, known ?? SmdFile.Create());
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
                if (reason == null && (request.Stream == 9 || (request.Function & 1) == 0))
                    reason = "단독 응답 또는 오류";
                if (reason == null && request.Wait && pair.Kind == PairKind.ErrorRequest) reason = "S9 오류로 거부된 요청";
                // 응답이 없거나 쓸 수 없어도 요청은 넣는다. 거래 번호가 없어 추정한 짝은 이쪽이 보낼 응답으로만 쓴다.
                var reply = reason == null && request.Wait ? ReplyOf(request, pair, entries) : null;
                var certain = pair.Kind == PairKind.Request;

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
                    var step = new SecsStep { Send = primary.Name, Reply = certain ? secondary?.Name : reply?.SxFy, Values = certain && secondary?.Body != null };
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
                if (request.Wait && reply == null) plan.UnansweredCount++;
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

        /// <summary>
        /// 방향이 없는 메시지에 보낸 쪽을 추정해 채운 목록. 짝의 방향을 알면 그 반대이고, 모르면 정의와 표준 메시지의 방향을 본다.
        /// 단서가 없는 메시지는 그대로 둔다.
        /// </summary>
        private IReadOnlyList<LogEntry> FillDirections(IReadOnlyList<LogEntry> entries, EquipmentRole writer, SmdFile known)
        {
            if (entries.All(e => e.Direction != LogDirection.Unknown)) return entries;
            var filled = entries.ToArray();
            var pairs = SecsPairs.Find(entries);
            // 응답은 요청을 채운 뒤에 그 반대로 채운다.
            foreach (var i in Enumerable.Range(0, filled.Length).OrderBy(i => filled[i].Function % 2 == 0))
            {
                var entry = filled[i];
                if (entry.Direction != LogDirection.Unknown) continue;
                var partner = pairs[i].Partner >= 0 ? filled[pairs[i].Partner].Direction : LogDirection.Unknown;
                var direction = partner == LogDirection.Sent ? LogDirection.Received
                    : partner == LogDirection.Received ? LogDirection.Sent
                    : SmdCheck.GuessSender(known, entry.Stream, entry.Function, entry.Body?.Item).Sender is not { } sender ? LogDirection.Unknown
                    : sender == writer ? LogDirection.Sent : LogDirection.Received;
                if (direction == LogDirection.Unknown) continue;
                filled[i] = entry.WithDirection(direction);
                GuessedCount++;
            }
            return filled;
        }

        /// <summary>요청에 맞는 정상 응답. 없거나, 중단(F0)이거나, 본문을 읽지 못했으면 null.</summary>
        private static LogEntry? ReplyOf(LogEntry request, SecsPair pair, IReadOnlyList<LogEntry> entries)
        {
            if (pair.Kind != PairKind.Request && pair.Kind != PairKind.InferredRequest) return null;
            var reply = entries[pair.Partner];
            return Invalid(reply) == null && reply.Function != 0 && !reply.Wait && request.SystemBytes == reply.SystemBytes &&
                request.Direction != reply.Direction && request.SessionId == reply.SessionId ? reply : null;
        }

        private static string? Invalid(LogEntry entry)
        {
            if (entry.Problem != null || entry.Notes.Count > 0) return "본문 또는 개수 확인 필요";
            if (entry.Direction == LogDirection.Unknown) return "보낸 쪽 추정 불가";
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
