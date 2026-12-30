using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>제품이 남긴 통신 로그를 읽어 메시지와 신호로 푼다.</summary>
    /// <remarks>
    /// 전문과 신호는 Indexer가 남기는 <c>wire-trace.jsonl</c>에서, SECS는 nexalog가 아는 모든 형식에서 읽는다. 테스터가 시험하면서 남긴 기록도 읽는다.
    /// 읽지 못한 줄은 넘기지 않고 <see cref="Trace.Unread"/>에 남긴다. 조용히 빼면 빠진 메시지가 없다고 잘못 판정한다.
    /// </remarks>
    /// <param name="zone">시차가 적히지 않은 시각을 읽을 때의 지역.</param>
    public sealed partial class TraceReader
    {
        private readonly Profile _profile;
        private readonly TestMode _mode;
        private readonly TimeZoneInfo _zone;

        public TraceReader(Profile profile, TestMode mode, TimeZoneInfo zone)
        {
            _profile = profile;
            _mode = mode;
            _zone = zone;
        }

        /// <summary>한 번에 읽을 최대 건수. 넘으면 시간 범위를 좁히게 한다.</summary>
        internal const int MaximumEvents = 200_000;

        private const int MaximumUnread = 20;

        /// <summary>SECS 로그를 시험 대상이 남겼는지. 테스터나 상대가 남긴 로그면 false.</summary>
        public bool LoggedByTarget { get; init; } = true;

        /// <summary>이 시각부터.</summary>
        public DateTimeOffset? Since { get; init; }

        /// <summary>이 시각 전까지.</summary>
        public DateTimeOffset? Until { get; init; }

        /// <param name="places">파일이나 폴더.</param>
        public Trace Read(IEnumerable<string> places)
        {
            // Windows에서 /로 적은 경로에 \가 이어 붙으면 보고서에 둘이 섞인다.
            LogFiles files = LogFiles.Find(places.Select(place => place.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar)));
            var unread = new Unread();
            foreach (string problem in files.Problems) unread.Add(problem);
            var events = new List<TraceEvent>();
            var used = new List<string>();
            var others = new List<string>();
            string[] records = files.Files.Select(file => file.Path).Where(IsRecord).ToArray();
            // 결과 폴더를 통째로 주면 연결 기록처럼 같은 일을 줄여 적은 파일도 같이 들어온다. 두 번 세지 않는다.
            HashSet<string?> own = new HashSet<string?>(records.Select(Path.GetDirectoryName));
            foreach (string record in records)
            {
                used.Add(record);
                ReadRecord(record, events, unread);
            }

            foreach (LogFile file in files.Files.Where(file => !own.Contains(Path.GetDirectoryName(file.Path))))
            {
                if (!IsWireTrace(file.Path))
                {
                    others.Add(file.Path);
                    continue;
                }

                used.Add(file.Path);
                ReadWire(file.Path, events, unread);
            }

            PairFrames(events);
            if (others.Count > 0) ReadSecs(others, events, used, unread);

            events.RemoveAll(one => !IsKept(one));
            if (events.Count > MaximumEvents) throw new LogException($"메시지와 신호가 {MaximumEvents:N0}건을 넘음. 시간 범위를 좁혀서 다시 실행.");
            // 같은 시각이면 파일에 적힌 순서를 지킨다.
            return new Trace(events.OrderBy(one => one.At).ToArray(), used, unread.Lines) { FromTester = records.Length > 0, Links = _profile.Links.Where(link => link.Kind is not null && IsOfTarget(link)).ToArray() };
        }

        /// <summary>요청이 범위에 들면 그 답도 남긴다. 범위의 끝에서 답이 없는 것처럼 보이지 않게 한다.</summary>
        private bool IsKept(TraceEvent one)
        {
            DateTimeOffset at = (one.Request ?? one).At;
            return !(at < Since) && !(at >= Until);
        }

        /// <summary>이름이 아니라 내용으로 가린다. 옮기면서 이름을 바꾼 파일도 읽는다.</summary>
        private static bool IsWireTrace(string path)
        {
            try
            {
                using var reader = new StreamReader(OpenShared(path));
                for (int line = 0; line < 20 && reader.ReadLine() is string text; line++)
                    if (text.StartsWith('{') && (text.Contains("\"kind\":\"eqp\"", StringComparison.Ordinal) || text.Contains("\"kind\":\"pio\"", StringComparison.Ordinal))) return true;
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                // 읽지 못하는 파일은 아래에서 다시 열 때 까닭과 함께 남는다.
            }

            return false;
        }

        /// <summary>제품이 아직 쓰고 있는 파일도 연다.</summary>
        private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

        private void ReadWire(string path, List<TraceEvent> events, Unread unread)
        {
            try
            {
                using var reader = new StreamReader(OpenShared(path));
                for (long line = 1; reader.ReadLine() is string text; line++)
                {
                    if (text.Length == 0) continue;
                    try
                    {
                        using JsonDocument document = JsonDocument.Parse(text);
                        events.Add(document.RootElement.GetProperty("kind").GetString() switch
                        {
                            "eqp" => FrameOf(document.RootElement, path, line),
                            "pio" => SignalOf(document.RootElement, path, line),
                            string kind => throw new FormatException($"모르는 종류 {kind}"),
                            null => throw new FormatException("종류 없음"),
                        });
                    }
                    catch (Exception wrong) when (wrong is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
                    {
                        unread.Add($"{path}:{line}: {(wrong is JsonException ? "줄이 중간에 끊겼거나 JSON이 아님" : wrong is KeyNotFoundException or InvalidOperationException ? "필요한 항목 없음" : wrong.Message)}");
                    }
                }
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                unread.Add($"{path}: 읽기 실패. {wrong.Message}");
            }
        }

        private TraceEvent FrameOf(JsonElement line, string path, long number)
        {
            bool toEquipment = line.GetProperty("direction").GetString() switch
            {
                "ToEquipment" => true,
                "FromEquipment" => false,
                string way => throw new FormatException($"모르는 방향 {way}"),
                null => throw new FormatException("방향 없음"),
            };
            return FrameOf(line, LinkOf("tcp"), toEquipment, path, number);
        }

        private TraceEvent FrameOf(JsonElement line, ProfileLink? link, bool toEquipment, string path, long number)
        {
            byte[] bytes = Convert.FromHexString(line.GetProperty("hex").GetString()!);
            Frame frame = Frame.Read(bytes);
            MessageDefinition? definition = _profile.Messages.GetValueOrDefault(frame.Name);
            if (definition?.Kind != "frame") definition = null;
            string[] cells = frame.Body.Split('|');
            int written = bytes[0] | bytes[1] << 8;
            return new TraceEvent
            {
                At = TimeOf(line),
                Link = link?.Id ?? "tcp",
                Sender = SenderOf(link, toEquipment),
                SenderName = NameOf(SenderOf(link, toEquipment)),
                FromTarget = IsTarget(link, toEquipment),
                Name = frame.Name,
                Title = TitleOf(frame.Name, definition) + (frame.IsRequest ? string.Empty : " 답"),
                IsReply = !frame.IsRequest,
                Serial = cells[0],
                ToServer = toEquipment,
                Result = frame.Result,
                Known = definition is not null,
                Values =
                (frame.IsRequest ? Array.Empty<TraceValue>() : new[] { new TraceValue("결과", MessageContent.ResultOf(frame)) }).Concat(new TraceValue[] { new("종류", frame.Type), new("사유", frame.Reason) }).Concat(cells.Select((value, column) => new TraceValue(definition?.FieldOf(frame.IsRequest, column) ?? $"항목 {column + 1}", value))).ToArray(),
                Problem = written == bytes.Length ? null : $"머리에 적힌 길이 {written}바이트와 실제 {bytes.Length}바이트가 다름",
                Path = path,
                Line = number,
                Raw = $"{frame.Direction} {frame.Name} {frame.Body}",
            };
        }

        private TraceEvent SignalOf(JsonElement line, string path, long number)
        {
            string signal = line.GetProperty("signal").GetString()!, owner = line.GetProperty("owner").GetString()!;
            bool equipment = owner switch { "Equipment" => true, "Indexer" => false, _ => throw new FormatException($"모르는 쪽 {owner}") };
            ProfileLink? link = LinkOf("mc3e");
            // 제품 쪽 신호를 제품이 아니라 다른 장치가 켜는 프로필도 있다. 신호 단계에 적힌 참여자로 가린다.
            string sender = equipment ? SenderOf(link, false) : _profile.Scenarios.SelectMany(scenario => scenario.Steps).Where(step => step.Signal is not null && step.From != link?.Server).Select(step => step.From).FirstOrDefault() ?? SenderOf(link, true);
            return SignalOf(line, line.GetProperty("level"), link, sender, signal, path, number);
        }

        private TraceEvent SignalOf(JsonElement line, JsonElement level, ProfileLink? link, string sender, string signal, string path, long number)
        {
            string state = level.ValueKind switch { JsonValueKind.True => "ON", JsonValueKind.False => "OFF", _ => "모름" };
            return new TraceEvent
            {
                At = TimeOf(line),
                Link = link?.Id ?? "mc3e",
                Sender = sender,
                SenderName = NameOf(sender),
                FromTarget = _mode.Target.Contains(sender),
                Name = signal,
                Title = signal,
                IsSignal = true,
                Values = new TraceValue[] { new("상태", state) },
                Problem = state == "모름" ? "신호를 읽지 못함" : null,
                Path = path,
                Line = number,
                Raw = $"{signal} {state}",
            };
        }

        private static DateTimeOffset TimeOf(JsonElement line) =>
            DateTimeOffset.TryParse(line.GetProperty("at").GetString(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at : throw new FormatException("시각을 읽을 수 없음");

        /// <summary>답은 같은 명령 번호로 가장 최근에 보낸, 아직 답이 없는 요청에 잇는다.</summary>
        private static void PairFrames(List<TraceEvent> events)
        {
            var open = new Dictionary<(string Name, string? Serial, bool Asked), TraceEvent>();
            foreach (TraceEvent one in events.Where(one => !one.IsSignal && one.Request is null && one.Reply is null && one.Serial is not null).OrderBy(one => one.At))
            {
                if (!one.IsReply)
                {
                    open[(one.Name, one.Serial, one.ToServer)] = one;
                }
                else if (open.Remove((one.Name, one.Serial, !one.ToServer), out TraceEvent? request))
                {
                    (one.Request, request.Reply) = (request, one);
                }
            }
        }

        private void ReadSecs(List<string> paths, List<TraceEvent> events, List<string> used, Unread unread)
        {
            var problems = new List<string>();
            _formats ??= LogFormat.Load(Path.Combine(AppContext.BaseDirectory, "formats"), problems);
            var reader = new LogReader(_formats, _zone);
            SecsAnalysis analysis = SecsAnalysis.Run(reader.Read(paths), (_, _) => true, TimeSpan.FromSeconds(5));
            foreach (string problem in problems.Concat(reader.Problems)) unread.Add(problem);
            var made = new Dictionary<SecsMessage, TraceEvent>();
            ProfileLink? link = LinkOf("hsms");
            bool targetIsClient = link is not null && _mode.Target.Contains(link.Client);
            foreach (SecsMessage message in analysis.Messages)
            {
                if (message.Time is not DateTimeOffset at)
                {
                    unread.Add($"{message.Path}:{message.Line}: {message.Code} 시각 없음");
                    continue;
                }

                if (message.Way == SecsWay.Unknown)
                {
                    unread.Add($"{message.Path}:{message.Line}: {message.Code} 방향 없음");
                    continue;
                }

                MessageDefinition? definition = _profile.Messages.GetValueOrDefault(message.Code);
                if (definition?.Kind != "secs") definition = null;
                (List<TraceValue> values, bool known) = SecsValues.Of(message.Body, definition?.Body);
                bool fromTarget = message.Way == SecsWay.Sent == LoggedByTarget;
                string sender = SenderOf(link, fromTarget == targetIsClient);
                made[message] = new TraceEvent
                {
                    At = at,
                    Link = link?.Id ?? "hsms",
                    Sender = sender,
                    SenderName = NameOf(sender),
                    FromTarget = fromTarget,
                    Name = message.Code,
                    Title = definition is not null ? TitleOf(message.Code, definition) : message.Name.Length > 0 ? $"{message.Name}({message.Code})" : message.Code,
                    IsReply = !message.IsRequest,
                    Known = known && (definition is not null || values.Count == 0),
                    Values = values,
                    Problem = message.Problem,
                    Path = message.Path,
                    Line = message.Line,
                    Raw = $"{message.CodeText}{(message.Body.Length > 0 ? " " + message.Body : string.Empty)}",
                };
            }

            foreach ((SecsMessage message, TraceEvent one) in made)
            {
                events.Add(one);
                if (one.IsReply && message.Partner is SecsMessage partner && made.TryGetValue(partner, out TraceEvent? request)) (one.Request, request.Reply) = (request, one);
            }

            used.AddRange(paths.Where(path => made.Keys.Any(message => message.Path == path)));
        }

        private static string TitleOf(string name, MessageDefinition? definition) => definition is null ? name : $"{definition.Title}({name})";

        /// <summary>시험 대상이 쓰는 연결 가운데 이 통신을 쓰는 것.</summary>
        private ProfileLink? LinkOf(string kind) =>
            _profile.Links.FirstOrDefault(link => link.Kind == kind && IsOfTarget(link));

        private bool IsOfTarget(ProfileLink link) => _mode.Target.Contains(link.Client) || _mode.Target.Contains(link.Server);

        /// <summary>보낸 참여자. 프로필에 없는 연결이면 접속한 쪽과 기다린 쪽으로 부른다.</summary>
        private static string SenderOf(ProfileLink? link, bool client) => link is null ? client ? "접속한 쪽" : "기다린 쪽" : client ? link.Client : link.Server;

        private bool IsTarget(ProfileLink? link, bool client) => _mode.Target.Contains(SenderOf(link, client));

        private string NameOf(string participant) => _profile.NameOf(participant);

        private IReadOnlyList<LogFormat>? _formats;

        /// <summary>못 읽은 것이 많으면 앞의 것만 적고 나머지는 건수로 적는다.</summary>
        private sealed class Unread
        {
            private readonly List<string> _lines = new();
            private int _more;

            public void Add(string line)
            {
                if (_lines.Count < MaximumUnread) _lines.Add(line);
                else _more++;
            }

            public IReadOnlyList<string> Lines => _more == 0 ? _lines : _lines.Concat(new[] { $"그 밖에 {_more:N0}건" }).ToList();
        }
    }
}
