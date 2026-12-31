using System;
using System.Collections.Generic;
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
    /// <summary>테스터가 시험하면서 남긴 기록(<c>nexa-wire</c>)을 읽는다.</summary>
    public sealed partial class TraceReader
    {
        private const string RecordSchema = "nexa-wire/0.1";

        /// <summary>첫 줄로 가린다.</summary>
        private static bool IsRecord(string path)
        {
            try
            {
                using var reader = new StreamReader(OpenShared(path));
                var head = new char[200];
                return new string(head, 0, reader.ReadBlock(head, 0, head.Length)).Contains("\"schema\":\"nexa-wire/", StringComparison.Ordinal);
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                // 다른 파일로 다시 열 때 까닭과 함께 남는다.
                return false;
            }
        }

        private void ReadRecord(string path, List<TraceEvent> events, Unread unread)
        {
            var came = new List<TraceEvent>();
            try
            {
                using var reader = new StreamReader(OpenShared(path));
                for (long line = 1; reader.ReadLine() is string text; line++)
                {
                    if (text.Length == 0) continue;
                    try
                    {
                        using JsonDocument document = JsonDocument.Parse(text);
                        JsonElement root = document.RootElement;
                        switch (root.GetProperty("kind").GetString())
                        {
                            case "record":
                                if (root.GetProperty("schema").GetString() is not RecordSchema) throw new FormatException($"모르는 형식 {root.GetProperty("schema").GetString()}");
                                if (root.GetProperty("profile").GetString() is string id && id != _profile.Id) throw new FormatException($"다른 프로필 {id}의 기록");
                                if (root.GetProperty("mode").GetString() is string of && of != _mode.Id) throw new FormatException($"다른 시험 방식 {of}의 기록");
                                break;
                            case "begin":
                                // 그 앞에 테스터가 한 일은 시작 상태를 맞춘 것이다. 시험 대상이 먼저 한 일은 남긴다.
                                came.RemoveAll(one => !one.FromTarget);
                                break;
                            case "frame":
                                came.Add(FrameOf(root, LinkIn(root), root.GetProperty("sent").GetBoolean() != _mode.Target.Contains(LinkIn(root).Client), path, line));
                                break;
                            case "signal":
                                string signal = root.GetProperty("signal").GetString()!;
                                came.Add(SignalOf(root, root.GetProperty("on"), LinkIn(root), TurnerOf(signal, LinkIn(root)), signal, path, line));
                                break;
                            case "secs":
                                came.Add(SecsOf(root, LinkIn(root), path, line));
                                break;
                            case string kind:
                                throw new FormatException(kind == "json" ? "JSON 메시지는 아직 비교하지 못함" : $"모르는 종류 {kind}");
                            default:
                                throw new FormatException("종류 없음");
                        }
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

            PairSecs(came);
            events.AddRange(came);
        }

        private ProfileLink LinkIn(JsonElement line) => _profile.Links.FirstOrDefault(link => link.Id == line.GetProperty("link").GetString()) ?? throw new FormatException("프로필에 없는 연결");

        /// <summary>신호를 켜고 끄는 참여자. 신호의 값만 보고는 누가 바꿨는지 알 수 없어 프로필의 단계에서 찾는다.</summary>
        private string TurnerOf(string signal, ProfileLink link) =>
            _profile.Scenarios.SelectMany(scenario => scenario.Steps).Where(step => step.Signal == signal).Select(step => step.From).FirstOrDefault() ?? link.Server;

        private TraceEvent SecsOf(JsonElement line, ProfileLink link, string path, long number)
        {
            string code = line.GetProperty("code").GetString()!, body = line.GetProperty("body").GetString()!;
            bool fromTarget = !line.GetProperty("sent").GetBoolean();
            string sender = SenderOf(link, fromTarget == _mode.Target.Contains(link.Client));
            bool request = int.Parse(code[(code.IndexOf('F') + 1)..], System.Globalization.CultureInfo.InvariantCulture) % 2 == 1;
            MessageDefinition? definition = _profile.Messages.GetValueOrDefault(code);
            if (definition?.Kind != "secs") definition = null;
            (List<TraceValue> values, bool known) = SecsValues.Of(body, definition?.Body);
            return new TraceEvent
            {
                At = TimeOf(line), Link = link.Id, Sender = sender, SenderName = NameOf(sender), FromTarget = fromTarget,
                Name = code, Title = TitleOf(code, definition), IsReply = !request,
                // 답은 요청의 번호를 그대로 쓴다.
                Serial = line.GetProperty("number").GetRawText(), ToServer = sender == link.Client,
                Known = known && (definition is not null || values.Count == 0), Values = values,
                Problem = body.Length > 0 && values.Count == 0 ? "본문을 읽을 수 없음" : null,
                Path = path, Line = number, Raw = $"{code}{(line.GetProperty("wait").GetBoolean() ? " W" : string.Empty)}{(body.Length > 0 ? " " + body : string.Empty)}",
            };
        }

        private void PairSecs(List<TraceEvent> events)
        {
            string? hsms = LinkOf("hsms")?.Id;
            var open = new Dictionary<(string? Serial, bool Asked), TraceEvent>();
            // 테스터가 보낸 요청은 번호를 붙이기 전에 적혀 0으로 남는다. 답은 붙인 번호로 오므로 이름으로 먼저 보낸 것부터 잇는다.
            var unnumbered = new List<TraceEvent>();
            foreach (TraceEvent one in events.Where(one => !one.IsSignal && one.Link == hsms).OrderBy(one => one.At))
            {
                if (!one.IsReply)
                {
                    if (one.Serial == "0" && !one.FromTarget) unnumbered.Add(one);
                    else open[(one.Serial, one.ToServer)] = one;
                }
                else if (open.Remove((one.Serial, !one.ToServer), out TraceEvent? request))
                {
                    (one.Request, request.Reply) = (request, one);
                }
                else if (one.FromTarget && unnumbered.FindIndex(asked => AnswerOf(asked.Name) == one.Name) is >= 0 and int at)
                {
                    (one.Request, unnumbered[at].Reply) = (unnumbered[at], one);
                    unnumbered.RemoveAt(at);
                }
            }

            static string AnswerOf(string code) => $"{code[..(code.IndexOf('F') + 1)]}{int.Parse(code[(code.IndexOf('F') + 1)..], System.Globalization.CultureInfo.InvariantCulture) + 1}";
        }
    }
}
