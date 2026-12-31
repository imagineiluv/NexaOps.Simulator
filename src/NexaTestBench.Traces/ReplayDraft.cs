using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>시나리오로 바꾸지 못했거나 바꾸면서 달라진 것.</summary>
    /// <param name="Blocks">상대가 보낸 것이라, 빠진 채로 시험하면 로그와 다른 상황이 되는지.</param>
    public sealed record ReplayNote(string Text, bool Blocks = false);

    /// <summary>로그를 시나리오로 바꿀 때 정할 것.</summary>
    public sealed record ReplayOptions
    {
        public string Id { get; init; } = "R01";

        public string Name { get; init; } = "로그 재생";

        /// <summary>아무 일도 없던 시간이 이보다 길면 <see cref="ShortIdle"/>로 줄인다. null이면 줄이지 않는다.</summary>
        public TimeSpan? LongestIdle { get; init; } = TimeSpan.FromSeconds(30);

        public TimeSpan ShortIdle { get; init; } = TimeSpan.FromSeconds(5);

        /// <summary>시험 대상을 시작할 상태 파일. null이면 사람이 상태를 맞춘다.</summary>
        public string? StateFile { get; init; }

        /// <summary>로그에서 읽은 범위. 원래 로그와 비교할 때 쓰도록 시나리오에 적는다.</summary>
        public DateTimeOffset? Since { get; init; }

        public DateTimeOffset? Until { get; init; }

        /// <summary>고른 시점보다 앞에 상대가 보낸 온라인 요청. 다시 켠 시험 대상은 온라인이 아니므로 맨 먼저 보낸다.</summary>
        public TraceEvent? Online { get; init; }
    }

    /// <summary>통신 로그를 지금 있는 시험 엔진으로 시험할 수 있는 시나리오로 바꾼다.</summary>
    /// <remarks>
    /// 시각대로 다시 쏘지 않는다. 시험 대상이 보내는 것은 기다리고, 상대가 보낸 것은 바로 앞의 일부터 로그의 간격만큼 기다렸다가 보낸다.
    /// 번호는 엔진이 받은 값을 기억해 답에 넣으므로 로그의 옛 번호가 나가지 않는다.
    /// 실제 설비에 보내는 시험 방식으로는 바꾸지 않는다. 만든 시나리오에는 시험 방식을 적어 다른 방식에서 열리지 않게 한다.
    /// </remarks>
    public sealed class ReplayDraft
    {
        /// <summary>한 시나리오의 최대 단계 수. 넘으면 시간 범위를 좁히게 한다.</summary>
        internal const int MaximumSteps = 1000;

        public const string PartialMeans = "상대가 보낸 것이 빠져 로그와 다른 상황이 될 수 있음.";

        public const string OnlineUnknown = "사본을 만들 때 상위와 온라인이었는지 로그에서 찾지 못함. 온라인이 아니면 시험 대상이 보고를 보내지 않음.";

        private static readonly JsonSerializerOptions Written = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        /// <summary>테스터가 시나리오와 상관없이 늘 답하는 메시지.</summary>
        private static readonly HashSet<string> Answered = new HashSet<string> { "S1F1", "S1F2", "S1F13", "S1F14" };

        /// <summary>온라인 요청의 답에서 수락했는지를 적은 값의 이름.</summary>
        private const string Acceptance = "ONLACK";

        private readonly Profile _profile;
        private readonly TestMode _mode;
        private readonly ReplayOptions _options;
        private readonly JsonObject _messages;
        private readonly JsonArray _steps = new();
        private readonly OrderedDictionary<(string Text, bool Blocks), int> _notes = new();
        private readonly Dictionary<TraceEvent, int> _places = new();
        private readonly CompareRules _rules;

        private ReplayDraft(Profile profile, TestMode mode, ReplayOptions options)
        {
            (_profile, _mode, _options, _rules) = (profile, mode, options, CompareRules.Of(profile));
            Root = JsonNode.Parse(profile.Written, null, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip })!.AsObject();
            _messages = Root["messages"]!.AsObject();
        }

        private JsonObject Root { get; }

        internal static bool IsAlwaysAnswered(TraceEvent one) => Answered.Contains(one.Name);

        /// <summary>원래 프로필에 시나리오를 더한 프로필. 만들지 못했으면 null.</summary>
        public string? Json { get; private set; }

        /// <summary>만들지 못한 까닭.</summary>
        public string? Problem { get; private set; }

        public IReadOnlyList<ReplayNote> Notes { get; private set; } = Array.Empty<ReplayNote>();

        /// <summary>상대가 보낸 것 가운데 재생하지 못하는 것이 있는지.</summary>
        public bool IsPartial => Notes.Any(note => note.Blocks);

        public int Steps => _steps.Count;

        /// <summary>사람이 시험 대상을 조작해야 하는 횟수.</summary>
        public int Works { get; private set; }

        public static ReplayDraft Of(Trace trace, Profile profile, TestMode mode, ReplayOptions options)
        {
            var draft = new ReplayDraft(profile, mode, options);
            draft.Problem = draft.Build(trace);
            draft.Notes = draft._notes.Select(note => new ReplayNote(note.Value > 1 ? $"{note.Key.Text} {note.Value:N0}건." : $"{note.Key.Text}.", note.Key.Blocks)).ToArray();
            return draft;
        }

        private string? Build(Trace trace)
        {
            if (_mode.Caution is not null) return $"{_mode.Name}은 실제 설비에 보내는 시험 방식이라 로그를 재생하지 않음.";
            if (_profile.Scenarios.Any(scenario => scenario.Id == _options.Id)) return $"프로필에 시나리오 {_options.Id}가 이미 있음. 다른 번호를 적어야 함.";
            if (trace.Unread.Count > 0) return $"읽지 못한 줄이 있어 재생할 수 없음. {trace.Unread[0]}{(trace.Unread.Count > 1 ? $" 그 밖에 {trace.Unread.Count - 1:N0}건." : string.Empty)}";

            TraceEvent[] events = trace.Events.Where(Plays).ToArray();
            TraceEvent[] online = events.Length > 0 && _options.Online is TraceEvent asked && events.FirstOrDefault(one => !one.IsSignal)?.Name != asked.Name ? new[] { asked, asked.Reply! }.Where(Plays).ToArray() : Array.Empty<TraceEvent>();
            if (events.Length == 0) return "재생할 메시지와 신호 없음. 파일과 시간 범위 확인.";
            if (events.Length > MaximumSteps) return $"메시지와 신호가 {events.Length:N0}건이라 한 번에 재생하기에 너무 많음({MaximumSteps:N0}건까지). 시간 범위를 좁혀야 함.";

            foreach (ProfileLink link in _profile.Links.Where(link => ScenarioPlan.InUse(link, _mode))) Open(link);
            Levels(events);
            double time = 0;
            foreach (TraceEvent one in online)
            {
                Step(one, time);
                // 이미 온라인일 때 물은 것이어도 다시 켠 뒤에는 새로 수락한다.
                if (one.IsReply && _steps[^1]!["items"] is JsonArray items && items.OfType<JsonArray>().FirstOrDefault(item => item[0]!.GetValue<string>() == Acceptance) is JsonArray accepted)
                    foreach (string other in new[] { "0", "1" }.Where(other => accepted[1]!.GetValue<string>() != other)) accepted.Add(other);
                time += _options.ShortIdle.TotalSeconds / online.Length;
            }

            if (online.Length > 0) Note("시험 대상을 다시 켜므로 고른 시점보다 앞의 온라인 요청을 맨 먼저 보냄");
            DateTimeOffset last = events[0].At;
            foreach (TraceEvent one in events)
            {
                TimeSpan idle = one.At - last;
                if (idle > _options.LongestIdle)
                {
                    Note($"{TraceText.Seconds(_options.LongestIdle.Value)}보다 길게 쉰 곳을 {TraceText.Seconds(_options.ShortIdle)}로 줄임");
                    idle = _options.ShortIdle;
                }

                time = Math.Round(time + idle.TotalSeconds, 3);
                last = one.At;
                if (WorkOf(one) is string work) Add(new JsonObject { ["at"] = _mode.Target[0], ["label"] = "작업자 조작", ["check"] = Each("none"), ["do"] = Each(work), ["text"] = "통신 로그에는 화면 조작이 남지 않습니다. 사람이 합니다." }, time);
                Step(one, time);
            }

            Scenario();
            string json = Root.ToJsonString(Written);
            ProfileReadResult read = ProfileFile.Read(json);
            if (read.Profile is null) return $"로그의 내용으로 프로필을 만들지 못함. {string.Join(" ", read.Problems.Take(3))}";
            Json = json;
            return null;
        }

        // ---- 무엇을 재생할지

        private bool Plays(TraceEvent one)
        {
            string name = one.IsSignal ? one.Name : (one.Request ?? one).Name;
            if (IsAlwaysAnswered(one))
            {
                Note("S1F1과 S1F13은 테스터가 늘 스스로 답해 단계에서 뺌");
                return false;
            }

            if (_rules.Periodic.Contains(name))
            {
                Note($"주기 메시지 {name}{Particle(name)} 단계에서 뺌", !one.FromTarget);
                return false;
            }

            if (one.Problem is not null) return Drop(one, $"본문을 다 알 수 없음({one.Problem})");
            if (one.IsReply && one.Request is null) return Drop(one, "요청이 로그에 없는 답");
            if (one.IsSignal) return _profile.Signals.ContainsKey(one.Name) || Drop(one, "프로필에 없는 신호");
            if (one.Name.StartsWith("S9F", StringComparison.Ordinal)) return Drop(one, "통신 드라이버가 스스로 보내는 오류");
            if (one.Known) return true;
            if (one.Link != _profile.Links.FirstOrDefault(link => link.Kind == "hsms")?.Id) return Drop(one, "프로필에 없는 메시지");
            return Learn(one) || Drop(one, "프로필에 적힌 것과 다른 본문");
        }

        private bool Drop(TraceEvent one, string why)
        {
            Note($"{one.SenderName}의 {one.Title} 재생 못 함. {why}", !one.FromTarget);
            return false;
        }

        private void Note(string text, bool blocks = false) => _notes[(text, blocks)] = _notes.TryGetValue((text, blocks), out int count) ? count + 1 : 1;

        private static string Particle(string name) => Korean.Josa(name, "은", "는")[name.Length..];

        /// <summary>프로필이 모르는 SECS 메시지의 구조를 로그의 본문에서 만든다. 값의 이름은 자리로 붙인다.</summary>
        private bool Learn(TraceEvent one)
        {
            string body = one.Raw.IndexOf('<') is >= 0 and int at ? one.Raw[at..] : string.Empty;
            SecsItem? root = body.Length == 0 ? null : SecsItem.Read(body, out _);
            JsonNode? shape = root is null ? null : ShapeOf(root, string.Empty);
            if (body.Length > 0 && shape is null) return false;
            if (_messages.TryGetPropertyValue(one.Name, out JsonNode? known)) return JsonNode.DeepEquals(known?["body"], shape);
            var message = new JsonObject { ["kind"] = "secs", ["title"] = one.Title == one.Name ? one.Name : one.Title[..one.Title.LastIndexOf('(')] };
            if (shape is not null) message["body"] = shape;
            _messages[one.Name] = message;
            Note($"프로필에 없던 {one.Name}{Particle(one.Name)} 로그의 본문으로 구조를 만듦. 모든 값이 로그와 같아야 OK");
            return true;
        }

        private static JsonNode? ShapeOf(SecsItem item, string place)
        {
            if (item.Tag == "L")
            {
                var list = new JsonArray();
                for (int at = 0; at < item.Items.Count; at++)
                {
                    if (ShapeOf(item.Items[at], place.Length == 0 ? $"{at + 1}" : $"{place}.{at + 1}") is not JsonNode part) return null;
                    list.Add(part);
                }

                return list;
            }

            // 한 항목에 값이 여럿이거나 비어 있으면 프로필에 적을 수 없다.
            if (item.Tag is "J" || (item.Tag != "A" && (item.Value.Length == 0 || item.Value.Contains(' ')))) return null;
            return $"{SecsValues.NameAt(item, place)}:{item.Tag switch { "BOOL" or "TF" => "BOOLEAN", _ => item.Tag }}";
        }

        // ---- 단계

        /// <summary>시험 대상의 연결이 하나라도 테스터 말고 다른 곳에 있으면 시작하지 못하게, 모든 연결을 먼저 확인한다.</summary>
        private void Open(ProfileLink link)
        {
            bool dialed = _mode.Target.Contains(link.Client);
            Add(new JsonObject
            {
                ["from"] = link.Client, ["to"] = link.Server, ["label"] = $"{link.Name} 연결", ["see"] = new JsonObject { ["open"] = link.Id },
                ["text"] = "시험 대상의 연결을 모두 테스터가 잡은 뒤에 재생합니다. 실제 설비에 붙어 있으면 여기서 멈춥니다.",
                ["expect"] = dialed ? "시험 대상이 테스터에 접속함" : "테스터가 시험 대상에 접속함",
            }, 0);
        }

        /// <summary>신호는 바뀐 것만 로그에 남는다. 처음 바뀐 것의 반대가 시작할 때의 상태다.</summary>
        private void Levels(TraceEvent[] events)
        {
            JsonArray on = new(), off = new();
            foreach (IGrouping<string, TraceEvent> signal in events.Where(one => one.IsSignal).GroupBy(one => one.Name))
                (signal.First().Values[0].Value == "ON" ? off : on).Add(signal.Key);
            if (on.Count + off.Count == 0) return;
            var see = new JsonObject();
            if (on.Count > 0) see["on"] = on;
            if (off.Count > 0) see["off"] = off;
            // 신호를 상대가 모두 켜고 끄면 테스터가 맞추고, 시험 대상이 켜고 끄는 것이 있으면 그 상태인지 본다.
            bool own = events.Where(one => one.IsSignal).All(one => !one.FromTarget);
            Add(new JsonObject { ["at"] = _mode.Target[0], ["label"] = "신호를 시작 상태로 맞춤", ["see"] = see, ["check"] = Each(own ? "self" : "auto"), ["text"] = "로그가 시작할 때의 신호로 맞춥니다." }, 0);
        }

        private void Step(TraceEvent one, double time)
        {
            ProfileLink link = _profile.Links.First(item => item.Id == one.Link);
            string receiver = one.IsSignal ? link.Server == one.Sender ? _profile.Participants.Select(item => item.Id).FirstOrDefault(id => id != one.Sender && SignalSides.Contains(id)) ?? link.Client : link.Server
                : one.Sender == link.Client ? link.Server : link.Client;
            var step = new JsonObject { ["from"] = one.Sender, ["to"] = receiver };
            if (one.IsSignal)
            {
                step["sig"] = one.Name;
                step["on"] = one.Values[0].Value == "ON";
                step["text"] = $"{one.Name} 신호를 {(one.Values[0].Value == "ON" ? "켭니다" : "끕니다")}.";
            }
            else
            {
                step["msg"] = one.Name;
                if (one.IsReply) step["reply"] = true;
                Content(one, step);
                step["text"] = $"{one.SenderName} · {one.Title}";
            }

            if (one.FromTarget)
            {
                step["expect"] = "로그와 같은 내용";
                // 다른 연결의 일은 로그를 남기는 때와 통신 스레드에 따라 앞뒤가 바뀔 수 있다. 순서는 끝난 뒤에 로그 비교가 본다.
                if (_steps.Count > 0 && _before is TraceEvent before && before.Link != one.Link) step["early"] = true;
                if (LimitOf(one) is string limit)
                {
                    step["limit"] = Each(limit);
                    if (one.Request is TraceEvent asked && _places.TryGetValue(asked, out int since) && since != _steps.Count - 1) step["since"] = since;
                }
            }

            step["src"] = "로그";
            step["srcNote"] = $"{Path.GetFileName(one.Path)} {one.Line}번째 줄";
            _places[one] = _steps.Count;
            _before = one;
            Add(step, time);
        }

        private TraceEvent? _before;

        private HashSet<string>? _signalSides;

        /// <summary>프로필에서 신호를 주고받는 참여자.</summary>
        private HashSet<string> SignalSides => _signalSides ??= new HashSet<string>(_profile.Scenarios.SelectMany(scenario => scenario.Steps).Where(step => step.Signal is not null).SelectMany(step => new[] { step.From!, step.To! }));

        private void Content(TraceEvent one, JsonObject step)
        {
            if (_messages[one.Name]!["kind"]!.GetValue<string>() == "frame")
            {
                // 원문은 "REQ RGET 본문"이다.
                string[] parts = one.Raw.Split(' ', 3);
                string type = one.ValueOf("종류")!, reason = one.ValueOf("사유")!;
                var frame = new JsonObject { ["dir"] = parts[0], ["result"] = one.Result, ["body"] = parts[2] };
                if (type != "CTL") frame["type"] = type;
                if (reason != "0000") frame["reason"] = reason;
                step["frame"] = frame;
                return;
            }

            step["items"] = new JsonArray(one.Values.Where(value => value.Name != SecsValues.Shape).Select(value => new JsonArray(value.Name, value.Value)).Cast<JsonNode?>().ToArray());
            // 제품이 보낼 때마다 새로 붙이는 일련번호는 로그와 같을 수 없다.
            foreach (string serial in one.Values.Select(value => value.Name).Where(_rules.Ignored.Contains))
            {
                JsonObject message = _messages[one.Name]!.AsObject();
                if (message["vary"] is not JsonArray vary) message["vary"] = vary = new JsonArray();
                if (!vary.Any(name => name!.GetValue<string>() == serial)) vary.Add(serial);
            }
        }

        /// <summary>프로필에서 같은 메시지를 기다릴 때 쓰는 제한 시간.</summary>
        private string? LimitOf(TraceEvent one) => one.IsReply
            ? _profile.ScenariosOf(_mode).SelectMany(scenario => scenario.Steps).Where(step => step.Message == one.Name && step.Reply && _mode.Target.Contains(step.From)).Select(step => step.Limit?.For(_mode)).FirstOrDefault(limit => limit is not null)
            : null;

        /// <summary>이 메시지가 나오게 하려고 사람이 할 일. 프로필의 시나리오에서 같은 메시지 앞에 적은 일을 빌린다.</summary>
        private string? WorkOf(TraceEvent one)
        {
            if (!one.FromTarget || one.IsReply || one.IsSignal) return null;
            foreach (Scenario scenario in _profile.ScenariosOf(_mode))
            {
                var plan = new ScenarioPlan(_profile, _mode, scenario);
                for (int at = 0; at < plan.Visible.Count; at++)
                {
                    Step step = scenario.Steps[plan.Visible[at]];
                    if (step.Message != one.Name || step.Reply || !_mode.Target.Contains(step.From)) continue;
                    string? work = step.Do?.For(_mode) ?? (at > 0 && scenario.Steps[plan.Visible[at - 1]] is { At: not null } before ? before.Do?.For(_mode) : null);
                    if (work is null) continue;
                    Works++;
                    return Fitted(work, step, one) ?? $"시험 대상에서 {one.Title} 실행. {ValuesOf(one)}";
                }
            }

            return null;
        }

        /// <summary>프로필의 예시 값을 로그의 값으로 바꾼다. 다른 값이 글에 드러나지 않으면 틀린 일을 시킬 수 있어 쓰지 않는다.</summary>
        private string? Fitted(string work, Step step, TraceEvent one)
        {
            MessageDefinition definition = _profile.Messages[one.Name];
            bool told = false;
            foreach (Example example in step.Examples(definition))
            {
                if (one.ValueOf(example.Name) is not string actual || _rules.Numbers.Contains(example.Name) || _rules.Ignored.Contains(example.Name)) continue;
                if (example.Values.Contains(actual)) continue;
                if (example.Value.Length < 3 || !work.Contains(example.Value, StringComparison.Ordinal)) return null;
                work = work.Replace(example.Value, actual, StringComparison.Ordinal);
                told = true;
            }

            return told || step.Frame is not null ? $"{work} {ValuesOf(one)}" : work;
        }

        internal static string ValuesOf(TraceEvent one) => $"({string.Join(", ", one.Values.Where(value => value.Name is not ("종류" or "사유" or SecsValues.Shape or "명령 번호") && !string.IsNullOrWhiteSpace(value.Value)).Select(value => $"{value.Name} {value.Value.Trim()}"))})";

        private JsonObject Each(string text) => new() { [_mode.Id] = text };

        private void Add(JsonObject step, double time)
        {
            var ordered = new JsonObject { ["t"] = time };
            foreach ((string name, JsonNode? value) in step.ToArray())
            {
                step.Remove(name);
                ordered[name] = value;
            }

            _steps.Add(ordered);
        }

        private static string Moment(DateTimeOffset at) => at.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);

        private void Scenario()
        {
            var scenario = new JsonObject
            {
                ["id"] = _options.Id, ["name"] = _options.Name, ["group"] = "로그 재생", ["replay"] = true, ["modes"] = new JsonArray(_mode.Id),
                ["goal"] = "로그에 남은 일을 같은 순서로 다시 합니다.",
                ["prep"] = Each(_options.StateFile is string state
                    ? $"시험 대상을 이 상태 파일로 시작하세요: {state} Indexer는 --state-db 뒤에 적습니다. 글라스 위치와 남은 작업이 로그의 그 시점과 같아집니다."
                    : "글라스 위치와 남은 작업을 로그가 시작할 때와 같게 맞추세요. 통신 로그에는 시작할 때의 상태가 남지 않습니다."),
            };
            if (_options.Since is DateTimeOffset since) scenario["logSince"] = Moment(since);
            if (_options.Until is DateTimeOffset until) scenario["logUntil"] = Moment(until);
            string[] signals = _steps.Select(step => step!["sig"]?.GetValue<string>()).OfType<string>().Distinct().ToArray();
            if (signals.Length > 0) scenario["wave"] = new JsonArray(signals.Select(signal => JsonValue.Create(signal)).Cast<JsonNode?>().ToArray());
            scenario["steps"] = _steps;
            Root["scenarios"]!.AsArray().Add(scenario);
        }
    }
}
