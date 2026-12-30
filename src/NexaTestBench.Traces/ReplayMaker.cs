using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>로그를 시나리오로 바꿔 새 프로필로 저장한다. 명령줄과 창이 함께 쓴다. 아무 데도 연결하거나 보내지 않는다.</summary>
    /// <remarks>로그는 처음 바꿀 때 한 번만 읽는다. 미리 본 뒤에 저장해도 같은 로그를 다시 읽지 않는다.</remarks>
    public sealed class ReplayMaker
    {
        private readonly Profile _profile;
        private readonly TestMode _mode;
        private readonly TimeZoneInfo _zone;

        public ReplayMaker(Profile profile, TestMode mode, TimeZoneInfo zone)
        {
            _profile = profile;
            _mode = mode;
            _zone = zone;
        }

        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        private Trace? _trace;
        private TraceEvent? _online;

        /// <summary>재생할 로그. 파일이나 폴더.</summary>
        public IReadOnlyList<string> Places { get; init; } = null!;

        /// <summary>시작할 상태 사본. 있으면 <see cref="Since"/> 대신 사본을 만든 때부터 본다.</summary>
        public StateCopy? Copy { get; init; }

        public DateTimeOffset? Since { get; init; }

        public DateTimeOffset? Until { get; init; }

        public bool LoggedByTarget { get; init; } = true;

        /// <summary>온라인 요청, 상태 파일, 로그의 범위는 여기에 적지 않는다. 로그와 저장할 곳을 보고 채운다.</summary>
        public ReplayOptions Options { get; init; } = new();

        /// <summary>사본을 만들 때 상위와 온라인이었는지 로그에서 찾지 못했는지. 바꾼 뒤에 안다.</summary>
        public bool OnlineUnknown => Copy is not null && _online is null;

        /// <summary>프로필을 저장할 파일 옆에 상태를 복사할 파일.</summary>
        public static string StateOf(string file) => Path.ChangeExtension(Path.GetFullPath(file), ".state.db");

        /// <summary>프로필에 아직 없는 재생 시나리오의 번호.</summary>
        public static string FreeId(Profile profile) => Enumerable.Range(1, int.MaxValue).Select(number => $"R{number:00}").First(id => profile.Scenarios.All(scenario => scenario.Id != id));

        /// <summary>창에서 고른 것으로 바꿔 본다. 저장하지는 않는다. 큰 로그는 오래 걸리므로 화면의 스레드에서 부르지 않는다.</summary>
        /// <param name="side">고른 로그와 시각. <paramref name="copy"/>가 있으면 시작 시각은 보지 않는다.</param>
        /// <returns>바꾼 것이나, 바꾸지 못한 사유.</returns>
        public static (ReplayMaker? Maker, ReplayDraft? Draft, string? Problem) Try(Profile profile, TestMode mode, TraceSide side, StateCopy? copy, ReplayOptions options, DateTimeOffset now, TimeZoneInfo zone)
        {
            try
            {
                var maker = new ReplayMaker(profile, mode, zone)
                {
                    Places = side.Places, Copy = copy, Options = options,
                    Since = copy is null ? TimeOf(side.Since, false) : null, Until = TimeOf(side.Until, true),
                };
                ReplayDraft draft = maker.Draft();
                return draft.Json is null ? (null, null, draft.Problem) : (maker, draft, null);
            }
            catch (Exception wrong) when (IsExpected(wrong))
            {
                return (null, null, wrong.Message);
            }

            DateTimeOffset? TimeOf(string text, bool end) => string.IsNullOrWhiteSpace(text) ? null : TimeOption.Parse(text, end, now, zone);
        }

        /// <summary>창에서 고른 파일에 저장한다. 저장하지 못했으면 사유를 돌려준다.</summary>
        public string? TrySave(string file)
        {
            try
            {
                foreach (string path in Copy is null ? new[] { file } : new[] { file, StateOf(file) })
                    if (File.Exists(path) || Directory.Exists(path)) return $"이미 있는 파일에는 저장 안 함. 다른 이름 필요. {path}";
                return Save(file).Problem;
            }
            catch (Exception wrong) when (IsExpected(wrong))
            {
                return $"저장 실패. {wrong.Message}";
            }
        }

        /// <summary>로그를 바꾼다. 저장하지는 않는다.</summary>
        /// <param name="file">저장할 파일. 상태 파일의 자리를 시나리오에 적는다. 아직 정하지 않았으면 null.</param>
        public ReplayDraft Draft(string? file = null)
        {
            if (_trace is null)
            {
                _trace = Reader(Copy?.At ?? Since, Until).Read(Places);
                if (Copy is not null) _online = OnlineBefore(Copy.At);
            }

            return ReplayDraft.Of(_trace, _profile, _mode, Options with { Online = _online, Since = Copy?.At ?? Since, Until = Until, StateFile = Copy is null ? null : StateOf(file ?? "replay.json") });
        }

        /// <summary>바꿔서 새 파일로 저장하고, 상태 사본이 있으면 그 옆에 복사한다. 바꾸지 못했으면 아무 파일도 만들지 않는다.</summary>
        /// <exception cref="IOException">이미 있는 파일이거나 쓰지 못함.</exception>
        public ReplayDraft Save(string file)
        {
            file = Path.GetFullPath(file);
            ReplayDraft draft = Draft(file);
            if (draft.Json is null) return draft;
            if (Copy is not null) File.Copy(Copy.Path, StateOf(file), overwrite: false);
            try
            {
                // 있는지 본 뒤에 다른 프로그램이 만들었어도 덮어쓰지 않는다.
                using var stream = new FileStream(file, FileMode.CreateNew, FileAccess.Write);
                using var writer = new StreamWriter(stream, Utf8);
                writer.Write(draft.Json);
            }
            catch
            {
                // 프로필을 저장하지 못했으면 복사한 상태도 남기지 않는다.
                if (Copy is not null) File.Delete(StateOf(file));
                throw;
            }

            return draft;
        }

        /// <summary>로그, 시각, 파일이 잘못되어 날 수 있는 오류. 사유를 사람에게 보인다.</summary>
        internal static bool IsExpected(Exception wrong) => wrong is LogException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;

        private TraceReader Reader(DateTimeOffset? since, DateTimeOffset? until) => new(_profile, _mode, _zone) { LoggedByTarget = LoggedByTarget, Since = since, Until = until };

        private TraceEvent? OnlineBefore(DateTimeOffset at)
        {
            try
            {
                return Reader(null, at).Read(Places).Events.LastOrDefault(one => !one.FromTarget && !one.IsReply && one.Reply is not null && one.Name is "S1F15" or "S1F17") is { Name: "S1F17" } asked ? asked : null;
            }
            catch (LogException)
            {
                // 앞의 로그가 너무 길면 찾지 않는다. 못 찾았다고 알린다.
                return null;
            }
        }
    }
}
