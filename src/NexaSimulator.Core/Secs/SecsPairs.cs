using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Buffers.Binary;
using NexaGEM.Abstractions;
using System.Text.RegularExpressions;

namespace NexaSimulator.Secs
{
    /// <summary>요청·응답 짝에서 그 메시지가 맡은 자리.</summary>
    public enum PairKind
    {
        /// <summary>짝이 없고, 짝이 있어야 하는 메시지도 아니다.</summary>
        None,

        /// <summary>응답을 받은 요청.</summary>
        Request,

        /// <summary>요청에 맞는 응답.</summary>
        Reply,

        /// <summary>응답을 바랐는데(W) 로그에 응답이 없는 요청.</summary>
        NoReply,

        /// <summary>로그에 요청이 없는 응답.</summary>
        NoRequest,
        ErrorRequest,
        ErrorReply,
        UnmatchedError,
        Disconnected,
        Uncertain,
        InferredRequest,
        InferredReply,
    }

    /// <summary>메시지 하나의 짝.</summary>
    public sealed class SecsPair
    {
        internal SecsPair(PairKind kind, int partner, TimeSpan? elapsed)
        {
            Kind = kind;
            Partner = partner;
            Elapsed = elapsed;
        }

        /// <summary>짝이 없는 메시지.</summary>
        public static SecsPair None { get; } = new SecsPair(PairKind.None, -1, null);

        /// <summary>답을 받지 못한 요청.</summary>
        public static SecsPair Unanswered { get; } = new SecsPair(PairKind.NoReply, -1, null);

        public PairKind Kind { get; }

        /// <summary>짝의 자리(목록에서 몇 번째인지). 없으면 -1.</summary>
        public int Partner { get; }

        /// <summary>요청에서 응답까지 걸린 시간. 시각을 읽지 못했으면 null.</summary>
        public TimeSpan? Elapsed { get; }

        /// <summary>화면에 보일 글. 예: 12 ms, 1.25 s, 답 없음.</summary>
        public string Text
        {
            get
            {
                switch (Kind)
                {
                    case PairKind.NoReply: return "답 없음";
                    case PairKind.NoRequest: return "요청 없음";
                    case PairKind.ErrorRequest:
                    case PairKind.ErrorReply: return "오류 응답";
                    case PairKind.UnmatchedError: return "오류 · 원 요청 미확인";
                    case PairKind.Disconnected: return "연결 종료";
                    case PairKind.Uncertain: return "판정 불가";
                    case PairKind.InferredRequest:
                    case PairKind.InferredReply: return "추정";
                    case PairKind.Request:
                    case PairKind.Reply: return Elapsed is null ? "짝 있음" : SecsPairs.Format(Elapsed.Value);
                    default: return string.Empty;
                }
            }
        }
    }

    /// <summary>
    /// 로그의 요청과 응답을 짝짓는다. 접속별로 SystemBytes와 원 헤더를 확인하고 불확실한 결과를 구분한다.
    /// </summary>
    public static class SecsPairs
    {
        /// <summary>응답을 기다리는 같은 SxFy 요청을 이만큼까지만 기억한다(W 없이 끝없이 오는 메시지 때문).</summary>
        private const int MaxOpen = 256;

        private static readonly Regex DateTimePattern = new Regex(
            @"(?<y>\d{4})[-/.](?<mo>\d{2})[-/.](?<d>\d{2})[ T](?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?:[.,:](?<f>\d{1,7}))?",
            RegexOptions.CultureInvariant);

        private static readonly Regex ClockPattern = new Regex(
            @"(?<![\d:])(?<h>\d{2}):(?<mi>\d{2}):(?<s>\d{2})(?:[.,:](?<f>\d{1,7}))?", RegexOptions.CultureInvariant);

        /// <summary>구분 글자 없이 붙여 쓴 시각: HHmmss, HHmmssfff, yyyyMMddHHmmss, yyyyMMddHHmmssfff.</summary>
        private static readonly Regex DigitsPattern = new Regex(@"^\D*(?<n>\d{6}|\d{9}|\d{14}|\d{17})\D*$", RegexOptions.CultureInvariant);

