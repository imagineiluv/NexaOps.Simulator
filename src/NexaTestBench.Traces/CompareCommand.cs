using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>명령줄의 <c>compare</c>. 두 로그를 비교해 화면에 적고, 보고서를 남긴다. 아무 데도 연결하지 않는다.</summary>
    public sealed class CompareCommand
    {
        private readonly TextWriter _output;
        private readonly TextWriter _error;
        private readonly string _program;

        public CompareCommand(TextWriter output, TextWriter error, string program)
        {
            _output = output;
            _error = error;
            _program = program;
        }

        /// <summary>시험 명령과 같은 뜻의 종료 코드.</summary>
        public const int Same = 0, Different = 1, Unknown = 2, Failed = 3;

        private const int Limit = 30;

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new ShortNumbers() } };

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        private static readonly string[] Names = new[] { "--base", "--test", "--mode", "--rules", "--out", "--logged-by", "--base-since", "--base-until", "--test-since", "--test-until" };

        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        public string Usage => $@"통신 로그 두 개를 한 건씩 맞춰 비교합니다. 아무 데도 연결하지 않습니다.

{_program} compare <프로필.json> --base <기준 로그> --test <시험 로그>

  --base <경로>           정상이던 때의 로그. 파일이나 폴더. 여러 번 적을 수 있습니다.
  --test <경로>           비교할 로그. 파일이나 폴더. 여러 번 적을 수 있습니다.
  --mode <시험 방식>      프로필에 적은 id나 이름. 적지 않으면 첫 번째 시험 방식입니다.
  --base-since <시각>     기준 로그에서 볼 시작 시각. 예: ""2026-12-24 09:00""
  --base-until <시각>     기준 로그에서 볼 끝 시각.
  --test-since <시각>     시험 로그에서 볼 시작 시각.
  --test-until <시각>     시험 로그에서 볼 끝 시각.
  --logged-by <쪽>        SECS 로그를 남긴 쪽. target(시험 대상) 또는 peer(상대). 적지 않으면 target입니다.
  --rules <파일.json>     정상으로 볼 차이와 비교하지 않을 값.
  --out <폴더>            보고서(compare.html)와 결과(compare.json)를 저장할 폴더. 비어 있거나 없는 폴더여야 합니다.

종료 코드: 0 OK. 느려짐과 넘긴 차이는 있을 수 있음
           1 NG 있음
           2 NG는 없지만 확인하지 못한 곳이 있음
           3 비교하지 못했거나 결과를 저장하지 못함";

        /// <param name="args"><c>compare</c> 뒤에 적은 것.</param>
        public int Run(IReadOnlyList<string> args)
        {
            if (args.Any(arg => arg is "--help" or "-h" or "-?" or "/?"))
            {
                _output.WriteLine(Usage);
                return Same;
            }

            (Arguments? given, string? wrongly) = Arguments.Read(args, Names, Array.Empty<string>(), new[] { "--base", "--test" });
            if (given is null) return Refuse($"{wrongly}\n\n{Usage}");
            if (given["--base"] is null || given["--test"] is null) return Refuse($"--base와 --test에 로그를 적으세요.\n\n{Usage}");

            ProfileReadResult read = ProfileFile.Open(given.Profile);
            if (read.Profile is not Profile profile) return Refuse($"프로필을 열지 못했습니다: {given.Profile}\n{string.Join("\n", read.Problems)}");
            string? wanted = given["--mode"];
            TestMode? mode = wanted is null ? profile.Modes[0] : profile.Modes.FirstOrDefault(item => item.Id == wanted) ?? profile.Modes.FirstOrDefault(item => item.Name == wanted);
            if (mode is null) return Refuse($"프로필에 시험 방식 {wanted}가 없습니다. 있는 것: {string.Join(", ", profile.Modes.Select(item => $"{item.Id}({item.Name})"))}");
            if (given["--logged-by"] is string side && side is not ("target" or "peer")) return Refuse("--logged-by에는 target이나 peer를 적으세요.");

            try
            {
                CompareRules? rules = CompareRules.Of(profile);
                if (given["--rules"] is string file)
                {
                    (CompareRules? written, string? problem) = CompareRules.Read(File.ReadAllText(file), profile);
                    rules = written;
                    if (rules is null) return Refuse($"비교 규칙을 쓸 수 없습니다: {file}\n{problem}");
                }

                string? folder = given["--out"] is string place ? Path.GetFullPath(place) : null;
                if (folder is not null && (File.Exists(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any()))) return Refuse($"결과를 저장할 폴더가 비어 있지 않습니다: {folder}");

                Trace inBase = Read("base"), inTest = Read("test");
                TraceComparison result = TraceComparison.Run(inBase, inTest, rules);
                _output.WriteLine($"{profile.Name} 로그 비교\n");
                foreach (string line in TraceReport.Lines(result, Zone, Limit)) _output.WriteLine(line);
                int code = result.Verdict switch { TraceVerdict.Same => Same, TraceVerdict.Different => Different, _ => Unknown };
                if (folder is not null) Write(folder, result, profile, code);
                return code;
            }
            catch (Exception wrong) when (wrong is LogException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return Refuse(wrong.Message);
            }

            DateTimeOffset? Time(string name, bool end) => given[name] is string text ? TimeOption.Parse(text, end, DateTimeOffset.Now, Zone) : null;

            Trace Read(string name) => new TraceReader(profile, mode, Zone) { LoggedByTarget = given["--logged-by"] != "peer", Since = Time($"--{name}-since", false), Until = Time($"--{name}-until", true) }.Read(given.All($"--{name}"));
        }

        private void Write(string folder, TraceComparison result, Profile profile, int code)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, "compare.html"), TraceReport.Html(result, profile.Name, Zone, DateTimeOffset.Now), Utf8);
            // 다른 파일을 다 쓴 뒤에 쓴다. 이 파일이 있으면 끝까지 비교한 것이다.
            File.WriteAllText(Path.Combine(folder, "compare.json"), JsonSerializer.Serialize(new
            {
                Schema = "nexa-trace-compare/0.1", Profile = profile.Id, ExitCode = code, Result = TraceText.NameOf(result.Verdict),
                Base = new { result.Base.Files, result.Base.First, result.Base.Last, Events = result.Base.Events.Count },
                Test = new { result.Test.Files, result.Test.First, result.Test.Last, Events = result.Test.Events.Count },
                Rows = result.Rows.Count, result.Periodic,
                NotCompared = result.NotCompared.Select(link => new { link.Id, link.Name, Kind = link.KindName }),
                Counts = result.Counts.Select(count => new { Result = TraceText.NameOf(count.Verdict), Kind = TraceText.NameOf(count.Kind), count.Count }),
                Differences = result.Whole.Select(one => Written(null, one)).Concat(result.Rows.SelectMany(row => row.Differences.Select(one => Written(row, one)))),
            }, Json), Utf8);
            _output.WriteLine($"결과: {folder}");
            _output.WriteLine("보고서에 로그의 글라스와 LOT 번호가 들어 있음. 밖으로 보내기 전에 확인.");
        }

        private static object Written(TraceRow? row, TraceDifference one) => new
        {
            Result = TraceText.NameOf(one.Verdict), Kind = TraceText.NameOf(one.Kind), Message = row?.Any.Name, one.Field, one.Base, one.Test, one.Text, one.Accepted,
            BaseAt = row?.Base is TraceEvent before ? $"{before.Path}:{before.Line}" : null, TestAt = row?.Test is TraceEvent after ? $"{after.Path}:{after.Line}" : null,
        };

        private int Refuse(string why)
        {
            _error.WriteLine(why);
            return Failed;
        }
    }
}
