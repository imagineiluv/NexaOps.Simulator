using System;
using System.Collections.Generic;
using System.Linq;
using NexaGEM.Abstractions;
using NexaOps.Common;
using NexaSimulator.Secs;

namespace NexaSimulator.Scenarios
{
    /// <summary>
    /// 주고받은 메시지로 시나리오를 만든다. 보낸 요청은 send(받은 답은 reply), 받은 요청은 receive(보낸 답은 answer)가 된다.
    /// SMD에 적힌 값과 다르게 보낸 값은 set에 적고, 보내기 전에 비었던 시간은 delay에 적는다.
    /// </summary>
    public static class ScenarioFromMessages
    {
        /// <summary>이보다 짧은 사이는 적지 않는다.</summary>
        internal static readonly TimeSpan ShortestDelay = TimeSpan.FromMilliseconds(100);

        /// <summary>만든 receive가 기다리는 시간. 사람이 상대를 다루는 동안 기다릴 수 있게 기본값보다 길게 둔다.</summary>
        public const string ReceiveWithin = "30s";

        /// <param name="chosen">고른 메시지(오간 순서).</param>
        /// <param name="all">요청의 답을 찾을 메시지 전체(오간 순서).</param>
        /// <param name="role">이쪽이 맡은 쪽.</param>
        /// <param name="smd">정의.</param>
        /// <param name="define">보낼 메시지의 정의가 SMD에 없을 때 부른다. 정의를 SMD에 넣고 돌려준다. 만들지 못하면 null.</param>
        /// <returns>단계. 고른 것 가운데 요청(홀수 Function)이 없으면 빈 목록.</returns>
        public static List<SecsStep> Build(IReadOnlyList<LogEntry> chosen, IReadOnlyList<LogEntry> all, EquipmentRole role, SmdFile smd, Func<LogEntry, SmdMessage?> define)
            => Build(chosen, all, role, smd, define, false);

        /// <summary>verify를 지정하면 일치하는 원 응답 본문으로 값 비교 단계를 추가한다.</summary>
        public static List<SecsStep> Build(IReadOnlyList<LogEntry> chosen, IReadOnlyList<LogEntry> all, EquipmentRole role, SmdFile smd, Func<LogEntry, SmdMessage?> define, bool verify)
        {
            var other = role == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host;
            var steps = new List<SecsStep>();
            var pairs = SecsPairs.Find(all);
            var replies = new Dictionary<LogEntry, LogEntry>();
            var likely = new Dictionary<LogEntry, LogEntry>(); // SystemBytes가 없어 유일한 후보로 추정한 응답. 이쪽이 답할 본문으로만 쓰고 받은 답을 판정하는 데는 쓰지 않는다.
            for (int i = 0; i < pairs.Count; i++)
            {
                var pair = pairs[i];
                if (pair.Kind != PairKind.Request && pair.Kind != PairKind.InferredRequest) continue;
                var found = all[pair.Partner];
                if (found.Problem != null || found.Notes.Count != 0 || found.Direction == LogDirection.Unknown) continue;
                if (pair.Kind == PairKind.InferredRequest) likely[all[i]] = found;
                else if (all[i].SystemBytes.HasValue && all[i].SystemBytes == found.SystemBytes) replies[all[i]] = found;
            }
            string? before = null; // 앞 단계의 일이 끝난 시각
            foreach (var entry in chosen)
            {
                if (entry.Stream == 9 || (entry.Function & 1) == 0 || entry.Direction == LogDirection.Unknown) continue;
                var readable = entry.Problem == null && entry.Notes.Count == 0;
                if (!readable && entry.Direction == LogDirection.Sent) continue; // 본문을 모르면 보낼 수 없다. 받는 것은 번호만으로 기다린다.
                var reply = entry.Wait && replies.TryGetValue(entry, out var back) ? back : null;
                if (reply is null && entry.Wait && entry.Direction == LogDirection.Received && likely.TryGetValue(entry, out var guess)) reply = guess;
                SecsStep step;
                if (entry.Direction == LogDirection.Sent)
                {
                    if (!(DefinitionOf(entry, role, smd, define) is { } message)) continue;
                    step = new SecsStep { Send = message.Name, Set = Changes(message, entry), Reply = reply is null ? null : "S" + reply.Stream + "F" + reply.Function };
                    if (verify && reply?.Body != null && reply.Notes.Count == 0 && reply.Function != 0)
                    {
                        // 이름이 S6F12뿐인 정의는 단계에서 번호로 읽혀 본문을 견줄 수 없다. 이름을 갖춘 정의만 쓴다.
                        var check = smd.Messages.FirstOrDefault(m => m.Stream == reply.Stream && m.Function == reply.Function && m.IsSentBy(other) &&
                            Named(m) && ReferenceEquals(StepChecker.Find(smd, m.Name), m) && SmdCheck.Compare(reply.Body.Item, m.Body, true).Count == 0 && Equals(m.ToSecs().Root, reply.Body.Item)) ?? define(reply);
                        if (check != null && Named(check))
                        {
                            step.Reply = check.Name;
                            step.Values = true;
                        }
                    }
                    if (SecsPairs.Between(before, entry.Time) is { } gap && gap >= ShortestDelay)
                        step.Delay = DurationText.Format(TimeSpan.FromMilliseconds(Math.Round(gap.TotalMilliseconds / 100) * 100));
                }
                else
                {
                    var definition = readable ? Matching(entry, other, smd).FirstOrDefault() : null;
                    step = new SecsStep { Receive = definition?.Name ?? "S" + entry.Stream + "F" + entry.Function, Within = ReceiveWithin };
                    if (reply != null && DefinitionOf(reply, role, smd, define) is { } answer)
                    {
                        step.Answer = answer.Name;
                        step.Set = Changes(answer, reply);
                    }
                }

                steps.Add(step);
                before = (reply ?? entry).Time ?? entry.Time;
            }

            return steps;
        }

