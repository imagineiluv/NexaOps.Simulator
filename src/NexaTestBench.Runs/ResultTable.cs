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
    /// <summary>결과 표를 거르는 기준. 시나리오의 마지막 결과로 거른다.</summary>
    public enum ResultFilter
    {
        All,
        Fail,
        Unchecked,
        Stopped,
        NotRun,
        Pass,
    }

    /// <summary>판정 항목: 자동이나 사람이 판정한 단계와, 판정하기 전에 멈춘 단계.</summary>
    /// <param name="Round">몇 번째 시험인지. 0부터 센다.</param>
    /// <param name="Position">보이는 단계 가운데 몇 번째인지. 1부터 센다.</param>
    public sealed record ResultItem(RunRecord Run, int Round, int Position, StepRecord Record)
    {
        public ScenarioPlan Plan => Run.Plan;
        public int Index => Record.Index;
        public Step Step => Plan.Scenario.Steps[Index];
        public StepKind Kind => Plan.KindOf(Index);
        public StepResult Result => Record.Result;
        public StepLimit? Limit => Plan.LimitOf(Index);

        /// <summary>확인할 것. 판정하는 단계에만 있다.</summary>
        public string Want => ResultTable.WantOf(Step, Kind, Record);

        /// <summary>실제로 받거나 본 것.</summary>
        public string Got => ResultTable.GotOf(Step, Kind, Record);

        /// <summary>"0.4 / 3초"처럼 쓴 시간과 제한 시간. 재지 않았으면 빈 글자.</summary>
        public string Used => Limit is StepLimit limit && Record.Used is double used
            ? $"{used.ToString("F1", CultureInfo.InvariantCulture)} / {ResultTable.Plain(limit.Seconds)}초" : string.Empty;
    }

    /// <summary>결과 표의 시나리오 한 줄과 그 아래에 묶은 판정 항목.</summary>
    /// <param name="Judged">마지막 시험의 판정 항목.</param>
    /// <param name="Items">거른 대로 보일 판정 항목. NG로 거르면 앞 회차의 NG도 담는다.</param>
    /// <param name="Past">NG로 거를 때, 앞서 NG였다가 다시 시험해 NG가 아니게 된 시나리오.</param>
    public sealed record ResultRow(Scenario Scenario, IReadOnlyList<RunRecord> Runs, IReadOnlyList<ResultItem> Judged, IReadOnlyList<ResultItem> Items, bool Past)
    {
        public RunRecord? Last => Runs.Count > 0 ? Runs[^1] : null;

        /// <summary>마지막 시험의 결과. 시험하지 않았으면 null.</summary>
        public RunVerdict? Verdict => Last?.Verdict;

        public int Failed => Runs.Count(run => run.Verdict == RunVerdict.Fail);

        /// <summary>두 번 이상 시험했으면 "2회 시험 · NG 1회".</summary>
        public string Again => Runs.Count > 1 ? $"{Runs.Count}회 시험{(Failed > 0 ? $" · NG {Failed}회" : string.Empty)}" : string.Empty;

        /// <summary>제한 시간을 넘긴 기다림. 판정에는 넣지 않는다.</summary>
        public IReadOnlyList<string> Slow => Last is RunRecord last
            ? last.Plan.Visible.Select((index, position) => (Record: last.Of(index), Position: position + 1)).Where(step => step.Record?.Slow == true).Select(step => $"{step.Position}단계 {step.Record!.Mark}").ToArray()
            : Array.Empty<string>();

        /// <summary>걸러서 감춘 판정 항목의 개수. 거른 줄만 보고 전부라고 여기지 않게 한다.</summary>
        public IReadOnlyList<string> Hidden => new[] { (StepResult.Pass, "OK"), (StepResult.Unchecked, "확인 못 함") }
            .Select(pair => (pair.Item2, Count: Judged.Count(item => item.Result == pair.Item1 && !Items.Contains(item))))
            .Where(pair => pair.Count > 0).Select(pair => $"{pair.Item1} {pair.Count}단계").ToArray();

        /// <summary>내용 칸의 둘째 줄.</summary>
        public string More => string.Join(" · ", new[] { Again }.Concat(Slow).Concat(Hidden).Where(text => text.Length > 0));

        /// <summary>OK가 아닌 시나리오를 접었을 때 보일 첫 문제. 없으면 null.</summary>
        public string? Trouble => Verdict is RunVerdict verdict and not RunVerdict.Pass && Judged.FirstOrDefault(item => ResultTable.VerdictOf(item.Result) == verdict) is ResultItem first
            ? first.Record.Missed || first.Record.Late ? $"{first.Position}단계 {StepText.NameOf(first.Step, first.Plan.Profile)} · {first.Record.Mark}"
            : $"{first.Position}단계 · {(verdict == RunVerdict.Unchecked ? $"확인 못 함: {first.Want}" : first.Got)}" : null;
    }

    /// <summary>같은 시나리오를 여러 번 시험했을 때 단계 하나에 걸린 시간. 오지 않아 재지 못한 것은 시간에 넣지 않는다.</summary>
    /// <param name="Position">보이는 단계 가운데 몇 번째인지. 1부터 센다.</param>
    /// <param name="Count">시간을 잰 횟수. 0이면 시간은 뜻이 없다.</param>
    /// <param name="Failed">이 단계가 NG였던 횟수.</param>
    public sealed record StepTimes(int Position, Step Step, int Count, double Min, double Average, double Max, double? Limit, int Failed)
    {
        /// <summary>"NG 1번 · 평균 0.50초"</summary>
        public string Head => string.Join(" · ", new[] { Failed > 0 ? $"NG {Failed}번" : null, Count > 0 ? $"평균 {ResultTable.Fine(Average)}초" : null }.OfType<string>());

        /// <summary>"최소 0.20초 · 최대 0.90초 · 제한 3초 · 10번 잼"</summary>
        public string Rest => string.Join(" · ", new[]
        {
            Count > 0 ? $"최소 {ResultTable.Fine(Min)}초 · 최대 {ResultTable.Fine(Max)}초" : null, Limit is double limit ? $"제한 {ResultTable.Plain(limit)}초" : null,
            Count > 0 ? $"{Count}번 잼" : null,
        }.OfType<string>());
    }

    /// <summary>기록 하나의 시나리오별 결과 개수와 전체 결과.</summary>
    public sealed record ResultTally(int Pass, int Fail, int Unchecked, int Stopped, int NotRun, int Total)
    {
        /// <summary>모두 OK면 OK, 하나라도 NG면 NG. 그 밖에는 null이며 시험이 남은 것이다.</summary>
        public RunVerdict? Overall => Fail > 0 ? RunVerdict.Fail : Total > 0 && Pass == Total ? RunVerdict.Pass : null;

        public string OverallText => Overall is RunVerdict verdict ? StepText.Of(verdict) : "시험이 남음";

        public string Text => string.Join(" · ", new[]
        {
            $"OK {Pass} / {Total}", Fail > 0 ? $"NG {Fail}" : null, Unchecked > 0 ? $"확인 필요 {Unchecked}" : null,
            Stopped > 0 ? $"중단 {Stopped}" : null, NotRun > 0 ? $"미실행 {NotRun}" : null,
        }.OfType<string>());

        public int CountOf(ResultFilter filter) => filter switch
        {
            ResultFilter.All => Total,
            ResultFilter.Fail => Fail,
            ResultFilter.Unchecked => Unchecked,
            ResultFilter.Stopped => Stopped,
            ResultFilter.NotRun => NotRun,
            _ => Pass,
        };
    }

    /// <summary>시나리오 하나를 시험한 단계의 개수. 멈춘 단계는 시작은 했으므로 미실행과 나눠 센다.</summary>
    public sealed record StepCount(int Auto, int Manual, int Unchecked, int Rest, int Stopped, int NotRun);

    /// <summary>시험 기록을 결과 표, 보고서, CSV로 보이는 규칙.</summary>
    public static class ResultTable
    {
        public const string PastTitle = "앞서 NG였다가 다시 시험한 시나리오";

        public static IReadOnlyList<ResultFilter> Filters { get; } = ((ResultFilter[])Enum.GetValues(typeof(ResultFilter)));

        public static IReadOnlyList<string> CsvHeaders { get; } =
            new[] { "시나리오", "시나리오 이름", "마지막 결과", "회차", "단계", "내용", "확인할 것", "실제", "판정 방법", "단계 결과", "시각(초)", "쓴 시간(초)", "제한 시간(초)", "비고" };

        public static string NameOf(ResultFilter filter) => filter switch
        {
            ResultFilter.All => "전체",
            ResultFilter.Fail => "NG",
            ResultFilter.Unchecked => "확인 필요",
            ResultFilter.Stopped => "중단",
            ResultFilter.NotRun => "미실행",
            _ => "OK",
        };

        public static string NameOf(RunVerdict? verdict) => verdict is RunVerdict known ? StepText.Of(known) : "미실행";

        /// <summary>판정 항목의 결과를 시나리오의 결과와 같은 말로 바꾼다.</summary>
        public static RunVerdict? VerdictOf(StepResult result) => result switch
        {
            StepResult.Pass => RunVerdict.Pass,
            StepResult.Fail => RunVerdict.Fail,
            StepResult.Unchecked => RunVerdict.Unchecked,
            StepResult.Stopped => RunVerdict.Stopped,
            _ => null,
        };

        public static bool Matches(RunVerdict? verdict, ResultFilter filter) => filter switch
        {
            ResultFilter.All => true,
            ResultFilter.NotRun => verdict is null,
            ResultFilter.Fail => verdict == RunVerdict.Fail,
            ResultFilter.Unchecked => verdict == RunVerdict.Unchecked,
            ResultFilter.Stopped => verdict == RunVerdict.Stopped,
            _ => verdict == RunVerdict.Pass,
        };

        /// <summary>NG, 확인 필요, 중단으로 거르면 해당하는 판정 항목을 펼쳐서 보인다.</summary>
        public static bool OpensFirst(ResultFilter filter) => filter is ResultFilter.Fail or ResultFilter.Unchecked or ResultFilter.Stopped;

        public static ResultTally TallyOf(RunSession session)
        {
            RunVerdict?[] verdicts = session.Scenarios.Select(scenario => session.LastOf(scenario)?.Verdict).ToArray();
            return new(verdicts.Count(verdict => verdict == RunVerdict.Pass), verdicts.Count(verdict => verdict == RunVerdict.Fail),
                verdicts.Count(verdict => verdict == RunVerdict.Unchecked), verdicts.Count(verdict => verdict == RunVerdict.Stopped),
                verdicts.Count(verdict => verdict is null), verdicts.Length);
        }

        /// <summary>거를 수 있는지 알려 준다. NG는 앞서 NG였던 시나리오만 있어도 거를 수 있다.</summary>
        public static bool Offers(RunSession session, ResultFilter filter) =>
            filter == ResultFilter.All || TallyOf(session).CountOf(filter) > 0 || (filter == ResultFilter.Fail && RowsOf(session, filter).Count > 0);

        /// <summary>시험 한 번의 판정 항목.</summary>
        public static IReadOnlyList<ResultItem> ItemsOf(RunRecord run, int round) =>
            run.Plan.Visible.Select((index, position) => (Record: run.Of(index), Position: position + 1))
                .Where(step => step.Record is { Result: not StepResult.Done })
                .Select(step => new ResultItem(run, round, step.Position, step.Record!)).ToArray();

        public static IReadOnlyList<ResultRow> RowsOf(RunSession session, ResultFilter filter)
        {
            var rows = session.Scenarios.Select(scenario =>
            {
                IReadOnlyList<RunRecord> runs = session.RunsOf(scenario);
                IReadOnlyList<ResultItem>[] each = runs.Select((run, round) => ItemsOf(run, round)).ToArray();
                IReadOnlyList<ResultItem> judged = each.Length > 0 ? each[^1] : Array.Empty<ResultItem>();
                RunVerdict? verdict = runs.Count > 0 ? runs[^1].Verdict : null;
                bool past = filter == ResultFilter.Fail && verdict != RunVerdict.Fail && runs.Any(run => run.Verdict == RunVerdict.Fail);
                IReadOnlyList<ResultItem> items = filter switch
                {
                    ResultFilter.Fail => each.SelectMany(round => round).Where(item => item.Result == StepResult.Fail).ToArray(),
                    ResultFilter.Unchecked => judged.Where(item => item.Result == StepResult.Unchecked).ToArray(),
                    ResultFilter.Stopped => judged.Where(item => item.Result == StepResult.Stopped).ToArray(),
                    _ => judged,
                };
                return new ResultRow(scenario, runs, judged, items, past);
            }).ToList();
            return rows.Where(row => Matches(row.Verdict, filter)).Concat(rows.Where(row => row.Past)).ToArray();
        }

        /// <summary>"NG 시나리오 2개와 앞서 NG였던 시나리오 1개"처럼 거른 결과에 담긴 것.</summary>
        public static string ScopeOf(RunSession session, ResultFilter filter)
        {
            IReadOnlyList<ResultRow> rows = RowsOf(session, filter);
            int past = rows.Count(row => row.Past), now = rows.Count - past;
            return string.Join("와 ", new[] { now > 0 ? $"{NameOf(filter)} 시나리오 {now}개" : null, past > 0 ? $"앞서 NG였던 시나리오 {past}개" : null }.OfType<string>());
        }

        /// <summary>여러 번 시험한 시나리오의 단계별 시간. 시간을 쟀거나 NG였던 단계만 담고, 한 번만 시험했으면 비어 있다.</summary>
        public static IReadOnlyList<StepTimes> TimesOf(IReadOnlyList<RunRecord> runs)
        {
            if (runs.Count < 2) return Array.Empty<StepTimes>();
            ScenarioPlan plan = runs[0].Plan;
            var times = new List<StepTimes>();
            for (int position = 0; position < plan.Visible.Count; position++)
            {
                int index = plan.Visible[position];
                StepRecord[] records = runs.Select(run => run.Of(index)).OfType<StepRecord>().ToArray();
                double[] used = records.Where(record => !record.Missed && record.Result != StepResult.Stopped).Select(record => record.Used).OfType<double>().ToArray();
                int failed = records.Count(record => record.Result == StepResult.Fail);
                if (used.Length == 0 && failed == 0) continue;
                (double min, double average, double max) = used.Length > 0 ? (used.Min(), used.Average(), used.Max()) : default;
                times.Add(new(position + 1, plan.Scenario.Steps[index], used.Length, min, average, max, plan.LimitOf(index)?.Seconds, failed));
            }

            return times;
        }

        public static StepCount CountOf(RunRecord run)
        {
            int auto = 0, manual = 0, open = 0, rest = 0, stopped = 0, none = 0;
            foreach (int index in run.Plan.Visible)
            {
                StepKind kind = run.Plan.KindOf(index);
                switch (run.Of(index)?.Result)
                {
                    case null: none++; break;
                    case StepResult.Stopped: stopped++; break;
                    case StepResult.Unchecked: open++; break;
                    case not null when kind == StepKind.Auto: auto++; break;
                    case not null when kind == StepKind.Manual: manual++; break;
                    default: rest++; break;
                }
            }

            return new(auto, manual, open, rest, stopped, none);
        }

        /// <summary>시험이 걸린 시간: 마지막으로 시험한 단계의 시각.</summary>
        public static string SpanOf(RunRecord run) => Seconds(LengthOf(run));

        public static double LengthOf(RunRecord run) => run.Steps.Select(step => step.Time).DefaultIfEmpty(0).Max();

        public static string Seconds(double time) => time.ToString("F1", CultureInfo.InvariantCulture) + "초";

        /// <summary>느려지는 것을 견줄 수 있게 0.01초까지 적은 시간.</summary>
        public static string Fine(double time) => time.ToString("F2", CultureInfo.InvariantCulture);

        public static string Plain(double number) => number.ToString("0.###", CultureInfo.InvariantCulture);

        public static string ValueOf(string? value) => value is null ? "값 기록 없음" : value.Length == 0 ? "빈 값 (\"\")" : value;

        public static string CheckStateOf(ValueState state) => state switch
        {
            ValueState.Same => "일치",
            ValueState.Different => "다름",
            ValueState.Taken => "받은 값 사용 (고정값 비교 안 함)",
            _ => "확인 못 함",
        };

        public static string WantOf(Step step, StepKind kind, StepRecord? record = null) =>
            kind == StepKind.Send ? string.Empty : record != null && record.Checks.Count > 0
                ? string.Join(" · ", record.Checks.Select(check => $"{check.Name} {ValueOf(check.Expected)}{(check.State == ValueState.Taken ? " (고정값 비교 안 함)" : string.Empty)}"))
                : kind switch
                {
                    StepKind.Auto => step.Expect ?? string.Empty,
                    StepKind.Manual => step.Ask ?? step.Expect ?? string.Empty,
                    _ => string.Empty,
                };

        public static string GotOf(Step step, StepKind kind, StepRecord record)
        {
            if (record.Checks.Count > 0)
            {
                string actual = string.Join(" · ", record.Checks.Select(check => $"{check.Name} {ValueOf(check.Actual)}"));
                if (record.Result == StepResult.Done && kind == StepKind.Send) return "쓰기 후 읽어 확인한 값: " + actual;
                return record.Late || record.Missed
                    ? actual + " · " + (record.Why ?? record.Mark ?? "시간 내 확인 못 함").TrimEnd('.')
                    : actual;
            }
            if (record.Late) return (record.Why ?? record.Mark ?? "늦게 옴").TrimEnd('.');
            if (record.Result == StepResult.Pass)
                return kind == StepKind.Manual || step.At is not null ? "확인 · 실제 값 기록 없음" : "수신/상태 확인 · 비교 값 기록 없음";
            return record.Note ?? record.Mark ?? (record.Result == StepResult.Done ? "판정 안 함 · 실제 값 기록 없음" : ResultTextOf(record.Result, kind));
        }
        /// <summary>단계 결과를 CSV와 보고서에 적는 말.</summary>
        public static string ResultTextOf(StepResult result, StepKind kind) => result switch
        {
            StepResult.Pass => "OK",
            StepResult.Fail => "NG",
            StepResult.Unchecked => "확인 못 함",
            StepResult.Stopped => "중단",
            _ => kind == StepKind.Send ? "보냄" : "판정 안 함",
        };

        public static string DirectionOf(Step step, Profile profile) => step.At is not null
            ? profile.NameOf(step.At)
            : $"{profile.NameOf(step.From!)} {(step.Both ? "↔" : "→")} {profile.NameOf(step.To!)}";

        /// <summary>실제로 주고받은 것만 적은 통신 기록. 받지 못했거나 보내다 멈춘 것은 그렇게 적는다.</summary>
        public static IReadOnlyList<string> TalkOf(RunRecord run) =>
            run.Steps.Select(record => (Record: record, Step: run.Plan.Scenario.Steps[record.Index], Kind: run.Plan.KindOf(record.Index)))
                .Where(step => step.Step.At is null && (step.Kind == StepKind.Auto || (step.Kind == StepKind.Send && (step.Step.Message ?? step.Step.Signal ?? step.Step.PlcItem) is not null)))
                .Select(step => $"{run.StartedAt.AddSeconds(step.Record.Time).ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {LineOf(step.Step, step.Kind, step.Record)}").ToArray();

        private static string LineOf(Step step, StepKind kind, StepRecord record)
        {
            string what = (step.Message ?? step.Signal ?? step.PlcItem ?? step.Label ?? string.Empty) + (step.Signal is not null ? step.On == true ? " ON" : " OFF" : step.PlcItem is not null ? " = " + step.PlcValue : string.Empty);
            string? mark = record.Mark == "중지함" ? "시험 중지" : record.Mark;
            if (record.Result == StepResult.Stopped) return $"{(kind == StepKind.Auto ? "받지 못함" : "보내는 중에 멈춤")} {what} ({mark})";
            if (record.Missed) return $"받지 못함 {what} ({mark})";
            if (record.Late) return $"늦게 받음 {what} ({record.Why?.TrimEnd('.')})";
            string size = record.Content?.Rows is { } rows && rows.FirstOrDefault(row => row.Key == "구분").Value is string direction && rows.FirstOrDefault(row => row.Key == "전체 길이").Value is string length
                ? $" {direction} {length}" : string.Empty;
            return $"{(kind == StepKind.Auto ? "받음" : "보냄")} {what}{size}";
        }

        /// <summary>CSV의 줄. 전체는 모든 회차의 모든 단계를, 거른 것은 화면에 보이는 판정 항목을 같은 열로 적는다.</summary>
        public static IReadOnlyList<IReadOnlyList<string?>> CsvRows(RunSession session, ResultFilter filter)
        {
            var rows = new List<IReadOnlyList<string?>>();
            foreach (ResultRow row in RowsOf(session, filter))
            {
                string[] head = new[] { row.Scenario.Id, row.Scenario.Name, NameOf(row.Verdict) };
                if (row.Last is null) rows.Add(head);
                else if (filter == ResultFilter.All)
                {
                    for (int round = 0; round < row.Runs.Count; round++)
                    {
                        RunRecord run = row.Runs[round];
                        for (int position = 0; position < run.Plan.Visible.Count; position++) rows.Add(CsvRow(head, run, round, position + 1, run.Plan.Visible[position]));
                    }
                }
                else
                {
                    foreach (ResultItem item in row.Items) rows.Add(CsvRow(head, item.Run, item.Round, item.Position, item.Index));
                }
            }

            return rows;
        }

        private static string?[] CsvRow(string[] head, RunRecord run, int round, int position, int index)
        {
            Step step = run.Plan.Scenario.Steps[index];
            StepKind kind = run.Plan.KindOf(index);
            StepRecord? record = run.Of(index);
            string number(double? value) => value is double known ? Plain(known) : string.Empty;
            return
            head.Concat(new string?[] { (round + 1).ToString(CultureInfo.InvariantCulture), position.ToString(CultureInfo.InvariantCulture), StepText.NameOf(step, run.Plan.Profile), WantOf(step, kind, record), record is not null ? GotOf(step, kind, record) : string.Empty, StepText.KindOf(step, kind, run.Plan.Mode), record is null ? "미실행" : ResultTextOf(record.Result, kind), number(record?.Time), number(record?.Used), number(run.Plan.LimitOf(index)?.Seconds), record?.Why }).ToArray();
        }

        /// <summary>보고서와 CSV의 파일 이름. 거른 것이면 거른 기준을 넣는다.</summary>
        public static string FileNameOf(RunSession session, ResultFilter filter, string extension) =>
            $"{RunBook.Safe(session.Profile.Id)}-{RunBook.Safe(session.Mode.Id)}{(filter == ResultFilter.All ? string.Empty : "-" + NameOf(filter).Replace(" ", string.Empty, StringComparison.Ordinal))}" +
            $"-{session.CreatedAt.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture)}{(session.Twin > 1 ? $"-{session.Twin}" : string.Empty)}.{extension}";
    }
}