        /// <summary>목록의 메시지마다 짝을 찾는다. 돌려주는 목록은 <paramref name="entries"/>와 길이가 같다.</summary>
        public static IReadOnlyList<SecsPair> Find(IReadOnlyList<LogEntry> entries)
        {
            if (entries is null) throw new ArgumentNullException(nameof(entries));
            var pairs = new SecsPair[entries.Count];
            foreach (var group in Enumerable.Range(0, entries.Count).GroupBy(i => (entries[i].ConnectionId, entries[i].ConnectionEpoch)))
            {
                var open = new Dictionary<int, List<int>>();
                foreach (var i in group)
                {
                    var entry = entries[i];
                    if (entry.Stream == 9)
                    {
                        if (OriginalHeader(entry) is { } original &&
                            open.TryGetValue(original.Stream * 256 + original.Function, out var requests))
                            PairReply(entries, pairs, requests, i, original.SystemBytes, error: true, original.SessionId);
                        pairs[i] ??= new SecsPair(PairKind.UnmatchedError, -1, null);
                    }
                    else if ((entry.Function & 1) != 0)
                    {
                        var key = entry.Stream * 256 + entry.Function;
                        if (!open.TryGetValue(key, out var requests)) open[key] = requests = new List<int>();
                        if (requests.Count == MaxOpen)
                        {
                            pairs[requests[0]] = new SecsPair(PairKind.Uncertain, -1, null);
                            requests.RemoveAt(0);
                        }
                        requests.Add(i);
                    }
                    else
                    {
                        var key = entry.Stream * 256 + entry.Function - 1;
                        var candidates = entry.Function == 0
                            ? open.Where(p => p.Key / 256 == entry.Stream).SelectMany(p => p.Value)
                            : open.TryGetValue(key, out var requests) ? (IEnumerable<int>)requests : Array.Empty<int>();
                        PairReply(entries, pairs, candidates, i, entry.SystemBytes, error: false);
                        pairs[i] ??= new SecsPair(PairKind.NoRequest, -1, null);
                    }
                    if (pairs[i] is { Partner: >= 0 } match)
                    {
                        var request = entries[match.Partner];
                        open[request.Stream * 256 + request.Function].Remove(match.Partner);
                    }
                }

                var ended = entries[group.Last()].ConnectionEnded;
                foreach (var i in group)
                    pairs[i] ??= entries[i].Wait
                        ? new SecsPair(ended ? PairKind.Disconnected : PairKind.NoReply, -1, null)
                        : SecsPair.None;
            }
            return pairs;
        }

        internal static (int Stream, int Function, uint SystemBytes, ushort SessionId, bool Wait)? OriginalHeader(LogEntry entry)
        {
            var header = entry.Body?.Item;
            if (entry.Stream != 9 || entry.Function is not (1 or 3 or 5 or 7 or 9 or 11) ||
                header?.Format != SecsFormat.Binary || header.RawData.Length != 10) return null;
            var bytes = header.RawData.Span;
            if (bytes[4] != 0 || bytes[5] != 0) return null;
            return (bytes[2] & 0x7f, bytes[3], BinaryPrimitives.ReadUInt32BigEndian(bytes.Slice(6)), BinaryPrimitives.ReadUInt16BigEndian(bytes), (bytes[2] & 0x80) != 0);
        }

        /// <summary>걸린 시간을 짧게 적는다.</summary>
        public static string Format(TimeSpan elapsed)
        {
            var ms = elapsed.TotalMilliseconds;
            if (ms < 1000) return Math.Round(ms).ToString(CultureInfo.InvariantCulture) + " ms";
            return (ms / 1000).ToString(ms < 10000 ? "0.00" : "0.0", CultureInfo.InvariantCulture) + " s";
        }

        /// <summary>로그의 시각 글을 읽는다. 날짜가 없으면 1년 1월 1일의 시각으로 돌려준다.</summary>
        public static bool TryTime(string? text, out DateTime time, out bool hasDate)
        {
            time = default;
            hasDate = false;
            if (string.IsNullOrWhiteSpace(text)) return false;
            try
            {
                var match = DateTimePattern.Match(text);
                if (match.Success)
                {
                    hasDate = true;
                    time = new DateTime(Number(match, "y"), Number(match, "mo"), Number(match, "d")) + Clock(match);
                    return true;
                }

                match = ClockPattern.Match(text);
                if (match.Success)
                {
                    time = DateTime.MinValue + Clock(match);
                    return true;
                }

                match = DigitsPattern.Match(text);
                if (!match.Success) return false;
                var digits = match.Groups["n"].Value;
                hasDate = digits.Length >= 14;
                var date = hasDate ? new DateTime(Part(digits, 0, 4), Part(digits, 4, 2), Part(digits, 6, 2)) : DateTime.MinValue;
                var clock = hasDate ? digits.Substring(8) : digits;
                var span = new TimeSpan(0, Part(clock, 0, 2), Part(clock, 2, 2), Part(clock, 4, 2), clock.Length > 6 ? Part(clock, 6, 3) : 0);
                if (span >= TimeSpan.FromDays(1) || Part(clock, 2, 2) > 59 || Part(clock, 4, 2) > 59) return false;
                time = date + span;
                return true;
            }
            catch (ArgumentOutOfRangeException)
            {
                return false; // 13월이나 25시처럼 시각이 아닌 숫자.
            }
        }

