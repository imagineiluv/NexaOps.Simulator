using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>시험 기록을 모으고 파일로 남긴다. 결과는 같은 프로필과 시험 방식으로 마지막에 만든 기록에 쌓는다.</summary>
    /// <param name="folder">기록을 저장할 폴더. null이면 저장하지 않는다.</param>
    /// <param name="time">기록의 이름에 연도를 붙일지 정할 시계. 적지 않으면 이 PC의 시계를 쓴다.</param>
    public sealed class RunBook
    {
        private string? _folder;
        private readonly TimeProvider? _time;

        public RunBook(string? folder = null, TimeProvider? time = null)
        {
            _folder = folder;
            _time = time;
        }

        /// <summary>명령줄 시험이 남기는 result.json의 형식.</summary>
        public const string ResultSchema = "nexa-scenario-result/0.1";

        private const string WireFolder = "wire";

        private readonly List<RunSession> _sessions = new();

        /// <summary>만든 순서대로 적은 기록.</summary>
        public IReadOnlyList<RunSession> Sessions => _sessions;

        public string? Folder => _folder;

        /// <summary>시험한 결과가 있는데 저장하지 못한 기록. 테스터를 닫으면 그 결과가 사라진다.</summary>
        public IReadOnlyList<RunSession> Unsaved => _sessions.Where(session => session.IsUnsaved && session.Runs.Count > 0).ToArray();

        /// <summary>폴더에 저장한 기록을 읽는다. 읽지 못한 파일은 까닭을 돌려준다.</summary>
        /// <param name="known">지금 연 프로필. 글자까지 같은 프로필로 시험한 기록은 이 프로필을 쓴다.</param>
        public IReadOnlyList<string> Load(IEnumerable<Profile> known)
        {
            if (_folder is null || !Directory.Exists(_folder)) return Array.Empty<string>();
            var problems = new List<string>();
            var read = new List<RunSession>();
            Profile[] profiles = known.ToArray();
            foreach (string path in Directory.EnumerateFiles(_folder, "*.json").Order(StringComparer.OrdinalIgnoreCase))
            {
                (RunSession? session, string? problem) = RecordFile.Read(path, written => profiles.Concat(read.Select(item => item.Profile)).FirstOrDefault(profile => profile.NativeMapBindings is null&&profile.Written == written));
                if (session is null) problems.Add($"읽지 못한 시험 기록: {Path.GetFileName(path)}\n{problem}");
                else read.Add(session);
            }

            foreach (RunSession session in read.OrderBy(item => item.CreatedAt)) Keep(session);
            return problems;
        }

        /// <summary>글자까지 같은 프로필로 시험한 기록이 있으면 그 프로필을, 없으면 받은 프로필을 돌려준다.</summary>
        public Profile Same(Profile profile) => _sessions.FirstOrDefault(session => !session.Profile.IsHistoricalNativeMapSnapshot&&session.Profile.SameRevision(profile))?.Profile ?? profile;

        /// <summary>파일이 시험 기록이면 그 경로를, 명령줄 시험의 result.json이면 거기 적힌 기록의 경로를 돌려준다. 둘 다 아니면 null.</summary>
        public static string? RecordIn(string path) => RecordFile.Find(path);

        /// <summary>다른 곳에서 시험한 기록을 읽어 이 폴더에 사본을 저장한다. 원래 파일은 그대로 둔다.</summary>
        /// <param name="known">지금 연 프로필. 이 가운데 하나로 시험한 기록만 받는다. 아니면 가져와도 볼 곳이 없다.</param>
        /// <returns>가져온 기록. 이미 있는 기록이면 <c>Had</c>가 true이고 있던 것을 준다. 가져오지 못하면 까닭을 준다. 기록과 까닭을 함께 주면 기록은 가져왔고 통신 기록 가운데 저장하지 못한 것이 있다.</returns>
        public (RunSession? Session, bool Had, string? Problem) Import(string path, IEnumerable<Profile> known)=>Import(path,known,true);

        public (RunSession? Session, bool Had, string? Problem) Import(string path,IEnumerable<Profile> known,bool includeWireRecords)
        {
            Profile[] profiles = known.ToArray();
            string from = Path.GetDirectoryName(Path.GetFullPath(path))!;
            (RunSession? session, string? problem) = RecordFile.Read(path, written => profiles.Concat(_sessions.Select(item => item.Profile)).FirstOrDefault(profile => profile.NativeMapBindings is null&&profile.Written == written));
            if (session is null) return (null, false, problem);
            if (session.Runs.Count == 0) return (null, false, "시험한 결과가 없는 기록입니다.");
            if (profiles.FirstOrDefault(profile => profile.Id == session.Profile.Id) is not Profile open)
                return (null, false, $"{session.Profile.Name} 프로필로 시험한 기록입니다. 그 프로필을 먼저 여세요.");
            if (open.Modes.All(mode => mode.Id != session.Mode.Id)) return (null, false, $"지금 연 {open.Name} 프로필에는 시험 방식 {Korean.Josa(session.Mode.Name, "이", "가")} 없습니다. 시험할 때 쓴 프로필을 여세요.");
            if (_sessions.Find(item => (item.Profile.NativeMapBindings is null&&session.Profile.NativeMapBindings is null?item.Profile.Id==session.Profile.Id:item.Profile.SameRevision(session.Profile)) && item.Mode.Id == session.Mode.Id && item.CreatedAt == session.CreatedAt &&
                item.Runs.Select(run => (run.StartedAt, run.Plan.Scenario.Id)).SequenceEqual(session.Runs.Select(run => (run.StartedAt, run.Plan.Scenario.Id)))) is RunSession had) return (had, true, includeWireRecords ? KeepWires(had, from) : null);

            (session.File, session.Imported) = (null, true);
            Keep(session);
            if (Save(session) is not string unsaved) return (session, false, includeWireRecords ? KeepWires(session, from) : null);
            _sessions.Remove(session);
            return (null, false, unsaved);
        }

        /// <summary>새 결과를 넣을 기록. 아직 없으면 null. 가져온 기록에는 넣지 않는다.</summary>
        public RunSession? Current(Profile profile, TestMode mode) => _sessions.FindLast(session => !session.Imported && session.Holds(profile, mode));

        /// <summary>새 기록을 만든다. 결과를 넣을 기록이 비어 있으면 새로 만들지 않고 그것을 돌려준다.</summary>
        public RunSession Start(Profile profile, TestMode mode, DateTimeOffset now)
        {
            if (Current(profile, mode) is { Runs: { Count: 0 } } empty) return empty;
            var session = new RunSession(profile, mode, now);
            Keep(session);
            return session;
        }

        /// <summary>끝난 시험의 결과를 기록에 넣는다. 결과를 넣을 기록이 없으면 만든다.</summary>
        public RunSession Add(RunRecord record)
        {
            (Profile profile, TestMode mode) = (record.Plan.Profile, record.Plan.Mode);
            RunSession session = Current(profile, mode) ?? Start(profile, mode, record.StartedAt);
            session.Add(record);
            return session;
        }

        /// <summary>같은 프로필과 시험 방식으로 이 시나리오를 마지막에 시험한 결과. 결과를 넣을 기록에서만 찾는다.</summary>
        public RunRecord? LastOf(Profile profile, TestMode mode, Scenario scenario) => Current(profile, mode)?.LastOf(scenario);

        /// <summary>그 시험에서 오간 메시지와 신호를 적는 파일. 시험한 시각으로 정하므로 테스터를 다시 켜도 찾는다. 저장하지 않는 기록이면 null.</summary>
        public string? WireOf(RunRecord record) => _folder is null ? null : Path.Combine(_folder, WireFolder, WireName(record));

        /// <summary>기록을 파일에 쓴다. 쓰지 못하면 까닭을 돌려준다.</summary>
        public string? Save(RunSession session)
        {
            if (_folder is null) return null;
            try
            {
                Directory.CreateDirectory(_folder);
                session.File ??= FreeName(session);
                RecordFile.Write(session, session.File);
                session.IsUnsaved = false;
                return null;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                session.IsUnsaved = true;
                return $"시험 기록을 저장하지 못했습니다. {FileTrouble.Of(error, "다시 저장")}";
            }
        }

        /// <summary>기록을 지운다. 파일을 버리지 못하면 기록도 그대로 두고 까닭을 돌려준다.</summary>
        /// <param name="discard">파일을 버리는 방법.</param>
        public string? Remove(RunSession session, Action<string> discard)
        {
            try
            {
                if (session.File is string file && File.Exists(file)) discard(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                return $"시험 기록을 삭제하지 못했습니다. {FileTrouble.Of(error, "다시 삭제")}";
            }

            _sessions.Remove(session);
            foreach (string wire in session.Runs.Select(WireOf).OfType<string>().Where(File.Exists))
            {
                try
                {
                    discard(wire);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or OperationCanceledException)
                {
                    // 기록은 이미 지웠다. 남은 파일은 어느 화면에도 보이지 않는다.
                }
            }

            return null;
        }

        /// <summary>가져온 기록 옆에 오간 메시지를 적은 파일이 있으면 그것도 사본을 만든다. 명령줄의 결과 폴더와 다른 PC의 기록 폴더는 두는 곳이 다르다.</summary>
        /// <returns>저장하지 못한 파일과 까닭. 없어도 기록은 볼 수 있다. 모두 저장했거나 원래 없으면 null.</returns>
        private string? KeepWires(RunSession session, string from)
        {
            var left = new List<string>();
            string? why = null;
            foreach (RunRecord run in session.Runs)
            {
                string[] places = new[] { Path.Combine(from, WireFolder, WireName(run)) }.Concat(session.RunsOf(run.Plan.Scenario).Count() == 1 ? new[] { Path.Combine(from, WireRecord.NameOf(run.Plan.Scenario)) } : Array.Empty<string>()).ToArray();
                if (WireOf(run) is not string to || File.Exists(to) || Array.Find(places, File.Exists) is not string wire) continue;
                bool reading = true;
                try
                {
                    // 원래 파일을 읽지 못한 것인지 사본을 쓰지 못한 것인지 갈라야 할 일을 바로 알린다.
                    using (new FileStream(wire, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) reading = false;
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(wire, to);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    left.Add(Path.GetFileName(wire));
                    why ??= FileTrouble.Of(error, "다시 가져오기", reading);
                }
            }

            if (left.Count == 0) return null;
            string names = string.Join(", ", left.Take(3)) + (left.Count > 3 ? $" 외 {left.Count - 3}개" : string.Empty);
            return $"저장하지 못한 통신 기록 {left.Count}개: {names}\n{why} 같은 기록을 다시 가져오면 빠진 것만 저장.";
        }

        private static string WireName(RunRecord record) =>
            $"{Safe(record.Plan.Scenario.Id)}-{record.StartedAt.ToString("yyyyMMdd-HHmmssfff", CultureInfo.InvariantCulture)}.jsonl";

        private void Keep(RunSession session)
        {
            session.Time = _time ?? TimeProvider.System;
            string minute = session.CreatedAt.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
            // 지운 기록이 있어도 남은 기록과 번호가 겹치지 않게 가장 큰 번호의 다음을 쓴다.
            session.Twin = 1 + _sessions.Where(other => other.Profile.Id == session.Profile.Id && other.Mode.Id == session.Mode.Id &&
                other.CreatedAt.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture) == minute).Select(other => other.Twin).DefaultIfEmpty(0).Max();
            _sessions.Add(session);
        }

        private string FreeName(RunSession session)
        {
            string name = $"{Safe(session.Profile.Id)}-{Safe(session.Mode.Id)}-{session.CreatedAt.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}";
            string path = Path.Combine(_folder!, name + ".json");
            for (int number = 2; File.Exists(path) || _sessions.Any(other => other.File == path); number++) path = Path.Combine(_folder!, $"{name}-{number}.json");
            return path;
        }

        /// <summary>파일 이름에 쓸 수 없는 글자를 바꾼다.</summary>
        internal static string Safe(string text) => string.Concat(text.Select(letter => Path.GetInvalidFileNameChars().Contains(letter) || letter == ' ' ? '_' : letter));
    }
}
