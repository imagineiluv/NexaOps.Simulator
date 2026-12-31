using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>두 로그를 맞춰 보는 일을 차례로 한다.</summary>
    /// <remarks>
    /// 1. 연결과 보낸 쪽마다 번호를 가리고 맞춰, 어느 번호가 어느 번호인지 정한다.
    /// 2. 시험의 번호를 기준의 번호로 바꿔 다시 맞춘다. 되풀이되는 작업에서 하나가 빠져도 어느 것이 빠졌는지 안다.
    /// 3. 짝지은 것의 값, 답, 순서, 걸린 시간을 본다.
    /// 답은 따로 맞추지 않고 요청을 따라간다. 답끼리는 모두 같아 보여서, 하나가 빠지면 뒤가 줄줄이 어긋난다.
    /// </remarks>
    internal sealed class Comparer
    {
        private readonly Trace _inBase;
        private readonly Trace _inTest;
        private readonly CompareRules _rules;

        public Comparer(Trace inBase, Trace inTest, CompareRules rules)
        {
            _inBase = inBase;
            _inTest = inTest;
            _rules = rules;
        }

        private const int Passes = 3;

        /// <summary>이보다 오래 쉬었다 온 것은 사람이 시킨 일로 보고, 얼마나 걸렸는지 비교하지 않는다.</summary>
        private static readonly TimeSpan Idle = TimeSpan.FromSeconds(10);

        private static readonly string[] TimeForms = new[] { "yyyyMMddHHmmss", "yyyyMMddHHmmssff", "yyyyMMddHHmmssfff", "yyMMddHHmmss", "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm:ss.fff", "yyyy-MM-ddTHH:mm:ss", "yyyy/MM/dd HH:mm:ss" };

        private enum Look { Whole, Masked, Name }

        private NumberLinks _links = new(Array.Empty<(string Name, string Base, string Test)>());

        /// <summary>두 로그에서 짝지은 일. 요청과 답을 따로 센다.</summary>
        private sealed record Match(TraceEvent Base, TraceEvent Test, TraceRow Row);

        public TraceComparison Run()
        {
            var whole = new List<TraceDifference>();
            foreach (string line in _inBase.Unread) whole.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, TraceText.Unread("기준", line)));
            foreach (string line in _inTest.Unread) whole.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, TraceText.Unread("시험", line)));

            TraceEvent[] one = _inBase.Events.Where(IsMain).ToArray(), other = _inTest.Events.Where(IsMain).ToArray();
            int periodic = _inBase.Events.Concat(_inTest.Events).Count(IsPeriodic);
            HashSet<string> seen = new HashSet<string>(_inBase.Events.Concat(_inTest.Events).Where(item => !IsPeriodic(item)).Select(item => item.Link));
            ProfileLink[] silent = _inBase.Links.Where(link => !seen.Contains(link.Id)).ToArray();
            if (one.Length == 0) whole.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, "기준 로그에 비교할 메시지와 신호 없음. 파일과 시간 범위 확인."));
            if (other.Length == 0) whole.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, "시험 로그에 비교할 메시지와 신호 없음. 파일과 시간 범위 확인."));
            if (one.Length == 0 || other.Length == 0) return new(_inBase, _inTest, Array.Empty<TraceRow>(), whole, periodic, silent);

            if (Pair(one, other) is not List<(TraceEvent, TraceEvent)> pairs)
            {
                whole.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, "두 로그가 너무 달라 짝을 맞추지 못함. 같은 작업의 로그인지 확인."));
                return new(_inBase, _inTest, Array.Empty<TraceRow>(), whole, periodic, silent);
            }

            var tests = pairs.ToDictionary(pair => pair.Item1, pair => pair.Item2);
            var matched = pairs.Select(pair => pair.Item2).ToHashSet();
            List<TraceRow> rows = one.Select(item => new TraceRow(item, tests.GetValueOrDefault(item))).ToList();
            List<TraceEvent> extras = other.Where(item => !matched.Contains(item)).ToList();
            TraceRow[] moved = TakeMoved(rows, extras);

            List<Match> matches = MatchesOf(rows);
            foreach (TraceRow row in rows)
            {
                if (row.Test is null) Missing(row, matches);
                else Judge(row);
            }

            foreach (TraceRow row in moved) row.Add(new(DifferenceKind.Order, TraceVerdict.Different, $"{Who(row.Any)} 순서 바뀜. 같은 연결의 다른 메시지와 앞뒤가 바뀜."), _rules);
            HashSet<Match> late = new HashSet<Match>(Order(matches, moved));
            Slow(matches.Where(match => !late.Contains(match) && !moved.Contains(match.Row)).ToList());
            Insert(rows, extras, matches);
            whole.AddRange(Gone());
            return new(_inBase, _inTest, rows, whole, periodic, silent);
        }

        /// <summary>따로 맞출 것. 요청이 있는 답과 주기 메시지는 뺀다.</summary>
        private bool IsMain(TraceEvent one) => !IsPeriodic(one) && one.Request is null;

        private bool IsPeriodic(TraceEvent one) => _rules.Periodic.Contains((one.Request ?? one).Name);

        // ---- 짝짓기

        private List<(TraceEvent Base, TraceEvent Test)>? Pair(TraceEvent[] one, TraceEvent[] other)
        {
            if (PairAll(one, other, Look.Masked) is not List<(TraceEvent, TraceEvent)> pairs) return null;
            for (int pass = 1; pass < Passes; pass++)
            {
                _links = new NumberLinks(NumbersIn(pairs));
                if (PairAll(one, other, Look.Whole) is not List<(TraceEvent, TraceEvent)> better) return null;
                bool settled = better.SequenceEqual(pairs);
                pairs = better;
                if (settled) break;
            }

            return pairs;
        }

        private List<(TraceEvent, TraceEvent)>? PairAll(TraceEvent[] one, TraceEvent[] other, Look from)
        {
            var pairs = new List<(TraceEvent, TraceEvent)>();
            ILookup<(string, string), TraceEvent> others = other.ToLookup(item => (item.Link, item.Sender));
            foreach (IGrouping<(string, string), TraceEvent> group in one.GroupBy(item => (item.Link, item.Sender)))
                if (!PairGroup(group.ToArray(), others[group.Key].ToArray(), from, pairs)) return null;
            return pairs;
        }

        /// <summary>똑같은 것을 먼저 맞추고, 그 사이에 남은 것끼리 번호를 가리고, 그래도 남은 것은 이름만으로 맞춘다.</summary>
        private bool PairGroup(TraceEvent[] one, TraceEvent[] other, Look look, List<(TraceEvent, TraceEvent)> pairs)
        {
            if (one.Length == 0 || other.Length == 0) return true;
            if (Diff.Match(Array.ConvertAll(one, item => TokenOf(item, look, false)), Array.ConvertAll(other, item => TokenOf(item, look, true))) is not List<(int One, int Other)> found) return false;
            (int nextOne, int nextOther) = (0, 0);
            foreach ((int at, int there) in found.Append((one.Length, other.Length)))
            {
                if (look != Look.Name && !PairGroup(Bcl.Part(one, nextOne, at), Bcl.Part(other, nextOther, there), look + 1, pairs)) return false;
                if (at < one.Length) pairs.Add((one[at], other[there]));
                (nextOne, nextOther) = (at + 1, there + 1);
            }

            return true;
        }

        private string TokenOf(TraceEvent one, Look look, bool isTest)
        {
            string name = one.IsReply ? one.Name + " 답" : one.Name;
            return look == Look.Name ? name : string.Join("\u001f", one.Values.Select(value => Plain(value, look, isTest)).Prepend(name));
        }

        private string Plain(TraceValue value, Look look, bool isTest)
        {
            if (_rules.Ignored.Contains(value.Name)) return "-";
            if (!IsNumber(value)) return IsTime(value.Value) ? "@" : value.Value;
            // 짝이 없는 번호는 기준의 어떤 번호와도 같아 보이면 안 된다.
            return look == Look.Masked ? "*" : isTest ? _links.BaseOf(value.Name, value.Value) ?? "?" + value.Value : value.Value;
        }

        private bool IsNumber(TraceValue value) => value.Value.Length > 0 && _rules.Numbers.Contains(value.Name);

        private static bool IsTime(string value) => value.Length >= 12 && DateTime.TryParseExact(value, TimeForms, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

        /// <summary>번호 말고는 모두 같은 짝에서만 번호를 모은다. 이름만 같은 짝은 서로 다른 일일 수 있다.</summary>
        private IEnumerable<(string, string, string)> NumbersIn(IEnumerable<(TraceEvent Base, TraceEvent Test)> pairs)
        {
            foreach ((TraceEvent one, TraceEvent other) in pairs.OrderBy(pair => pair.Base.At))
            {
                if (TokenOf(one, Look.Masked, false) != TokenOf(other, Look.Masked, true)) continue;
                IEnumerable<(TraceValue First, TraceValue Second)> values = one.Values.Zip(other.Values);
                if (one.Reply is TraceEvent answer && other.Reply is TraceEvent otherAnswer) values = values.Concat(answer.Values.Zip(otherAnswer.Values));
                foreach ((TraceValue first, TraceValue second) in values)
                    if (first.Name == second.Name && IsNumber(first) && IsNumber(second)) yield return (first.Name, first.Value, second.Value);
            }
        }

        /// <summary>한쪽에서는 빠지고 다른 쪽에서는 더 온 같은 것은 자리만 바뀐 것이다.</summary>
        private TraceRow[] TakeMoved(List<TraceRow> rows, List<TraceEvent> extras)
        {
            var moved = new List<TraceRow>();
            foreach (TraceRow row in rows.Where(row => row.Test is null))
            {
                int at = extras.FindIndex(extra => extra.Link == row.Base!.Link && extra.Sender == row.Base.Sender && TokenOf(extra, Look.Whole, true) == TokenOf(row.Base, Look.Whole, false));
                if (at < 0) continue;
                row.Test = extras[at];
                extras.RemoveAt(at);
                moved.Add(row);
            }

            return moved.ToArray();
        }

        // ---- 한 줄씩 보기

        private void Judge(TraceRow row)
        {
            (TraceEvent one, TraceEvent other) = (row.Base!, row.Test!);
            Values(row, one, other);
            if (one.IsReply) return;
            if (one.Reply is TraceEvent answer && other.Reply is TraceEvent otherAnswer)
            {
                Values(row, answer, otherAnswer);
            }
            else if (one.Reply is TraceEvent expected)
            {
                TimeSpan took = expected.At - one.At;
                if (Ended(_inTest, other.At + took, took)) row.Add(new(DifferenceKind.NoReply, TraceVerdict.Unknown, $"{one.Title} 답 전에 시험 로그 끝남."), _rules);
                else row.Add(new(DifferenceKind.NoReply, TraceVerdict.Different, $"{one.Title} 답 없음. 기준은 {TraceText.Seconds(took)} 만에 {Korean.Josa(TraceText.SenderOf(expected), "이", "가")} 답함."), _rules);
            }
            else if (other.Reply is TraceEvent added)
            {
                TimeSpan took = added.At - other.At;
                if (Ended(_inBase, one.At + took, took)) row.Add(new(DifferenceKind.ExtraReply, TraceVerdict.Unknown, $"{one.Title} 답 전에 기준 로그 끝남."), _rules);
                else row.Add(new(DifferenceKind.ExtraReply, TraceVerdict.Different, $"{one.Title}에 답이 옴. 기준에는 답이 없음."), _rules);
            }
        }

        private void Values(TraceRow row, TraceEvent one, TraceEvent other)
        {
            if (one.Problem is not null) row.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, $"기준의 {one.Title} 본문 확인 못 함. {one.Problem}"), _rules);
            if (other.Problem is not null) row.Add(new(DifferenceKind.Unread, TraceVerdict.Unknown, $"시험의 {other.Title} 본문 확인 못 함. {other.Problem}"), _rules);
            if (one.Problem is not null || other.Problem is not null) return;

            for (int at = 0; at < Math.Max(one.Values.Count, other.Values.Count); at++)
            {
                TraceValue? first = at < one.Values.Count ? one.Values[at] : null, second = at < other.Values.Count ? other.Values[at] : null;
                string name = (first ?? second)!.Name;
                if (_rules.Ignored.Contains(name)) continue;
                if (first is not null && second is not null)
                {
                    if (IsNumber(first) && IsNumber(second))
                    {
                        if (!_links.Agree(name, first.Value, second.Value)) row.Add(WrongNumber(one, name, first.Value, second.Value), _rules);
                        continue;
                    }

                    if (first.Value == second.Value || (IsTime(first.Value) && IsTime(second.Value))) continue;
                }

                string before = first?.Value ?? "없음", now = second?.Value ?? "없음";
                row.Add(one.Known && other.Known || name == SecsValues.Shape
                    ? new(DifferenceKind.Value, TraceVerdict.Different, $"{one.Title}의 {name} 다름. 기준 {Shown(before)}, 시험 {Shown(now)}.", name, before, now)
                    : new(DifferenceKind.Value, TraceVerdict.Unknown, $"{one.Title}의 {name} 다름. 기준 {Shown(before)}, 시험 {Shown(now)}. 프로필에 없는 메시지라 정상인지 모름.", name, before, now), _rules);
                // 짜임새가 다르면 뒤의 값은 서로 다른 자리의 것이다.
                if (name == SecsValues.Shape || first is null || second is null) return;
            }
        }

        private TraceDifference WrongNumber(TraceEvent one, string name, string before, string now) => new(DifferenceKind.Number, TraceVerdict.Different,
            $"{one.Title}의 {name} 다름. " + (_links.TestOf(name, before) is string expected ? $"기준 {before}의 짝은 {expected}인데 시험은 {now}." : $"시험의 {Korean.Josa(now, "은", "는")} 기준 {_links.BaseOf(name, now)}의 짝인데 기준은 {before}."), name, before, now);

        private static string Shown(string value) => value.Length == 0 ? "빈 값" : value.Length > 200 ? value[..200] + "…" : value;

        private static string Who(TraceEvent one) => one.IsSignal ? $"{one.Title} {one.Values[0].Value}" : one.Title;

        private void Missing(TraceRow row, List<Match> matches)
        {
            TraceEvent one = row.Base!;
            Match? before = matches.LastOrDefault(match => match.Base.At <= one.At);
            TimeSpan gap = before is null ? TimeSpan.Zero : one.At - before.Base.At;
            row.Add(before is not null && Ended(_inTest, before.Test.At + gap, gap)
                ? new(DifferenceKind.Missing, TraceVerdict.Unknown, $"{Who(one)} 전에 시험 로그 끝남. 시험이 멈췄는지, 로그를 일찍 끊었는지 확인.")
                : new(DifferenceKind.Missing, TraceVerdict.Different, $"{Who(one)} 빠짐.{NumbersOf(one)} {Korean.Josa(TraceText.SenderOf(one), "이", "가")} 보내야 하는 것."), _rules);
        }

        /// <summary>그때까지 지켜봤어야 빠졌다고 말할 수 있다. 조금 늦는 것까지 기다린다.</summary>
        private bool Ended(Trace trace, DateTimeOffset expected, TimeSpan gap) => trace.Last < expected + (Bcl.Times(gap, 0.5) > _rules.SlowerBy ? Bcl.Times(gap, 0.5) : _rules.SlowerBy);

        private string NumbersOf(TraceEvent one) =>
            string.Concat(one.Values.Where(IsNumber).Select(value => $" {value.Name} {value.Value}")) is { Length: > 0 } numbers ? numbers + "." : string.Empty;

        // ---- 순서와 시간

        private static List<Match> MatchesOf(List<TraceRow> rows)
        {
            var matches = new List<Match>();
            foreach (TraceRow row in rows)
            {
                if (row.Test is null) continue;
                matches.Add(new(row.Base!, row.Test, row));
                if (row.Base!.Reply is TraceEvent answer && row.Test.Reply is TraceEvent other) matches.Add(new(answer, other, row));
            }

            return matches.OrderBy(match => match.Base.At).ToList();
        }

        /// <summary>앞뒤가 뒤집힌 것을 찾는다. 하나가 늦어 여럿과 뒤집혔으면 그 하나만 적는다.</summary>
        private IEnumerable<Match> Order(List<Match> matches, TraceRow[] moved)
        {
            const int most = 200_000;
            var crossed = new Dictionary<int, HashSet<int>>();
            int found = 0, ready = 0;
            var seen = new SortedSet<(DateTimeOffset At, int Index)>();
            for (int at = 0; at < matches.Count && found < most; at++)
            {
                if (moved.Contains(matches[at].Row)) continue;
                for (; matches[ready].Base.At < matches[at].Base.At - _rules.Blur; ready++)
                    if (!moved.Contains(matches[ready].Row)) seen.Add((matches[ready].Test.At, ready));
                foreach ((_, int earlier) in seen.GetViewBetween((matches[at].Test.At + _rules.Blur, int.MaxValue), (DateTimeOffset.MaxValue, int.MaxValue)))
                {
                    found++;
                    Of(at).Add(earlier);
                    Of(earlier).Add(at);
                }
            }

            var late = new List<(Match Match, string Text)>();
            while (crossed.Count > 0)
            {
                int worst = crossed.OrderByDescending(pair => pair.Value.Count).ThenByDescending(pair => matches[pair.Key].Base.FromTarget).ThenByDescending(pair => pair.Key).First().Key;
                Match match = matches[worst];
                int near = crossed[worst].MinBy(index => Math.Abs(index - worst));
                bool after = near < worst;
                late.Add((match, $"{Who(match.Base)} 순서 바뀜. 기준은 {Who(matches[near].Base)} {(after ? "뒤" : "앞")}, 시험은 {(after ? "앞" : "뒤")}."));
                foreach (int other in crossed[worst])
                    if (crossed[other].Remove(worst) && crossed[other].Count == 0) crossed.Remove(other);
                crossed.Remove(worst);
            }

            // 요청의 자리가 바뀌면 답도 따라 바뀐다. 요청만 적는다.
            HashSet<TraceEvent> asked = new HashSet<TraceEvent>(late.Select(one => one.Match.Base));
            foreach ((Match match, string text) in late)
                if (match.Base.Request is null || !asked.Contains(match.Base.Request)) match.Row.Add(new(DifferenceKind.Order, TraceVerdict.Different, text), _rules);
            return late.Select(one => one.Match);

            HashSet<int> Of(int index) => crossed.TryGetValue(index, out HashSet<int>? set) ? set : crossed[index] = new HashSet<int>();
        }

        private void Slow(List<Match> matches)
        {
            for (int at = 0; at < matches.Count; at++)
            {
                Match match = matches[at];
                if (!match.Base.FromTarget) continue;
                // 답은 요청부터, 스스로 보낸 것은 바로 앞의 일부터 잰다.
                (DateTimeOffset Base, DateTimeOffset Test)? since = match.Base.Request is TraceEvent asked ? (asked.At, match.Test.Request!.At) : at > 0 ? (matches[at - 1].Base.At, matches[at - 1].Test.At) : null;
                if (since is not (DateTimeOffset, DateTimeOffset) start) continue;
                TimeSpan before = match.Base.At - start.Item1, now = match.Test.At - start.Item2;
                if (before > Idle || now <= before + _rules.SlowerBy || now <= Bcl.Times(before, _rules.SlowerTimes)) continue;
                match.Row.Add(new(DifferenceKind.Slow, TraceVerdict.Caution, $"{Who(match.Base)} 느려짐. 기준 {TraceText.Seconds(before)}, 시험 {TraceText.Seconds(now)}.", null, TraceText.Seconds(before), TraceText.Seconds(now)), _rules);
            }
        }

        /// <summary>시험에만 있는 것을 시험에서 바로 앞에 있던 짝 뒤에 넣는다.</summary>
        private void Insert(List<TraceRow> rows, List<TraceEvent> extras, List<Match> matches)
        {
            var same = rows.Where(row => row.Test is not null).Select(row => (row.Test!.Link, row.Test.Sender, TokenOf(row.Test, Look.Whole, true))).ToHashSet();
            foreach (TraceEvent extra in extras)
            {
                var row = new TraceRow(null, extra);
                bool twice = !extra.IsSignal && same.Contains((extra.Link, extra.Sender, TokenOf(extra, Look.Whole, true)));
                Match? before = matches.Where(match => match.Test.At <= extra.At).MaxBy(match => match.Test.At);
                TimeSpan gap = before is null ? TimeSpan.Zero : extra.At - before.Test.At;
                row.Add(before is not null && Ended(_inBase, before.Base.At + gap, gap)
                    ? new(DifferenceKind.Extra, TraceVerdict.Unknown, $"{Who(extra)} 전에 기준 로그 끝남. 기준 로그의 시간 범위 확인.")
                    : new(DifferenceKind.Extra, TraceVerdict.Different, $"{Who(extra)} {(twice ? "한 번 더 옴" : "더 옴")}.{NumbersOf(extra)} 기준에는 없음."), _rules);
                int at = rows.FindLastIndex(other => other.Test is not null && other.Test.At <= extra.At);
                rows.Insert(at + 1, row);
            }
        }

        /// <summary>기준에서 되풀이되던 메시지가 시험에서 하나도 없는지 본다. 시험이 짧아 아직 올 때가 아니었으면 넘어간다.</summary>
        private IEnumerable<TraceDifference> Gone()
        {
            foreach (IGrouping<(string, string), TraceEvent> group in _inBase.Events.Where(one => IsPeriodic(one) && !one.IsReply).GroupBy(one => (one.Name, one.Sender)))
            {
                TraceEvent[] all = group.ToArray();
                if (all.Length < 2 || _inTest.Events.Any(one => (one.Name, one.Sender) == group.Key)) continue;
                TimeSpan each = Bcl.Times(all[^1].At - all[0].At, 1.0 / (all.Length - 1));
                if (_inTest.Last - _inTest.First >= Bcl.Times(each, 2)) yield return new(DifferenceKind.Gone, TraceVerdict.Caution, $"{all[0].Title} 없음. 기준은 {TraceText.Seconds(each)}마다 {Korean.Josa(TraceText.SenderOf(all[0]), "이", "가")} 보냄.");
            }
        }
    }
}