        /// <summary>두 시각 글 사이의 시간. 읽지 못하면 null.</summary>
        public static TimeSpan? Between(string? from, string? to) => Elapsed(from, to);

        private static TimeSpan? Elapsed(string? from, string? to)
        {
            if (!TryTime(from, out var start, out var startDate) || !TryTime(to, out var end, out var endDate) || startDate != endDate) return null;
            var elapsed = end - start;
            if (elapsed < TimeSpan.Zero && !startDate) elapsed += TimeSpan.FromDays(1); // 날짜 없는 로그가 자정을 넘겼다.
            return elapsed < TimeSpan.Zero ? (TimeSpan?)null : elapsed;
        }

        private static TimeSpan Clock(Match match)
        {
            var fraction = match.Groups["f"].Success ? match.Groups["f"].Value.PadRight(7, '0') : "0";
            var span = new TimeSpan(Number(match, "h"), Number(match, "mi"), Number(match, "s")) + TimeSpan.FromTicks(long.Parse(fraction, CultureInfo.InvariantCulture));
            if (Number(match, "h") > 23 || Number(match, "mi") > 59 || Number(match, "s") > 59) throw new ArgumentOutOfRangeException(nameof(match));
            return span;
        }

        private static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);

        private static int Part(string digits, int start, int length) => int.Parse(digits.Substring(start, length), CultureInfo.InvariantCulture);

        private static void PairReply(IReadOnlyList<LogEntry> entries, SecsPair[] pairs, IEnumerable<int> candidates,
            int replyIndex, uint? sb, bool error, ushort? originalSession = null)
        {
            var reply = entries[replyIndex];
            var possible = candidates.Where(i => Opposite(entries[i], reply) &&
                (!entries[i].SessionId.HasValue || !(originalSession ?? reply.SessionId).HasValue || entries[i].SessionId == (originalSession ?? reply.SessionId)) &&
                (entries[i].SystemBytes == sb || (!error && (sb is null || entries[i].SystemBytes is null)))).ToList();
            if (sb.HasValue && possible.Any(i => entries[i].SystemBytes == sb))
                possible.RemoveAll(i => entries[i].SystemBytes != sb);
            if (possible.Count == 0) return;
            if (possible.Count > 1)
            {
                var uncertain = new SecsPair(PairKind.Uncertain, -1, null);
                foreach (var i in possible) pairs[i] = uncertain;
                pairs[replyIndex] = uncertain;
                return;
            }

            var index = possible[0];
            var request = entries[index];
            var inferred = !sb.HasValue || !request.SystemBytes.HasValue ||
                request.Direction == LogDirection.Unknown || reply.Direction == LogDirection.Unknown;
            var elapsed = Elapsed(request.Time, reply.Time);
            if (error && inferred)
            {
                pairs[index] = pairs[replyIndex] = new SecsPair(PairKind.Uncertain, -1, null);
                return;
            }
            pairs[index] = new SecsPair(error ? PairKind.ErrorRequest : inferred ? PairKind.InferredRequest : PairKind.Request, replyIndex, elapsed);
            pairs[replyIndex] = new SecsPair(error ? PairKind.ErrorReply : inferred ? PairKind.InferredReply : PairKind.Reply, index, elapsed);
        }

        /// <summary>요청과 응답은 방향이 반대다. 한쪽이라도 방향을 모르면 따지지 않는다.</summary>
        private static bool Opposite(LogEntry request, LogEntry reply) =>
            request.Direction == LogDirection.Unknown || reply.Direction == LogDirection.Unknown || request.Direction != reply.Direction;
    }
}
