using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using NexaTestBench.Traces;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>시나리오를 차례로 시험하고, 화면에 진행을 적고, 결과를 폴더 하나에 남긴다.</summary>
    /// <remarks>물을 사람이 없으므로 실제 설비에 보내는 시험 방식은 시작하지 않고, 사람이 볼 단계는 확인 못 함으로 적는다.</remarks>
    /// <param name="linkFile">창에서 바꾼 연결 주소를 저장한 파일. 읽기만 한다.</param>
    internal sealed class CliRun
    {
        internal Func<ScenarioRun,int,Task>? BeforeStep {get; init;}
        internal Action<IReadOnlyDictionary<string,decimal>>? Watch {get; init;}
        internal Action<int?,string,string,decimal?,decimal?>? ValueChanged {get; init;}
        internal Action<int?,StepRecord?>? Progress {get; init;}
        private readonly TextWriter _output;
        private readonly TextWriter _error;
        private readonly string _linkFile;
        private readonly CancellationToken _stop;
        private readonly bool _mcpLocalOnly;

        public CliRun(TextWriter output, TextWriter error, string linkFile, CancellationToken stop, bool mcpLocalOnly = false)
        {
            _output = output;
            _error = error;
            _linkFile = linkFile;
            _stop = stop;
            _mcpLocalOnly = mcpLocalOnly;
        }

        public const int AllPassed = 0, SomeFailed = 1, SomeOpen = 2, Failed = 3, PersonLeft = 4;

        private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new ShortNumbers() } };
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

                public int Start(IReadOnlyList<string> args)=>StartCore(args,null,null);
        internal int StartPrepared(IReadOnlyList<string> args,Profile immutableProfile,Func<bool> fresh)=>
            StartCore(args,immutableProfile,fresh);
        private static string ProfileRevision(Profile profile)=>Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(profile.Written))).ToLowerInvariant();
        private static bool SourceCurrent(Profile profile,string path)=>ProfileFile.IsSourceCurrent(profile,path);
        private int StartCore(IReadOnlyList<string> args,Profile? preparedProfile,Func<bool>? preparedFresh)
        {
            if (args.Count > 0 && args[0] == "compare") return new CompareCommand(_output, _error, "NexaTestBench.Console").Run(args.Skip(1).ToArray());
            if (args.Count > 0 && args[0] == "replay") return new ReplayCommand(_output, _error, "NexaTestBench.Console").Run(args.Skip(1).ToArray());
            if (args.Any(arg => arg is "--help" or "-h" or "-?" or "/?"))
            {
                _output.WriteLine(CliOptions.Usage);
                return AllPassed;
            }

            (CliOptions? options, string? problem) = CliOptions.Read(args);
            if (options is null) return Refuse($"{problem}\n\n{CliOptions.Usage}");
            ProfileReadResult read = preparedProfile is null?ProfileFile.Open(options.Profile):new ProfileReadResult(preparedProfile,Array.Empty<string>());
            if (read.Profile is not Profile profile) return Refuse($"프로필을 열지 못했습니다: {options.Profile}\n{string.Join("\n", read.Problems)}");
            if (options.List && !options.HasGroup) return List(profile);

            string modes = string.Join(", ", profile.Modes.Select(item => $"{item.Id}({item.Name})"));
            TestMode? mode = options.Mode is string wanted ? profile.Modes.FirstOrDefault(item => item.Id == wanted) ?? profile.Modes.FirstOrDefault(item => item.Name == wanted)
                : profile.Modes.Count == 1 ? profile.Modes[0] : null;
            if (mode is null) return Refuse(options.Mode is null ? $"--mode에 시험 방식을 적으세요: {modes}" : $"프로필에 시험 방식 {options.Mode}가 없습니다. 있는 것: {modes}");
            if (options.HasGroup)
            {
                try
                {
                    ScenarioGroupSelector selector = options.Ungrouped ? ScenarioGroupSelector.WithoutGroup() : ScenarioGroupSelector.Named(options.Group!);
                    ScenarioGroupPreview group = ScenarioGroupPreview.Build(profile, mode, selector, options.SkipScenarioIds);
                    _output.WriteLine(JsonSerializer.Serialize(group.View(), Json));
                    return group.EligibleIds.Length == 0 ? SomeOpen : AllPassed; // successful preview, never a test verdict
                }
                catch (ArgumentException ex) { return Refuse(ex.Message); }
            }
            Func<bool> fresh=preparedFresh??(()=>SourceCurrent(profile,options.Profile));
            if(profile.NativeMapBindings is not null&&
                (profile.IsHistoricalNativeMapSnapshot||preparedProfile is null&&(options.ProfileRevision!=ProfileRevision(profile)||options.BindingRevision!=profile.EffectiveBindingRevision)||!fresh()))
                return Refuse("Canonical MAP source/approval changed or missing. Use --list, review profile and binding revisions, and explicitly confirm both.");
            if(profile.NativeMapBindings is null&&(options.ProfileRevision is not null||options.BindingRevision is not null))
                return Refuse("Binding revision arguments require a canonical MAP profile.");
            if (mode.Caution is not null) return Refuse($"{mode.Name}: 실제 설비에 보내는 시험 방식이라 명령줄로 시험하지 않습니다. 창에서 시험하세요.");

            Scenario[] all = profile.ScenariosOf(mode).ToArray();
            string[] unknown = options.Scenarios.Where(id => all.All(scenario => scenario.Id != id)).ToArray();
            if (unknown.Length > 0) return Refuse($"{mode.Name}에 없는 시나리오입니다: {string.Join(", ", unknown)}. 있는 것: {string.Join(", ", all.Select(scenario => scenario.Id))}");
            Scenario[] chosen = options.Scenarios.Count == 0 ? all : all.Where(scenario => options.Scenarios.Contains(scenario.Id)).ToArray();
            if (chosen.Length == 0) return Refuse($"{mode.Name}에 시험할 시나리오가 없습니다.");

            DateTimeOffset now = DateTimeOffset.Now;
            string folder = Path.GetFullPath(options.Out ?? $"results-{now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}");
            try
            {
                // 앞의 결과와 섞이면 어느 시험의 것인지 알 수 없다.
                if (File.Exists(folder) || (Directory.Exists(folder) && Directory.EnumerateFileSystemEntries(folder).Any())) return Refuse($"결과를 저장할 폴더가 비어 있지 않습니다: {folder}");
                Directory.CreateDirectory(folder);
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                return Refuse($"결과를 저장할 폴더를 만들지 못했습니다: {folder}\n{wrong.Message}");
            }

            var thread = new OneThread();
            return thread.Run(() => RunAsync(thread, options, profile, mode, chosen, folder, now,fresh));
        }

        private async Task<int> RunAsync(OneThread thread, CliOptions options, Profile profile, TestMode mode, Scenario[] chosen, string folder, DateTimeOffset now,Func<bool> fresh)
        {
            var changes = new LinkChanges(_linkFile, _mcpLocalOnly ? null : new WindowsSecrets());
            if (changes.Load() is string unread) _error.WriteLine(unread);
            // 통신 스레드에서 온 일은 이 스레드에서 처리한다.
            var desk = new LinkDesk(changes, action => thread.Post(_ => action(), null), _mcpLocalOnly ? setup => { McpWorkspace.Guard(setup); return LinkConnections.Open(setup); } : null,nativeMapAdmission:p=>ReferenceEquals(profile,p)&&fresh());
            if (_mcpLocalOnly)
                foreach (var item in desk.ItemsOf(profile, mode)) McpWorkspace.Guard(item.Setup);
            using var log = new LogFile(Path.Combine(folder, "links.log"));
            desk.Logged += log.Add;

            var book = new RunBook(folder);
            RunSession session = book.Start(profile, mode, now);
            session.Tester = "명령줄 시험 (지켜본 사람 없음)";
            if (book.Save(session) is string cannot) return Refuse(cannot);

            _output.WriteLine($"{profile.Name} · {mode.Name} · 테스터 {TesterVersion.Current}");
            foreach (LinkItem item in desk.ItemsOf(profile, mode).Where(item => item.Setup.Role != LinkRole.None))
                _output.WriteLine($"  {item.Setup.Link.Name} {item.Setup.Address}{(item.Setup.IsChanged ? " (이 PC에 저장한 설정)" : string.Empty)}");

            var ends = new List<(Scenario Scenario, RunRecord? Run, string? Why)>();
            string? halted = null;
            try
            {
                foreach (Scenario scenario in chosen)
                {
                    _output.WriteLine($"\n{scenario.Id} {scenario.Name}");
                    var plan = new ScenarioPlan(profile, mode, scenario);
                    string? why = _stop.IsCancellationRequested ? "시험을 중지했습니다." : halted
                        ?? (!options.Prepared && WorkOf(plan) is string work ? $"사람이 할 일이 있습니다. {work}" : null);
                    if (why is null && ReplayGuard.Away(plan, desk.ItemsOf(profile, mode).Select(item => item.Setup)).FirstOrDefault(link => !options.Allowed.Contains(link.Host)) is LinkSetup away)
                        why = $"로그 재생을 보낼 곳이 이 PC가 아닙니다({away.Link.Name} {away.Address}). 실제 설비에 붙은 제품이 아닌지 확인한 뒤 --allow {Korean.Josa(away.Host, "을", "를")} 적으세요.";
                    // Static informational SKIP is permitted only for isolated links. Reject a changed
                    // effective override before ReachAsync can start any connection (even with --allow).
                    if (why is null && plan.Visible.Any(index => scenario.Steps[index].Skip) &&
                        desk.ItemsOf(profile, mode).Any(item => plan.Links.Contains(item.Setup.Link) &&
                        (item.Setup.Host != LinkSetup.ThisComputer || item.Status.IsOpen && item.OpenedAddress != item.Setup.Address)))
                        why = "SKIP이 있는 시나리오는 모든 연결의 주소가 127.0.0.1이고 바뀌지 않았을 때만 실행합니다. 연결을 시작하지 않았습니다.";
                    if(why is null&&profile.NativeMapBindings is not null&&!fresh())why=halted="Canonical MAP changed before connection.";
                    if (why is null && await ReachAsync(desk, plan, options.Wait) is string unreached) why = halted = unreached;
                    if(why is null&&profile.NativeMapBindings is not null&&!fresh())why=halted="Canonical MAP changed before scenario execution.";
                    if (why is not null)
                    {
                        _output.WriteLine($"  미실행: {why}");
                        ends.Add((scenario, null, why));
                        continue;
                    }

                    (RunRecord record, string? wrong) = await RunOneAsync(thread, desk, plan, options.Wait, folder);
                    book.Add(record);
                    // 도중에 꺼져도 앞의 결과가 남게 번마다 쓴다. 쓰지 못했으면 끝에 다시 쓰고 그때 알린다.
                    book.Save(session);
                    ends.Add((scenario, record, wrong));
                    _output.WriteLine($"  결과: {StepText.Of(record.Verdict)}");
                    if (record.Verdict == RunVerdict.Stopped || (record.Verdict == RunVerdict.Fail && !options.GoOn))
                        halted = $"앞의 {scenario.Id}에서 멈췄습니다. 결과: {StepText.Of(record.Verdict)}";
                }
            }
            finally
            {
                await desk.DisposeAsync();
            }

            session.Memo = string.Join(" / ", ends.Where(end => end.Run is null).Select(end => $"{end.Scenario.Id} 미실행: {end.Why}"));
            int code = CodeOf(ends.Select(end => end.Run).ToArray());
            string? unsaved = book.Save(session) ?? WriteResult(session, ends, code, folder);
            _output.WriteLine($"\n{string.Join(" · ", ends.GroupBy(end => ResultTable.NameOf(end.Run?.Verdict)).Select(same => $"{same.Key} {same.Count()}"))} (시험할 시나리오 {ends.Count}개)");
            _output.WriteLine($"결과: {folder}");
            if (log.Problem is not null) _error.WriteLine($"연결 기록을 끝까지 적지 못했습니다. {log.Problem}");
            return unsaved is null ? code : Refuse(unsaved);
        }

        private async Task<(RunRecord Record, string? Wrong)> RunOneAsync(OneThread thread, LinkDesk desk, ScenarioPlan plan, TimeSpan wait, string folder)
        {
            var run = new ScenarioRun(desk, plan) { Alone = wait, BeforeStep=BeforeStep, WatchChanged=Watch, ValueChanged=ValueChanged,
                StepRecorded=step=>Progress?.Invoke(step.Index,step), IsConfirmed=plan.Profile.NativeMapBindings is not null };
            using var wire = new WireRecord(Path.Combine(folder, WireRecord.NameOf(plan.Scenario)), desk, run);
            int told = 0;
            bool late = false;
            string? todo = null, broken = null;
            run.Changed += Tell;
            using (_stop.Register(() => thread.Post(_ => run.Stop(), null)))
            {
                try
                {
                    await run.RunAsync();
                }
                catch (Exception wrong)
                {
                    broken = $"시험을 이어 가지 못했습니다. {wrong.Message}";
                    _error.WriteLine(broken);
                }
            }

            if (wire.Problem is not null) _error.WriteLine($"오간 메시지를 끝까지 적지 못했습니다. {wire.Problem}");
            return (run.Record, broken);

            void Tell()
            {
                foreach (StepRecord step in run.Record.Steps.Skip(told).ToArray())
                {
                    told++;
                    StepKind kind = plan.KindOf(step.Index);
                    _output.WriteLine($"  {told}/{plan.Visible.Count} {(step.Mark == "SKIP" ? "SKIP" : ResultTable.ResultTextOf(step.Result, kind))} · {StepText.NameOf(plan.Scenario.Steps[step.Index], plan.Profile)} · {ResultTable.Seconds(step.Time)}");
                    if (step.Result is not (StepResult.Fail or StepResult.Stopped)) continue;
                    _output.WriteLine($"      {step.Mark}{(step.Why is null ? string.Empty : $": {step.Why}")}");
                    foreach (ValueCheck check in step.Checks.Where(check => check.State == ValueState.Different)) _output.WriteLine($"      {check.Name}: 기대 {check.Expected}, 실제 {check.Actual}");
                }

                // NG는 제한 시간이 지나면 바로 적었다. 그 뒤에 왔으면 온 때를 덧붙인다.
                if (!late && run.Record.Steps.LastOrDefault(step => step.Late) is StepRecord came)
                {
                    late = true;
                    _output.WriteLine($"      {came.Mark}: {came.Why}");
                }

                Progress?.Invoke(run.Position,null);
                if (run.Todo != todo && run.Todo is not null) _output.WriteLine($"  할 일: {run.Todo.ReplaceLineEndings(" / ")}");
                todo = run.Todo;
            }
        }

        /// <summary>시나리오가 쓰는 연결을 연다. 처음부터 다시 연결하는 시나리오는 시험이 스스로 연다. 연결하지 못하면 까닭을 돌려준다.</summary>
        private async Task<string?> ReachAsync(LinkDesk desk, ScenarioPlan plan, TimeSpan wait)
        {
            LinkItem[] items = desk.ItemsOf(plan.Profile, plan.Mode).Where(item => plan.Links.Contains(item.Setup.Link)).ToArray();
            foreach (LinkItem item in items)
                if (desk.ProblemsOf(item).FirstOrDefault() is LinkProblem problem) return $"{item.Setup.Link.Name} 연결 설정을 확인하세요. {problem.Text}";
            if (plan.Scenario.Fresh) return null;

            foreach (LinkItem item in items) desk.Connect(item);
            long start = Stopwatch.GetTimestamp();
            while (items.FirstOrDefault(item => item.Status.State != ConnectionState.Connected) is LinkItem left)
            {
                if (_stop.IsCancellationRequested) return "시험을 중지했습니다.";
                LinkItem? closed = items.FirstOrDefault(item => !item.Status.IsOpen);
                if (closed is not null || Bcl.Since(start) >= wait)
                {
                    LinkItem bad = closed ?? left;
                    return $"{bad.Setup.Link.Name}에 연결되지 않았습니다.{(bad.Status.Reason is string reason ? $" {reason}" : string.Empty)}";
                }

                await Task.Delay(50);
            }

            return null;
        }

        /// <summary>시험 전이나 시험 중에 사람이 할 첫 번째 일. 없으면 null.</summary>
        private static string? WorkOf(ScenarioPlan plan) =>
            plan.Scenario.Prep?.For(plan.Mode) ?? plan.Visible.Select(index => plan.Scenario.Steps[index].Do?.For(plan.Mode)).FirstOrDefault(work => work is not null);

        private int List(Profile profile)
        {
            _output.WriteLine(profile.Name);
            if(profile.EffectiveBindingRevision is string binding){_output.WriteLine("profileRevision: "+ProfileRevision(profile));_output.WriteLine("effectiveBindingRevision: "+binding);}
            foreach (TestMode mode in profile.Modes)
            {
                _output.WriteLine($"\n{mode.Id} · {mode.Name}{(mode.Caution is null ? string.Empty : " · 실제 설비에 보내므로 명령줄로 시험하지 않음")}");
                foreach (Scenario scenario in profile.ScenariosOf(mode))
                {
                    var plan = new ScenarioPlan(profile, mode, scenario);
                    string[] notes = mode.Caution is not null ? Array.Empty<string>() :
                    (WorkOf(plan) is null ? Array.Empty<string>() : new[] { "사람이 할 일이 있음(--prepared)" }).Concat(plan.Visible.Any(index => plan.KindOf(index) == StepKind.Manual) ? new[] { "사람이 볼 단계가 있어 OK가 되지 않음" } : Array.Empty<string>()).ToArray();
                    _output.WriteLine($"  {scenario.Id} {scenario.Name}{(notes.Length == 0 ? string.Empty : $" · {string.Join(" · ", notes)}")}");
                }
            }

            return AllPassed;
        }

        /// <summary>스크립트가 읽을 결과와 사람이 읽을 보고서를 쓴다. 쓰지 못하면 까닭을 돌려준다.</summary>
        private static string? WriteResult(RunSession session, List<(Scenario Scenario, RunRecord? Run, string? Why)> ends, int code, string folder)
        {
            try
            {
                File.WriteAllText(Path.Combine(folder, "report.html"), ResultReport.Html(session, ResultFilter.All), Utf8);
                // 다른 파일을 다 쓴 뒤에 쓴다. 이 파일이 있으면 끝까지 시험한 것이다.
                File.WriteAllText(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(new
                {
                    Schema = RunBook.ResultSchema, Profile = session.Profile.Id, Mode = session.Mode.Id, Tester = TesterVersion.Current, StartedAt = session.CreatedAt,
                    ExitCode = code, Record = Path.GetFileName(session.File), Report = "report.html",
                    Scenarios = ends.Select(end => new
                    {
                        end.Scenario.Id, end.Scenario.Name, Result = CodeOf(end.Run?.Verdict),
                        Seconds = end.Run is RunRecord run ? Math.Round(run.Steps.Select(step => step.Time).DefaultIfEmpty(0).Max(), 3) : (double?)null,
                        Why = end.Why ?? end.Run?.Steps.FirstOrDefault(step => ResultTable.VerdictOf(step.Result) == end.Run.Verdict && step.Why is not null)?.Why,
                    }),
                }, Json), Utf8);
                return null;
            }
            catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
            {
                return $"결과를 저장하지 못했습니다. {wrong.Message}";
            }
        }

        /// <summary>종료 코드. 시험하지 않은 시나리오는 null로 준다.</summary>
        internal static int CodeOf(IReadOnlyList<RunRecord?> runs) =>
            runs.Any(run => run?.Verdict == RunVerdict.Fail) ? SomeFailed
            : runs.All(run => run?.Verdict == RunVerdict.Pass) ? AllPassed
            : runs.All(run => run?.Verdict is RunVerdict.Pass or RunVerdict.Unchecked && IsPassedOrForPerson(run)) ? PersonLeft
            : SomeOpen;

        /// <summary>자동으로 볼 것을 확인하지 못한 단계가 있으면 사람이 볼 것만 남은 것이 아니다.</summary>
        private static bool IsPassedOrForPerson(RunRecord run) => run.Steps.All(step => step.Result != StepResult.Unchecked || run.Plan.KindOf(step.Index) == StepKind.Manual);

        private static string CodeOf(RunVerdict? verdict) => verdict switch
        {
            RunVerdict.Pass => "pass",
            RunVerdict.Fail => "fail",
            RunVerdict.Unchecked => "unchecked",
            RunVerdict.Stopped => "stopped",
            _ => "not-run",
        };

        private int Refuse(string why)
        {
            _error.WriteLine(why);
            return Failed;
        }

        /// <summary>연결 기록. 적지 못해도 시험은 이어 간다.</summary>
        private sealed class LogFile : IDisposable
        {
            private readonly string _path;

            public LogFile(string path)
            {
                _path = path;
            }

            private StreamWriter? _file;

            public string? Problem { get; private set; }

            public void Add(LinkLogEntry entry)
            {
                if (Problem is not null) return;
                try
                {
                    _file ??= new StreamWriter(_path, append: false, Utf8) { AutoFlush = true };
                    _file.WriteLine($"{entry.At.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}\t{entry.Who}\t{entry.Text.ReplaceLineEndings(" ")}");
                }
                catch (Exception wrong) when (wrong is IOException or UnauthorizedAccessException)
                {
                    Problem = wrong.Message;
                }
            }

            public void Dispose() => _file?.Dispose();
        }
    }
}
