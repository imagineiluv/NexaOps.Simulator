using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>명령줄의 <c>replay</c>. 로그를 시나리오로 바꿔 새 프로필로 저장한다. 시험은 저장한 프로필로 따로 시작하므로 여기서는 아무것도 보내지 않는다.</summary>
    public sealed class ReplayCommand
    {
        private readonly TextWriter _output;
        private readonly TextWriter _error;
        private readonly string _program;

        public ReplayCommand(TextWriter output, TextWriter error, string program)
        {
            _output = output;
            _error = error;
            _program = program;
        }

        public const int Made = 0, Partly = 2, Failed = 3;

        private static readonly string[] Names = new[] { "--log", "--save", "--mode", "--since", "--until", "--logged-by", "--id", "--name", "--from-state" };

        public TimeZoneInfo Zone { get; init; } = TimeZoneInfo.Local;

        public string Usage => $@"통신 로그를 시나리오로 바꿔 새 프로필로 저장합니다. 아무 데도 연결하거나 보내지 않습니다.

{_program} replay <프로필.json> --log <로그> --save <새 프로필.json>

  --log <경로>            재생할 로그. 파일이나 폴더. 여러 번 적을 수 있습니다.
  --save <파일.json>      시나리오를 더한 프로필을 저장할 파일. 있는 파일에는 쓰지 않습니다.
  --since <시각>          볼 시작 시각. 예: ""2026-12-24 09:00""
  --until <시각>          볼 끝 시각.
  --from-state <시각>     이 시각이나 그 바로 앞에 시험 대상이 남긴 상태 사본에서 시작합니다. 로그는 사본을 만든 때부터 봅니다.
                          사본은 --log에 적은 곳에서 찾고, --save 옆에 .state.db로 복사합니다. --since와 함께 적지 않습니다.
  --mode <시험 방식>      프로필에 적은 id나 이름. 적지 않으면 실제 설비에 보내지 않는 첫 번째 시험 방식입니다.
  --id <번호>             시나리오 번호. 적지 않으면 R01입니다.
  --name <이름>           시나리오 이름. 적지 않으면 로그 재생입니다.
  --logged-by <쪽>        SECS 로그를 남긴 쪽. target(시험 대상) 또는 peer(상대). 적지 않으면 target입니다.
  --keep-idle             30초 넘게 쉰 곳을 줄이지 않습니다. 적지 않으면 5초로 줄입니다.

실제 설비에 보내는 시험 방식(프로필의 caution)으로는 바꾸지 않습니다.

종료 코드: 0 저장함
           2 저장했지만 상대가 보낸 것 가운데 재생하지 못하는 것이 있음
           3 저장하지 못함";

        /// <param name="args"><c>replay</c> 뒤에 적은 것.</param>
        public int Run(IReadOnlyList<string> args)
        {
            if (args.Any(arg => arg is "--help" or "-h" or "-?" or "/?"))
            {
                _output.WriteLine(Usage);
                return Made;
            }

            (Arguments? given, string? wrongly) = Arguments.Read(args, Names, new[] { "--keep-idle" }, new[] { "--log" });
            if (given is null) return Refuse($"{wrongly}\n\n{Usage}");
            if (given["--log"] is null || given["--save"] is not string save) return Refuse($"--log와 --save를 적으세요.\n\n{Usage}");
            ProfileReadResult read = ProfileFile.Open(given.Profile);
            if (read.Profile is not Profile profile) return Refuse($"프로필을 열지 못했습니다: {given.Profile}\n{string.Join('\n', read.Problems)}");
            string? wanted = given["--mode"];
            TestMode? mode = wanted is null ? profile.Modes.FirstOrDefault(item => item.Caution is null) : profile.Modes.FirstOrDefault(item => item.Id == wanted) ?? profile.Modes.FirstOrDefault(item => item.Name == wanted);
            if (mode is null) return Refuse(wanted is null ? "실제 설비에 보내지 않는 시험 방식이 프로필에 없습니다." : $"프로필에 시험 방식 {wanted}가 없습니다. 있는 것: {string.Join(", ", profile.Modes.Select(item => $"{item.Id}({item.Name})"))}");
            if (given["--logged-by"] is string side && side is not ("target" or "peer")) return Refuse("--logged-by에는 target이나 peer를 적으세요.");

            if (given["--from-state"] is not null && given["--since"] is not null) return Refuse("--from-state와 --since는 함께 적을 수 없습니다. 상태 사본에서 시작하면 로그도 사본을 만든 때부터 봅니다.");

            try
            {
                string file = Path.GetFullPath(save), state = ReplayMaker.StateOf(file);
                if (File.Exists(file) || Directory.Exists(file)) return Refuse($"이미 있는 파일에는 쓰지 않습니다: {file}");
                StateCopy? copy = null;
                if (given["--from-state"] is string moment)
                {
                    IReadOnlyList<StateCopy> copies = StateCopy.Find(given.All("--log"));
                    DateTimeOffset wantedAt = TimeOption.Parse(moment, true, DateTimeOffset.Now, Zone);
                    copy = copies.LastOrDefault(item => item.At <= wantedAt);
                    if (copy is null) return Refuse(copies.Count == 0
                        ? "상태 사본이 없습니다. --log에 적은 곳에 state-….db가 있어야 합니다. Indexer는 field-config.json의 WireTrace에서 StateCopies를 켜면 남깁니다."
                        : $"{moment} 앞에 남긴 상태 사본이 없습니다. 가장 이른 사본: {Shown(copies[0])}");
                    if (File.Exists(state) || Directory.Exists(state)) return Refuse($"이미 있는 파일에는 쓰지 않습니다: {state}");
                }

                var options = new ReplayOptions { Id = given["--id"] ?? "R01", Name = given["--name"] ?? "로그 재생" };
                var maker = new ReplayMaker(profile, mode, Zone)
                {
                    Places = given.All("--log").ToArray(),
                    Copy = copy,
                    LoggedByTarget = given["--logged-by"] != "peer",
                    Since = given["--since"] is string since ? TimeOption.Parse(since, false, DateTimeOffset.Now, Zone) : null,
                    Until = given["--until"] is string until ? TimeOption.Parse(until, true, DateTimeOffset.Now, Zone) : null,
                    Options = given.Has("--keep-idle") ? options with { LongestIdle = null } : options,
                };
                ReplayDraft draft = maker.Save(file);
                if (draft.Json is null) return Refuse($"로그를 시나리오로 바꾸지 못했습니다. {draft.Problem}");

                _output.WriteLine($"{profile.Name} · {mode.Name} · {options.Id} {options.Name}\n");
                _output.WriteLine($"  {draft.Steps:N0}단계. 사람이 시험 대상을 조작할 곳 {draft.Works:N0}번.");
                foreach (ReplayNote note in draft.Notes.OrderByDescending(note => note.Blocks)) _output.WriteLine($"  {(note.Blocks ? "주의  " : string.Empty)}{note.Text}");
                if (maker.OnlineUnknown) _output.WriteLine($"  {ReplayDraft.OnlineUnknown}");
                if (draft.IsPartial) _output.WriteLine($"\n{ReplayDraft.PartialMeans} 저장한 시나리오를 확인한 뒤 시험.");
                _output.WriteLine($"\n저장: {file}");
                if (copy is not null)
                {
                    _output.WriteLine($"상태: {state}");
                    _output.WriteLine($"  {Shown(copy)} 사본({copy.Path})을 복사함. 한 번 시험하면 내용이 바뀌므로 다시 시험할 때는 사본을 다시 복사.");
                }

                _output.WriteLine("시험하기 전에 시험 대상이 실제 설비가 아니라 테스터에 붙어 있는지 확인.");
                return draft.IsPartial ? Partly : Made;
            }
            catch (Exception wrong) when (ReplayMaker.IsExpected(wrong))
            {
                return Refuse(wrong.Message);
            }
        }

        private string Shown(StateCopy copy) => TimeZoneInfo.ConvertTime(copy.At, Zone).ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture);

        private int Refuse(string why)
        {
            _error.WriteLine(why);
            return Failed;
        }
    }
}
