using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>시험 기록을 인쇄할 수 있는 HTML 보고서 하나로 만든다. 결과 표에서 거른 그대로 담는다.</summary>
    /// <remarks>일부만 담았으면 제목과 첫 줄에 그 사실을 적고 서명란을 뺀다. 일부만 보고 전체를 승인하는 일을 막기 위해서다.</remarks>
    public static class ResultReport
    {
        internal const string Style = @"body{margin:0;background:#fff;color:#14171a;font:14px/20px ""Malgun Gothic"",""Apple SD Gothic Neo"",""Noto Sans KR"",sans-serif;font-variant-numeric:tabular-nums;word-break:keep-all;overflow-wrap:anywhere}
.paper{max-width:860px;margin:auto;padding:40px 48px}
h1{font-size:20px;line-height:28px;margin:0 0 16px}
h2{font-size:16px;line-height:24px;margin:32px 0 8px}
dl{display:grid;grid-template-columns:minmax(80px,auto) minmax(0,1fr);margin:0}
dt,dd{margin:0;padding:8px 0;border-top:1px solid #dfdfda}
dt{color:#565c64;padding-right:16px;white-space:nowrap}
table{width:100%;border-collapse:collapse;text-align:left}
th{height:32px;padding:0 16px 0 0;border-bottom:1px solid #c9cbc6;font-size:12px;font-weight:400;color:#565c64;white-space:nowrap}
td{padding:6px 16px 6px 0;border-bottom:1px solid #dfdfda;vertical-align:top}
th:first-child,tr:not(.grp) td:first-child{padding-left:8px}
.rep{table-layout:fixed}.rep th:nth-child(1){width:212px}.rep th:nth-child(3){width:128px}.rep th:nth-child(4){width:48px}.rep th:nth-child(5){width:96px}.rep th:nth-child(6){width:88px}
.trace th:nth-child(1){width:44px}.trace th:nth-child(2){width:64px}.trace th:nth-child(3){width:232px}.trace th:nth-child(5){width:96px}.trace td:first-child{color:#565c64}
.times th:not(:first-child),.times td:not(:first-child){width:64px;white-space:nowrap}
.grp td{border-top:1px solid #c9cbc6;background:#f7f7f4}.grp td:first-child{padding-left:8px}
.cmp tr td:first-child,.open tr:not(.grp) td:first-child{padding-left:0}.cmp th:first-child,.open th:first-child{padding-left:0}.open th:last-child{width:36%}
.raw th:nth-child(1){width:44px}.raw th:nth-child(2){width:232px}.raw th:nth-child(3){width:112px}.raw td.no{color:#565c64}.raw tr:not(.grp) td.piece{padding-left:0}.raw code{white-space:pre-wrap}
.step{display:flex}.step>span{flex:none;width:28px;color:#565c64}
small.id{display:inline-block;width:52px;font:12px Consolas,""D2Coding"",monospace;color:#565c64}
.num{font-size:12px;color:#565c64;white-space:nowrap}
.quiet{color:#565c64}.warn{color:#b45309}.fail{color:#c81e1e}
.st,.verdict{display:inline-flex;align-items:center;gap:6px;white-space:nowrap}.verdict{font-weight:600}
.st svg,.verdict svg{width:14px;height:14px;flex:none;fill:none;stroke:currentColor;stroke-width:1.5;stroke-linecap:round;stroke-linejoin:round}
.scope{margin:0 0 16px;font-weight:600}
.part{margin:8px 0 4px;font-size:12px;line-height:16px;color:#565c64}
code{font:13px Consolas,""D2Coding"",monospace}
.signs{display:grid;grid-template-columns:1fr 1fr;gap:24px;margin-top:40px}
.signs div{height:72px;border-top:1px solid #14171a;padding-top:8px;color:#565c64}
@media print{.paper{padding:0}}";

        private static readonly Dictionary<string, string> Shapes = new()
        {
            ["ok"] = "M2 7.5 5.5 11 12 3.5",
            ["warn"] = "M7 1.5 13 12.5H1ZM7 5.5v3.5",
            ["fail"] = "M4.5 1h5L13 4.5v5L9.5 13h-5L1 9.5v-5ZM5 5l4 4M9 5 5 9",
            ["off"] = "M3 7h8",
        };

        public static string TitleOf(ResultFilter filter) => "시나리오 시험 보고서" + (filter == ResultFilter.All ? string.Empty : $" · {ResultTable.NameOf(filter)}만");

        public static string Html(RunSession session, ResultFilter filter)
        {
            (Profile profile, TestMode mode) = (session.Profile, session.Mode);
            bool part = filter != ResultFilter.All;
            ResultTally tally = ResultTable.TallyOf(session);
            IReadOnlyList<ResultRow> rows = ResultTable.RowsOf(session, filter);
            ResultRow[] now = rows.Where(row => !row.Past).ToArray(), past = rows.Where(row => row.Past).ToArray();
            string title = TitleOf(filter);
            var html = new StringBuilder();
            html.Append($"<!DOCTYPE html>\n<html lang=\"ko\">\n<meta charset=\"utf-8\">\n<title>{E(title)}</title>\n<style>\n{Style}\n</style>\n<body>\n<article class=\"paper\">\n<h1>{E(title)}</h1>\n");
            if (part) html.Append($"<p class=\"scope\">{E(ResultTable.ScopeOf(session, filter))}만 담았습니다. 전체 시나리오는 {tally.Total}개입니다.</p>\n");

            html.Append("<dl>\n");
            Info(html, "프로그램", profile.Name + (profile.Version is { Length: > 0 } version ? $" · 프로필 {version}" : string.Empty));
            Info(html, "시험 방식", $"{mode.Name} · 시험 대상 {string.Join(", ", mode.Target.Select(profile.NameOf))}");
            var evidence = EvidenceReport.Capture(session,filter,includeDetails:false);
            Info(html, "단계 실행", EvidenceWorkbook.CoverageText(evidence.Nodes));
            Info(html, "실패 횟수 (재시험 포함)", evidence.FailedAttempts.ToString(CultureInfo.InvariantCulture));
            Info(html, "재시험 횟수", evidence.Retests.ToString(CultureInfo.InvariantCulture));
            Info(html, "설비 번호", session.Equipment);
            Info(html, "시험자", session.Tester);
            Info(html, "시험 일시", session.CreatedAt.ToString("yyyy년 M월 d일 HH:mm", CultureInfo.InvariantCulture));
            string[] versions = session.Runs.Select(run => run.Version).OfType<string>().Distinct().ToArray();
            if (versions.Length > 0) Info(html, "테스터 버전", string.Join(", ", versions) + (session.Runs.Any(run => run.Version is null) ? " (일부 시험은 버전 기록 없음)" : string.Empty));
            string[] links = session.Runs.SelectMany(run => run.Links).Distinct().ToArray();
            if (links.Length > 0) html.Append($"<dt>연결 설정</dt><dd>{string.Concat(links.Select(link => $"<div>{E(link)}</div>"))}</dd>\n");
            else Info(html, "연결 설정", string.Empty);
            if (session.Imported) Info(html, "기록", "다른 곳에서 시험해 가져온 기록");
            if (session.Memo.Length > 0) Info(html, "메모", session.Memo);
            html.Append("</dl>\n");
            if (profile.FlowLocalOnly)
            {
                html.Append("<h2>분기 / 반복에서 펼친 단계</h2>\n")
                    .Append("<p class=\"part\">선택한 경로의 단계만 실행 대상입니다. 미선택과 숨김 단계에는 OK나 NG 판정이 없습니다.</p>\n")
                    .Append($"<p class=\"part\">원본 확인값(SHA-256): <code>{E(profile.FlowSourceRevision!)}</code></p>\n")
                    .Append("<table><thead><tr><th>단계 ID</th><th>상태</th><th>마지막 시험의 결과</th></tr></thead><tbody>\n");
                RunRecord? latest = session.Runs.LastOrDefault();
                foreach (ScenarioFlowOccurrence occurrence in profile.FlowOccurrences)
                {
                    string result = occurrence.OutputIndex is int index
                        ? latest?.Of(index) is { } done ? Mark(done.Result) : "실행 안 함" : "해당 없음";
                    string state = occurrence.Disposition switch { ScenarioFlowDisposition.Selected => "선택", ScenarioFlowDisposition.NotSelected => "미선택", _ => "숨김" };
                    html.Append($"<tr><td>{E(occurrence.OccurrenceId)}</td><td>{state}</td><td>{result}</td></tr>\n");
                }
                html.Append("</tbody></table>\n");
            }

            html.Append($"<h2>{(part ? "전체 시험의 종합 결과" : "종합 결과")}</h2>\n<p>{Verdict(tally.Overall, tally.OverallText)} · {E(tally.Text)}</p>\n");
            html.Append("<h2>판정 결과</h2>\n");
            if (now.Length > 0) Table(html, now, filter);
            else html.Append($"<p>지금 {E(ResultTable.NameOf(filter))}인 시나리오는 없습니다.</p>\n");
            if (past.Length > 0)
            {
                html.Append($"<h2>{ResultTable.PastTitle}</h2>\n");
                Table(html, past, filter);
            }

            bool has(StepResult result) => rows.Any(row => row.Verdict == ResultTable.VerdictOf(result) || row.Items.Any(item => item.Result == result));
            html.Append("<p class=\"part\">").Append(E(string.Join(" ", new[]
            {
                "시나리오의 결과는 마지막 시험으로 정합니다. 판정 안 함은 테스터가 직접 보냈거나, 기다리기만 했거나, 시험 대상이 관여하지 않은 단계입니다.",
                has(StepResult.Unchecked) ? "확인 필요와 확인 못 함은 OK로 세지 않습니다." : null,
                has(StepResult.Stopped) ? "중단은 시험 대상의 NG로 세지 않습니다." : null,
            }.OfType<string>()))).Append("</p>\n");

            foreach (ResultRow row in now.Where(row => row.Verdict is RunVerdict.Fail or RunVerdict.Stopped)) Trace(html, row);

            Times(html, rows);

            var open = new Dictionary<string, List<string>>();
            foreach (ResultRow row in rows)
            {
                var plan = new ScenarioPlan(profile, mode, row.Scenario);
                for (int position = 0; position < plan.Visible.Count; position++)
                {
                    Step step = row.Scenario.Steps[plan.Visible[position]];
                    if (!StepText.IsUndecided(step) || step.SourceNote is not string note) continue;
                    if (!open.TryGetValue(note, out List<string>? places)) open[note] = places = new List<string>();
                    places.Add($"{row.Scenario.Id} {position + 1}단계");
                }
            }

            if (open.Count > 0)
            {
                html.Append("<h2>기준이 정해지지 않은 항목</h2>\n<table class=\"open\"><thead><tr><th>정할 내용</th><th>시나리오와 단계</th></tr></thead><tbody>\n");
                foreach ((string note, List<string> places) in open) html.Append($"<tr><td>{E(note)}</td><td>{E(string.Join(", ", places))}</td></tr>\n");
                html.Append("</tbody></table>\n");
            }

            if (!part) html.Append("<div class=\"signs\"><div>시험자 서명</div><div>확인자 서명</div></div>\n");
            html.Append("</article>\n</body>\n</html>\n");
            return html.ToString();
        }

        internal static void Info(StringBuilder html, string name, string value) =>
            html.Append($"<dt>{E(name)}</dt><dd{(value.Length == 0 ? " class=\"warn\"" : string.Empty)}>{E(value.Length == 0 ? "미입력" : value)}</dd>\n");

        private static void Table(StringBuilder html, IEnumerable<ResultRow> rows, ResultFilter filter)
        {
            html.Append("<table class=\"rep\"><thead><tr><th>단계</th><th>확인할 것</th><th>실제</th><th>방법</th><th>결과</th><th class=\"num\">걸린 시간</th></tr></thead><tbody>\n");
            foreach (ResultRow row in rows)
            {
                StepCount? count = row.Last is RunRecord last ? ResultTable.CountOf(last) : null;
                string rest = string.Join(" · ", new[] { row.More, count is { Rest: > 0 } ? $"판정 안 함 {count.Rest}단계" : null, count is { NotRun: > 0 } ? $"미실행 {count.NotRun}단계" : null }
                    .Where(text => !string.IsNullOrEmpty(text)));
                html.Append($"<tr class=\"grp\"><td colspan=\"4\"><small class=\"id\">{E(row.Scenario.Id)}</small><b>{E(row.Scenario.Name)}</b>")
                    .Append(rest.Length > 0 ? $"<span class=\"quiet\"> · {E(rest)}</span>" : string.Empty)
                    .Append($"</td><td>{Mark(row.Verdict)}</td><td class=\"num\">{(row.Last is RunRecord run ? ResultTable.SpanOf(run) : "–")}</td></tr>\n");
                foreach (ResultItem item in row.Items)
                {
                    string round = filter == ResultFilter.Fail && row.Runs.Count > 1 ? $"<div class=\"quiet\">{item.Round + 1}회차</div>" : string.Empty;
                    string tone = item.Result switch { StepResult.Fail => "fail", StepResult.Pass => string.Empty, _ => "warn" };
                    html.Append($"<tr><td><div class=\"step\"><span>{item.Position}</span><div>{E(StepText.NameOf(item.Step, item.Plan.Profile))}{round}</div></div></td>")
                        .Append($"<td>{E(item.Want.Length > 0 ? item.Want : "–")}</td><td class=\"{tone}\">{E(item.Got)}</td>")
                        .Append($"<td>{(item.Kind == StepKind.Manual ? "사람" : item.Kind == StepKind.Auto ? "자동" : "–")}</td><td>{Mark(item.Result)}</td><td class=\"num\">{E(item.Used)}</td></tr>\n");
                }
            }

            html.Append("</tbody></table>\n");
        }

        /// <summary>여러 번 시험한 시나리오는 모든 회차에서 단계마다 걸린 시간을 적는다.</summary>
        private static void Times(StringBuilder html, IEnumerable<ResultRow> rows)
        {
            (ResultRow Row, IReadOnlyList<StepTimes> Times)[] all = rows.Select(row => (row, ResultTable.TimesOf(row.Runs))).Where(pair => pair.Item2.Count > 0).Select(item => ((ResultRow Row, IReadOnlyList<StepTimes> Times))item).ToArray();
            if (all.Length == 0) return;
            html.Append("<h2>여러 번 시험한 시나리오의 단계별 시간</h2>\n<table class=\"times\"><thead><tr><th>단계</th><th>최소</th><th>평균</th><th>최대</th><th>제한</th><th>잰 횟수</th><th>NG</th></tr></thead><tbody>\n");
            foreach ((ResultRow row, IReadOnlyList<StepTimes> times) in all)
            {
                html.Append($"<tr class=\"grp\"><td colspan=\"7\"><small class=\"id\">{E(row.Scenario.Id)}</small><b>{E(row.Scenario.Name)}</b><span class=\"quiet\"> · {E(row.Again)}</span></td></tr>\n");
                foreach (StepTimes step in times)
                {
                    string cell(double time) => step.Count > 0 ? ResultTable.Fine(time) + "초" : "–";
                    html.Append($"<tr><td><div class=\"step\"><span>{step.Position}</span><div>{E(StepText.NameOf(step.Step, row.Last!.Plan.Profile))}</div></div></td><td>{cell(step.Min)}</td><td>{cell(step.Average)}</td><td>{cell(step.Max)}</td>")
                        .Append($"<td>{(step.Limit is double limit ? ResultTable.Plain(limit) + "초" : "–")}</td><td>{step.Count}번</td><td{(step.Failed > 0 ? " class=\"fail\"" : string.Empty)}>{(step.Failed > 0 ? $"{step.Failed}번" : "–")}</td></tr>\n");
                }
            }

            html.Append("</tbody></table>\n<p class=\"part\">이 기록의 모든 회차 집계. 오지 않은 것은 시간에서 제외하고 NG로만 집계. 늦게 온 것은 온 때까지의 시간으로 집계.</p>\n");
        }

        /// <summary>멈춘 시나리오는 무엇을 주고받다가 멈췄는지 순서대로 적는다.</summary>
        private static void Trace(StringBuilder html, ResultRow row)
        {
            RunRecord run = row.Last!;
            Profile profile = run.Plan.Profile;
            html.Append($"<h2>{E(row.Scenario.Id)} {E(row.Scenario.Name)}의 진행 순서</h2>\n");
            if (row.Judged.FirstOrDefault(item => item.Record.Checks.Any(check => check.State == ValueState.Different)) is ResultItem bad)
            {
                html.Append("<table class=\"cmp\"><thead><tr><th>항목</th><th>기대</th><th>실제</th></tr></thead><tbody>\n");
                foreach (ValueCheck check in bad.Record.Checks)
                    html.Append($"<tr><td>{E(check.Name)}</td><td><code>{E(ResultTable.ValueOf(check.Expected))}</code></td><td{(check.State == ValueState.Different ? " class=\"fail\"" : string.Empty)}><code>{E(ResultTable.ValueOf(check.Actual))}</code></td></tr>\n");
                html.Append("</tbody></table>\n");
            }

            html.Append("<table class=\"trace\"><thead><tr><th>단계</th><th>시각</th><th>보낸 쪽과 받는 쪽</th><th>내용</th><th>결과</th></tr></thead><tbody>\n");
            for (int position = 0; position < run.Plan.Visible.Count; position++)
            {
                int index = run.Plan.Visible[position];
                if (run.Of(index) is not StepRecord record) continue;
                Step step = run.Plan.Scenario.Steps[index];
                bool stopped = record.Result is StepResult.Fail or StepResult.Stopped && !record.Checks.Any(check => check.State == ValueState.Different);
                string why = stopped || record.Mark == "SKIP" ? $"<div class=\"{(record.Result == StepResult.Fail ? "fail" : "warn")}\">{E(record.Note ?? record.Mark ?? string.Empty)}</div>" : string.Empty;
                html.Append($"<tr><td>{position + 1}</td><td>{ResultTable.Seconds(record.Time)}</td><td>{E(ResultTable.DirectionOf(step, profile))}</td>")
                    .Append($"<td>{E(StepText.NameOf(step, profile))}{why}</td><td>{(record.Result == StepResult.Done ? "<span class=\"quiet\">판정 안 함</span>" : Mark(record.Result))}</td></tr>\n");
            }

            html.Append("</tbody></table>\n");
            Raw(html, run);
            if (run.Others.Count > 0)
                html.Append("<p class=\"part\">그 밖의 메시지. 어느 단계에서도 기다리지 않던 것이라 판정에는 넣지 않았습니다.</p>\n")
                    .AppendJoin("\n", run.Others.Select(other => $"<div><code>{E(other)}</code></div>")).Append('\n');
            if (run.LeftOn.Count > 0) html.Append($"<p class=\"warn\">시험이 끝났을 때 테스터가 켠 신호가 설비에 켜져 있었습니다. {E(string.Join(", ", run.LeftOn))}</p>\n");
        }

        /// <summary>주고받은 원문. 보고서만 받은 사람도 무엇을 잘못 보냈는지 바이트로 확인할 수 있게 한다.</summary>
        private static void Raw(StringBuilder html, RunRecord run)
        {
            var rows = new StringBuilder();
            for (int position = 0; position < run.Plan.Visible.Count; position++)
            {
                int index = run.Plan.Visible[position];
                if (run.Of(index) is not { Content: { Raw: { Count: > 0 } raw } } record) continue;
                Step step = run.Plan.Scenario.Steps[index];
                for (int part = 0; part < raw.Count; part++)
                    rows.Append(part == 0 ? $"<tr><td class=\"no\" rowspan=\"{raw.Count}\">{position + 1}</td><td rowspan=\"{raw.Count}\"{(record.Result == StepResult.Fail ? " class=\"fail\"" : string.Empty)}>{E(ResultTable.DirectionOf(step, run.Plan.Profile))}<br>{E(StepText.NameOf(step, run.Plan.Profile))}</td>" : "<tr>")
                        .Append($"<td class=\"piece\">{E(raw[part].Key)}</td><td><code>{E(raw[part].Value)}</code></td></tr>\n");
            }

            if (rows.Length > 0) html.Append("<p class=\"part\">주고받은 원문</p>\n<table class=\"raw\"><thead><tr><th>단계</th><th>메시지</th><th>부분</th><th>원문</th></tr></thead><tbody>\n").Append(rows).Append("</tbody></table>\n");
        }

        internal static string Mark(RunVerdict? verdict) => verdict switch
        {
            RunVerdict.Pass => Badge("st", "ok", "OK"),
            RunVerdict.Fail => Badge("st fail", "fail", "NG"),
            RunVerdict.Unchecked => Badge("st warn", "warn", "확인 필요"),
            RunVerdict.Stopped => Badge("st warn", "warn", "중단"),
            _ => Badge("st quiet", "off", "미실행"),
        };

        private static string Mark(StepResult result) => result switch
        {
            StepResult.Pass => Badge("st", "ok", "OK"),
            StepResult.Fail => Badge("st fail", "fail", "NG"),
            StepResult.Unchecked => Badge("st warn", "warn", "확인 못 함"),
            _ => Badge("st warn", "warn", "중단"),
        };

        private static string Verdict(RunVerdict? verdict, string text) => verdict switch
        {
            RunVerdict.Pass => Badge("verdict", "ok", text),
            RunVerdict.Fail => Badge("verdict fail", "fail", text),
            _ => Badge("verdict quiet", "off", text),
        };

        private static string Badge(string kind, string shape, string text) =>
            $"<span class=\"{kind}\"><svg viewBox=\"0 0 14 14\" aria-hidden=\"true\"><path d=\"{Shapes[shape]}\"/></svg>{E(text)}</span>";

        /// <summary>HTML에서 뜻이 있는 다섯 글자만 바꾼다. 한글과 가운뎃점은 그대로 두어 파일을 열어도 읽을 수 있게 한다.</summary>
        internal static string E(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&#39;", StringComparison.Ordinal);
    }
}