        private static bool Named(SmdMessage message) => !SecsStep.TrySxFy(message.Name, out _, out _);

        private static SmdMessage? DefinitionOf(LogEntry entry, EquipmentRole sender, SmdFile smd, Func<LogEntry, SmdMessage?> define) =>
            Matching(entry, sender, smd).FirstOrDefault(m => Pairs(m, entry) != null) ?? define(entry);

        /// <summary>
        /// 본문이 맞고, 단계에 이름만 적어도 그 정의가 쓰이는 것. SMD에 같은 이름이 여럿이면 단계는 맨 앞 정의를 쓰므로,
        /// 맨 앞 정의가 본문에 맞지 않으면 뺀다.
        /// </summary>
        private static IEnumerable<SmdMessage> Matching(LogEntry entry, EquipmentRole sender, SmdFile smd)
        {
            bool Fits(SmdMessage m) => m.Stream == entry.Stream && m.Function == entry.Function && SmdCheck.Compare(entry.Body?.Item, m.Body).Count == 0;
            foreach (var message in smd.Messages)
            {
                if (!message.IsSentBy(sender) || !Fits(message)) continue;
                var used = StepChecker.Find(smd, message.Name)!;
                if (ReferenceEquals(used, message) || (used.Wait == message.Wait && Fits(used))) yield return used;
            }
        }

        /// <summary>SMD에 적힌 값과 다르게 보낸 값. 모두 같으면 null.</summary>
        private static Dictionary<string, string>? Changes(SmdMessage definition, LogEntry entry)
        {
            var changes = new Dictionary<string, string>();
            foreach (var (item, sent) in Pairs(definition, entry) ?? new List<(SmdItem, SmdItem)>())
            {
                // 자리표시({now} 등)는 보낼 때마다 바뀌는 값이다. 그대로 둔다.
                if (item.HasPlaceholder || Same(item, sent)) continue;
                changes[StepValues.KeyOf(definition, item)] = sent.Value;
            }

            return changes.Count == 0 ? null : changes;
        }

        /// <summary>정의의 값 항목과 실제로 오간 값 항목을 차례로 짝지은 것. 모양이 다르면(되풀이되는 리스트의 수 등) null.</summary>
        private static List<(SmdItem Definition, SmdItem Actual)>? Pairs(SmdMessage definition, LogEntry entry)
        {
            var actual = SmdFile.Create().Add("actual", entry.Stream, entry.Function, entry.Wait, definition.Direction);
            actual.SetBody(entry.Body?.Item);
            var pairs = new List<(SmdItem, SmdItem)>();
            bool Visit(SmdItem? a, SmdItem? b)
            {
                if (a is null || b is null) return a is null && b is null;
                if (a.Format != b.Format || a.Children.Count != b.Children.Count) return false;
                if (!a.IsList) pairs.Add((a, b));
                for (var i = 0; i < a.Children.Count; i++)
                    if (!Visit(a.Children[i], b.Children[i])) return false;
                return true;
            }

            return Visit(definition.Body, actual.Body) ? pairs : null;
        }

        private static bool Same(SmdItem definition, SmdItem sent)
        {
            try
            {
                return Equals(definition.ToItem(), sent.ToItem());
            }
            catch (SmdException)
            {
                return false; // 정의의 값이 틀렸다. 실제로 오간 값을 쓴다.
            }
        }
    }
}
