using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>사람이 의도한 것으로 정한 차이. 적은 칸이 모두 맞는 차이만 넘긴다.</summary>
    /// <param name="Message">메시지나 신호의 이름.</param>
    /// <param name="Reason">왜 정상인지. 비워 둘 수 없다.</param>
    /// <param name="Kind">차이의 종류. 예: 값 다름. 비우면 모든 종류다.</param>
    /// <param name="Field">값의 이름.</param>
    /// <param name="Base">기준 로그의 값.</param>
    /// <param name="Test">시험 로그의 값.</param>
    public sealed record AcceptedDifference(string Message, string Reason, string? Kind = null, string? Field = null, string? Base = null, string? Test = null)
    {
        internal bool Covers(string message, TraceDifference difference) =>
            Message == message && Is(Kind, TraceText.NameOf(difference.Kind)) && Is(Field, difference.Field) && Is(Base, difference.Base) && Is(Test, difference.Test);

        private static bool Is(string? wanted, string? actual) => wanted is null || wanted == actual;
    }

    /// <summary>두 로그를 비교할 때 무엇을 어떻게 볼지.</summary>
    public sealed class CompareRules
    {
        /// <summary>순서를 볼 때, 다른 연결끼리나 서로 엇갈려 보낸 것은 이보다 멀리 떨어져야 순서로 본다. 로그를 남기는 때가 조금씩 다르다.</summary>
        public TimeSpan Blur { get; init; } = TimeSpan.FromMilliseconds(100);

        /// <summary>기준보다 이만큼 넘게, 그리고 <see cref="SlowerTimes"/>배 넘게 걸리면 느려진 것으로 본다.</summary>
        public TimeSpan SlowerBy { get; init; } = TimeSpan.FromMilliseconds(500);

        public double SlowerTimes { get; init; } = 1.5;

        /// <summary>시험마다 바뀌지만 서로 이어져야 하는 번호의 이름. 무시하지 않고 기준의 번호와 짝지어 본다.</summary>
        public ISet<string> Numbers { get; init; } = null!;

        /// <summary>비교하지 않을 값의 이름.</summary>
        public ISet<string> Ignored { get; init; } = new HashSet<string> { "DATAID" };

        /// <summary>주기로 오가서 횟수를 보지 않을 메시지나 신호의 이름.</summary>
        public ISet<string> Periodic { get; init; } = new HashSet<string> { "S1F1", "Alive" };

        public IReadOnlyList<AcceptedDifference> Accepted { get; init; } = Array.Empty<AcceptedDifference>();

        /// <summary>프로필에 vary나 renew로 적은 값이 이어지는 번호다. 이름이 같으면 다른 메시지에서도 같은 번호로 본다.</summary>
        public static CompareRules Of(Profile profile) => new() { Numbers = NumbersOf(profile) };

        private static HashSet<string> NumbersOf(Profile profile) => new HashSet<string>(profile.Messages.Values.SelectMany(message => (message.Vary ?? Array.Empty<string>()).Concat(message.Renew ?? Array.Empty<string>())));

        /// <summary>프로필의 규칙에 파일에 적은 규칙을 더한다. 잘못 적은 곳이 있으면 쓰지 않고 까닭을 돌려준다.</summary>
        public static (CompareRules? Rules, string? Problem) Read(string json, Profile profile)
        {
            RulesFile? file;
            try
            {
                file = JsonSerializer.Deserialize<RulesFile>(json, RulesJson.Options);
            }
            catch (JsonException wrong)
            {
                return (null, $"비교 규칙 형식이 맞지 않음.{(wrong.LineNumber is long line ? $" {line + 1}번째 줄 확인." : string.Empty)}");
            }

            if (file is null) return (null, "비교 규칙이 비어 있음.");
            string[] kinds = ((DifferenceKind[])Enum.GetValues(typeof(DifferenceKind))).Select(TraceText.NameOf).ToArray();
            foreach (AcceptedDifference one in file.Accept ?? Array.Empty<AcceptedDifference>())
            {
                if (string.IsNullOrWhiteSpace(one.Message)) return (null, "accept에 message가 없음. 어느 메시지의 차이인지 적어야 함.");
                if (string.IsNullOrWhiteSpace(one.Reason)) return (null, $"accept의 {one.Message}에 reason이 없음. 정상으로 보는 사유를 적어야 함.");
                if (one.Kind is not null && !kinds.Contains(one.Kind)) return (null, $"accept의 {one.Message}에 모르는 kind {one.Kind}. 쓸 수 있는 것: {string.Join(", ", kinds)}");
            }

            var plain = Of(profile);
            return (new CompareRules
            {
                Numbers = plain.Numbers.Concat(file.Numbers ?? Array.Empty<string>()).ToHashSet(),
                Ignored = plain.Ignored.Concat(file.Ignore ?? Array.Empty<string>()).ToHashSet(),
                Periodic = plain.Periodic.Concat(file.Periodic ?? Array.Empty<string>()).ToHashSet(),
                Accepted = file.Accept ?? Array.Empty<AcceptedDifference>(),
            }, null);
        }
    }

    internal sealed record RulesFile(IReadOnlyList<string>? Numbers, IReadOnlyList<string>? Ignore, IReadOnlyList<string>? Periodic, IReadOnlyList<AcceptedDifference>? Accept);

    internal static class RulesJson
    {
        public static JsonSerializerOptions Options { get; } = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        };
    }
}
