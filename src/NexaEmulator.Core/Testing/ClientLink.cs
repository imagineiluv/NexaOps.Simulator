using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NexaEmulator.Runtime;
using NexaEmulator.Workflows;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.Serialization;

namespace NexaEmulator.Testing
{
    /// <summary>
    /// 기대 시험에서 보는 연결 상태. 조건에 태그 대신 <c>$clients</c>(붙어 있는 클라이언트 수)와 <c>$listening</c>(접속을 받으면 1, 아니면 0)을 적는다.
    /// 워크플로우의 실행 변수와 같은 꼴이지만 기대 시험에는 실행 변수가 없어 겹치지 않는다.
    /// </summary>
    internal static class LinkState
    {
        public const string Clients = "clients";
        public const string Listening = "listening";

        public static IReadOnlyDictionary<string, string> Of(PlcDevice device) => new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [Clients] = device.ConnectedClientCount.ToString(CultureInfo.InvariantCulture),
            [Listening] = device.IsListening ? "1" : "0",
        };

        /// <summary>조건에 적은 <c>$이름</c> 가운데 연결 상태가 아닌 것.</summary>
        public static IEnumerable<string> Check(string where, string? conditions)
        {
            if (string.IsNullOrWhiteSpace(conditions)) yield break;
            foreach (var condition in ConditionList.Parse(conditions).Where(c => ValueTemplate.IsVariable(c.Tag)))
            {
                var name = condition.Tag.Substring(1);
                if (string.Equals(name, Clients, StringComparison.OrdinalIgnoreCase) || string.Equals(name, Listening, StringComparison.OrdinalIgnoreCase)) continue;
                yield return where + ": $" + name + " 없음. 기대 시험에서 쓸 수 있는 이름: $" + Clients + "(붙은 클라이언트 수), $" + Listening + "(접속을 받으면 1).";
            }
        }
    }

    /// <summary>client 단계의 link: 장치 쪽에서 연결을 다루는 일.</summary>
    internal static class LinkActions
    {
        public const string Disconnect = "disconnect";
        public const string Suspend = "suspend";
        public const string Resume = "resume";

        /// <summary>틀리면 <see cref="FormatException"/>.</summary>
        public static string Normalize(string text)
        {
            var name = text.Trim().ToLowerInvariant();
            if (name == Disconnect || name == Suspend || name == Resume) return name;
            throw new FormatException("알 수 없는 link '" + text.Trim() + "'(disconnect 연결 끊기, suspend 끊고 새 접속 막기, resume 다시 받기).");
        }

        public static string Describe(string action) => action == Disconnect ? "연결 끊기" : action == Suspend ? "연결 끊고 새 접속 막기" : "접속 다시 받기";
    }

    /// <summary>
    /// client 단계의 fault: <c>off</c>면 모두 끄고, 나눠 적으면 그 통신 이상을 넣는다. 이름은 원격 제어(<c>PUT …/faults</c>)와 같다.
    /// </summary>
    internal sealed class FaultText : IYamlTypeConverter
    {
        private const string Known = "scope, tag, commands, delayMs, response, endCode, count, probability, startAfterSeconds, durationSeconds, disconnectEverySeconds";

        /// <summary>형식으로는 고르지 않는다. <see cref="YamlConverterAttribute"/>를 붙인 속성에만 쓴다.</summary>
        public bool Accepts(Type type) => false;

        public object? ReadYaml(IParser parser, Type type, ObjectDeserializer rootDeserializer)
        {
            if (parser.TryConsume<Scalar>(out var word))
            {
                if (string.Equals(word.Value.Trim(), "off", StringComparison.OrdinalIgnoreCase)) return new CommFaults();
                throw Wrong(word, "fault에는 넣을 이상이나 off 필요. 예: fault: { response: noResponse, count: 1 }, 끄기: fault: off");
            }

            if (!parser.TryConsume<MappingStart>(out var start)) throw Wrong(parser.Current!, "fault는 { response: noResponse, count: 1 }처럼 입력 필요.");
            var faults = new CommFaults();
            while (!parser.TryConsume<MappingEnd>(out _))
            {
                var key = parser.Consume<Scalar>();
                if (!parser.TryConsume<Scalar>(out var value)) throw Wrong(key, "fault의 " + key.Value + "에는 값 하나만 입력 필요.");
                try
                {
                    Set(faults, key.Value.Trim(), value.Value.Trim());
                }
                catch (FormatException ex)
                {
                    throw Wrong(key, ex.Message);
                }
            }

            try
            {
                faults.Validate();
            }
            catch (ArgumentException ex)
            {
                throw Wrong(start, "fault: " + ex.Message);
            }

            if (!faults.IsActive) throw Wrong(start, "fault에 넣을 이상 없음. response, delayMs, disconnectEverySeconds 중 하나 필요(모두 끄려면 fault: off).");
            return faults;
        }

        public void WriteYaml(IEmitter emitter, object? value, Type type, ObjectSerializer serializer) => throw new NotSupportedException();

        private static void Set(CommFaults faults, string key, string value)
        {
            switch (key)
            {
                case "scope": faults.Scope = Name<FaultScope>(key, value, "all, reads, writes"); break;
                case "tag": faults.Tag = value; break;
                case "commands": faults.Commands = value; break;
                case "delayMs": faults.DelayMs = Number(key, value); break;
                case "response": faults.Response = Name<FaultResponse>(key, value, "normal, errorEndCode, noResponse, corrupt, partial"); break;
                case "endCode":
                    if (!CommFaults.TryParseEndCode(value, out var code)) throw new FormatException("fault의 endCode는 C059 같은 16진수 필요.");
                    faults.EndCode = code;
                    break;
                case "count": faults.Count = Number(key, value); break;
                case "probability": faults.Probability = Number(key, value); break;
                case "startAfterSeconds": faults.StartAfterSeconds = Number(key, value); break;
                case "durationSeconds": faults.DurationSeconds = Number(key, value); break;
                case "disconnectEverySeconds": faults.DisconnectEverySeconds = Number(key, value); break;
                default: throw new FormatException("fault에 모르는 키 '" + key + "' 있음. 쓸 수 있는 키: " + Known + ".");
            }
        }

        private static int Number(string key, string value) =>
            int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number) ? number : throw new FormatException("fault의 " + key + "는 정수 필요('" + value + "').");

        private static T Name<T>(string key, string value, string allowed) where T : struct =>
            value.Length > 0 && value.All(char.IsLetter) && Enum.TryParse<T>(value, true, out var result)
                ? result
                : throw new FormatException("fault의 " + key + " '" + value + "'는 없는 값. 쓸 수 있는 값: " + allowed + ".");

        private static YamlException Wrong(ParsingEvent at, string message) => new YamlException(at.Start, at.End, message, new InvalidDataException(message));
    }
}
