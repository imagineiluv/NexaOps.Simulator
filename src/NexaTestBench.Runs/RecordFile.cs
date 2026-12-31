using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>시험 기록 파일. 시험할 때 쓴 프로필을 글자 그대로 같이 적어, 프로필을 고쳐도 지난 기록을 그때의 프로필로 읽는다.</summary>
    internal static class RecordFile
    {
        public const string Schema = "nexa-scenario-record/0.1";
        public const string BoundSchema = "nexa-scenario-record/0.2";

        private static readonly JsonSerializerOptions Options = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            Converters = { new JsonStringEnumConverter(), new ShortNumbers() },
        };

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        /// <summary>다른 파일에 먼저 쓴 뒤 바꿔 넣는다. 쓰는 도중에 꺼져도 앞의 기록은 남는다.</summary>
        public static void Write(RunSession session, string path)
        {
            var data = new SessionData(session.Profile.NativeMapBindings is null?Schema:BoundSchema, session.CreatedAt, session.Mode.Id, session.Equipment, session.Tester, session.Memo, session.Profile.Written,
                session.Runs.Select(run => new RunData(run.Plan.Scenario.Id, run.StartedAt, run.Links.ToList(), run.IsOver, run.Others.ToList(), run.LeftOn.ToList(),
                    run.Steps.Select(step => new StepData(step.Index, step.Result, step.Time, step.Used, step.Mark, step.Why, step.Note, step.Missed, step.Slow,
                        step.Checks.Count == 0 ? null : step.Checks.ToList(),
                        step.Content is { } content ? new ContentData(content.Rows.Select(Pair).ToList(), content.Raw.Select(Pair).ToList()) : null, step.Late ? true : null)).ToList(), run.Version)).ToList(), session.Imported ? true : null, session.Profile.NativeMapBindings?.Evidence());
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(data, Options), Utf8);
            try
            {
                Bcl.Replace(temporary, path);
            }
            catch (UnauthorizedAccessException) when (File.Exists(path))
            {
                // Windows는 다른 프로그램이 잡고 있는 파일도 권한 없음이라고 한다. 직접 열어 보면 진짜 사유가 나온다.
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                throw;
            }
        }

        /// <summary><see cref="RunBook.RecordIn"/>을 보라.</summary>
        public static string? Find(string path)
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path, Utf8));
                if (document.RootElement.ValueKind != JsonValueKind.Object || TextOf("schema") is not string schema) return null;
                if (schema.StartsWith("nexa-scenario-record/", StringComparison.Ordinal)) return path;
                // 결과에 적힌 이름은 같은 폴더에서만 찾는다.
                return schema == RunBook.ResultSchema && Path.GetFileName(TextOf("record")) is { Length: > 0 } name ? Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, name) : null;

                string? TextOf(string name) => document.RootElement.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
            }
            catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        /// <param name="same">글자까지 같은 프로필이 이미 열려 있으면 그것을 돌려준다.</param>
        public static (RunSession? Session, string? Problem) Read(string path, Func<string, Profile?> same)
        {
            SessionData? data;
            try
            {
                data = JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path, Utf8), Options);
            }
            catch (Exception error) when (error is JsonException or NotSupportedException or IOException or UnauthorizedAccessException)
            {
                return (null, $"파일을 읽을 수 없습니다. {FileTrouble.Of(error, "다시 열기", reading: true)}");
            }

            if (data is null || data.Schema is not (Schema or BoundSchema) || (data.Schema==BoundSchema)!=(data.NativeMapBinding is not null)) return (null, $"시험 기록 파일이 아니거나 형식({data?.Schema})이 다릅니다.");
            if (data.Profile is null || data.Mode is null || data.Runs is null || data.Runs.Any(run => run?.Scenario is null || run.Steps is null || run.Links is null || run.Steps.Any(IsBroken)))
                return (null, "빠진 항목이 있습니다.");
            Profile? profile = data.NativeMapBinding is null?same(data.Profile):null;
            if (profile is null)
            {
                ProfileReadResult result = data.NativeMapBinding is { } binding?ProfileFile.ReadHistoricalMap(data.Profile,binding):ProfileFile.Read(data.Profile);
                if (result.Profile is null) return (null, "시험할 때 쓴 프로필을 지금 테스터가 읽지 못합니다.\n" + string.Join("\n", result.Problems.Take(3)));
                profile = result.Profile;
            }

            if (profile.Modes.FirstOrDefault(item => item.Id == data.Mode) is not TestMode mode) return (null, $"프로필에 시험 방식 {data.Mode}가 없습니다.");
            var session = new RunSession(profile, mode, data.CreatedAt) { File = path, Equipment = data.Equipment ?? string.Empty, Tester = data.Tester ?? string.Empty, Memo = data.Memo ?? string.Empty, Imported = data.Imported == true };
            foreach (RunData run in data.Runs)
            {
                if (profile.ScenariosOf(mode).FirstOrDefault(item => item.Id == run.Scenario) is not Scenario scenario) return (null, $"프로필에 시나리오 {run.Scenario}가 없습니다.");
                var plan = new ScenarioPlan(profile, mode, scenario);
                var record = new RunRecord(plan, run.StartedAt, run.Links) { Version = run.Version };
                foreach (StepData step in run.Steps)
                {
                    if (!plan.Visible.Contains(step.Index)) return (null, $"{run.Scenario}에 {step.Index + 1}번째 단계가 없습니다.");
                    record.Add(new StepRecord(step.Index, step.Result, step.Time)
                    {
                        Used = step.Used, Mark = step.Mark, Why = step.Why, Note = step.Note, Missed = step.Missed, Late = step.Late == true, Slow = step.Slow,
                        Checks = step.Checks ?? new List<ValueCheck>(),
                        Content = step.Content is { } content ? new MessageContent(content.Rows.Select(Pair).ToArray(), content.Raw.Select(Pair).ToArray()) : null,
                    });
                }

                if (run.Over) record.Close(run.Others ?? new List<string>(), run.LeftOn ?? new List<string>());
                session.Add(record);
            }

            return (session, null);
        }

        private static bool IsBroken(StepData? step) => step is null || step.Checks?.Any(check => check is null) == true ||
            (step.Content is { } content && (content.Rows is null || content.Raw is null || content.Rows.Concat(content.Raw).Any(pair => pair is null)));

        private static string[] Pair(KeyValuePair<string, string> pair) => new[] { pair.Key, pair.Value };

        private static KeyValuePair<string, string> Pair(string[] pair) => new(pair.ElementAtOrDefault(0) ?? string.Empty, pair.ElementAtOrDefault(1) ?? string.Empty);

        private sealed record SessionData(string Schema, DateTimeOffset CreatedAt, string Mode, string Equipment, string Tester, string Memo, string Profile, List<RunData> Runs, bool? Imported = null,NativeMapBindingEvidence? NativeMapBinding=null);

        private sealed record RunData(string Scenario, DateTimeOffset StartedAt, List<string> Links, bool Over, List<string> Others, List<string> LeftOn, List<StepData> Steps, string? Version = null);

        private sealed record StepData(int Index, StepResult Result, double Time, double? Used, string? Mark, string? Why, string? Note, bool Missed, bool Slow,
            List<ValueCheck>? Checks, ContentData? Content, bool? Late = null);

        private sealed record ContentData(List<string[]> Rows, List<string[]> Raw);
    }
}
