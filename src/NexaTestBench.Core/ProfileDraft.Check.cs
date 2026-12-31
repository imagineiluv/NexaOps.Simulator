using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>고칠 곳.</summary>
    /// <param name="Text">무엇이 어떻게 틀렸는지.</param>
    /// <param name="Where">사람이 읽는 자리. 프로필을 열 때의 말과 같다.</param>
    /// <param name="List">어느 목록인지. 프로필 전체의 일이면 null.</param>
    /// <param name="Item">목록에서의 순번. 목록 전체의 일이면 -1.</param>
    /// <param name="Step">시나리오의 몇 번째 단계인지. 단계의 일이 아니면 -1.</param>
    /// <param name="Field">고칠 항목. 하나로 정할 수 없으면 null.</param>
    public sealed record DraftProblem(string Text, string Where, DraftList? List, int Item, int Step, string? Field);

    /// <summary>프로필을 열 때와 같은 규칙으로 검사하고, 틀린 곳이 어느 칸인지 찾는다.</summary>
    public sealed partial class ProfileDraft
    {
        private static readonly string[]
            ProfileNames = new[] { "id", "name", "version", "equipment", "signalNote", "plcItems", "nativePlcBindings", "signalsOn", "safetyOn", "flowSourceRevision", "flowSourceStepCount", "flowOccurrences" },
            ParticipantNames = new[] { "id", "name", "sub" },
            ModeNames = new[] { "id", "name", "target", "hide", "note", "caution" },
            LinkNames = new[] { "id", "name", "client", "server", "kind", "via", "topic", "address", "options", "match", "note", "signals" },
            MessageNames = new[] { "kind", "title", "fields", "replyFields", "topic", "vary", "body", "renew", "key", "answer" },
            ScenarioNames = new[] { "id", "name", "group", "modes", "goal", "prep", "wave", "timers", "steps" },
            StepNames =
            new[] {
                "t", "from", "to", "at", "modes", "link", "msg", "sig", "on", "plcItem", "plcValue", "label", "note", "text", "expect", "ask", "do", "check", "limit", "since",
                "wait", "off", "tone", "frame", "items", "json", "see", "early", "skip",
            };

        /// <summary>고칠 곳. 하나도 없으면 시험에 쓸 수 있다.</summary>
        public IReadOnlyList<DraftProblem> Check(Func<string,ProfileReadResult>? read=null)
        {
            IReadOnlyList<string> problems = (read?.Invoke(Written)??ProfileFile.Read(Written)).Problems;
            // "S1"보다 "S1의 2단계"를 먼저 견준다.
            Place[] places = problems.Count == 0 ? Array.Empty<Place>() : Places().OrderByDescending(place => place.Label.Length).ToArray();
            DraftProblem[] found = problems.Select(problem => Find(problem, places)).ToArray();
            return found.Concat(EmptySights().Where(empty => !found.Any(problem => problem.Item == empty.Item && problem.Step == empty.Step && problem.Field == "see"))).ToArray();
        }

        private static DraftProblem Find(string problem, Place[] places)
        {
            Place place = places.FirstOrDefault(place => place.IsStartOf(problem)) ?? new Place(string.Empty, null, -1, -1);
            int cut = problem.IndexOf(": ", place.Label.Length, StringComparison.Ordinal);
            (string where, string text) = cut < 0 ? (string.Empty, problem) : (problem[..cut], problem[(cut + 2)..]);
            string[] names = place.Step >= 0 ? StepNames : place.List switch
            {
                null => ProfileNames, DraftList.Participants => ParticipantNames, DraftList.Modes => ModeNames, DraftList.Links => LinkNames,
                DraftList.Signals => Array.Empty<string>(), DraftList.Messages => MessageNames, _ => ScenarioNames,
            };
            // 신호에는 주소밖에 없고, 연결의 주소는 항목의 이름 없이 말로만 적는다.
            string? field = place.List == DraftList.Signals || text.Contains("쓸 주소를 포트까지", StringComparison.Ordinal) ? "address" : FieldIn(text, names);
            if (place.Label.StartsWith("plcItems", StringComparison.Ordinal)) field = "plcItems";
            return new DraftProblem(text, where, place.List, place.Item, place.Step, field);
        }

        /// <summary>검사하는 쪽이 자리를 적는 말마다 그 자리를 적는다.</summary>
        private IEnumerable<Place> Places()
        {
            yield return new Place("프로필", null, -1, -1);
            yield return new Place("plcItems", null, -1, -1);
            foreach (var item in (Root["plcItems"] as JsonObject ?? new JsonObject()))
                yield return new Place($"plcItems {item.Key}", null, -1, -1);
            foreach (DraftList list in ((DraftList[])Enum.GetValues(typeof(DraftList))))
            {
                string key = KeyOf(list);
                yield return new Place(key, list, -1, -1);
                IReadOnlyList<(string Id, JsonNode? Node)> items = ItemsOf(list);
                for (int index = 0; index < items.Count; index++)
                {
                    (string id, JsonNode? node) = items[index];
                    yield return new Place($"{key}의 {index + 1}번째", list, index, -1);
                    string name = IsMap(list) || list == DraftList.Scenarios ? id : TextOf(node, "name") ?? string.Empty;
                    string word = list switch
                    {
                        DraftList.Participants => "참여자 ", DraftList.Modes => "시험 방식 ", DraftList.Links => "연결 ",
                        DraftList.Signals => "신호 ", DraftList.Messages => "메시지 ", _ => string.Empty,
                    };
                    if (name.Length > 0) yield return new Place(word + name, list, index, -1);
                    if (list != DraftList.Scenarios) continue;
                    for (int step = 0; step < StepsOf(index).Count; step++) yield return new Place(ProfileShape.StepName(id, step), list, index, step);
                }
            }
        }

        /// <summary>검사하는 말은 고칠 항목의 이름을 가장 먼저 적는다. 괄호 안은 사람이 적은 값이라서 보지 않는다.</summary>
        private static string? FieldIn(string text, string[] names)
        {
            if (names == StepNames && text.Contains("SKIP", StringComparison.Ordinal)) return "skip";
            if (names == StepNames && text.Contains("구간에 쓸 연결이 ", StringComparison.Ordinal)) return "link";
            if (names == StepNames && text.StartsWith("신호가 ", StringComparison.Ordinal)) return "sig";
            if (names == StepNames && text.StartsWith("메시지가 ", StringComparison.Ordinal)) return "msg";
            if (names == StepNames && text.StartsWith("제한 시간을 ", StringComparison.Ordinal)) return "limit";
            if ((names == StepNames || names == MessageNames) && ValueProblem().Match(text) is { Success: true } value) return $"{(names == StepNames ? "items" : "answer")}/{value.Groups[1].Value}";
            if (names == MessageNames && text.Contains("메시지 이름은 ", StringComparison.Ordinal)) return "id";
            bool missing = text.StartsWith("꼭 적어야 하는 항목이 없습니다", StringComparison.Ordinal);
            return Word().Matches(missing ? text : Aside().Replace(text, string.Empty)).Cast<Match>().Select(match => match.Value).FirstOrDefault(names.Contains);
        }

        /// <summary>SECS 값 하나가 형식에 맞지 않는다는 말.</summary>
        private static readonly Regex ValueProblemPattern = new(@"^(.+)의 값을 \S+ 형식에 맞게 적으세요\(", RegexOptions.CultureInvariant);

        private static Regex ValueProblem() => ValueProblemPattern;

        private static readonly Regex WordPattern = new("[A-Za-z]+", RegexOptions.CultureInvariant);

        private static Regex Word() => WordPattern;

        private static readonly Regex AsidePattern = new(@"\([^)]*\)", RegexOptions.CultureInvariant);

        private static Regex Aside() => AsidePattern;

        private sealed record Place(string Label, DraftList? List, int Item, int Step)
        {
            /// <summary>시나리오와 단계의 자리 뒤에는 "(설비 검증)"이나 "의 frame"이 붙기도 한다.</summary>
            public bool IsStartOf(string problem) =>
                problem.StartsWith(Label, StringComparison.Ordinal) &&
                (problem[Label.Length..].StartsWith(": ", StringComparison.Ordinal) || (List == DraftList.Scenarios && (problem[Label.Length..].StartsWith("(", StringComparison.Ordinal) || problem[Label.Length..].StartsWith("의 ", StringComparison.Ordinal))));
        }
    }
}
