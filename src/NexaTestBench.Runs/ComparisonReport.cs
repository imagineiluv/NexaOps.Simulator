using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>시험 기록 두 개를 비교한 것을 HTML 보고서와 CSV로 만든다. 모양은 <see cref="ResultReport"/>와 같다.</summary>
    public static class ComparisonReport
    {
        private const string Title = "시험 기록 비교";

        private const string Style = @".two,.changes{table-layout:fixed}.two th:first-child{width:96px}
.changes th:nth-child(1){width:80px}.changes th:nth-child(2){width:232px}.changes th:nth-child(3),.changes th:nth-child(4){width:80px}.changes td:nth-child(1){white-space:nowrap}";

        public static IReadOnlyList<string> CsvHeaders { get; } = new[] { "변화", "시나리오", "시나리오 이름", "앞 결과", "뒤 결과", "참고", "앞 기록", "뒤 기록" };

        public static IReadOnlyList<IReadOnlyList<string?>> CsvRows(SessionComparison comparison) => comparison.Changes.Select(change => new string?[]
        {
            SessionComparison.NameOf(change.Kind), change.Id, change.Name, ResultTable.NameOf(change.Before), ResultTable.NameOf(change.Now),
            string.Join(" / ", change.Notes), comparison.Before.FullName, comparison.Now.FullName,
        }).ToArray();

        /// <summary>파일 이름. 두 기록을 만든 때를 앞뒤 차례로 넣는다.</summary>
        public static string FileNameOf(SessionComparison comparison, string extension)
        {
            static string When(RunSession session) => session.CreatedAt.ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture) + (session.Twin > 1 ? $"({session.Twin})" : string.Empty);
            return $"{RunBook.Safe(comparison.Now.Profile.Id)}-{RunBook.Safe(comparison.Now.Mode.Id)}-비교-{When(comparison.Before)}-{When(comparison.Now)}.{extension}";
        }

        public static string Html(SessionComparison comparison)
        {
            (RunSession before, RunSession now) = (comparison.Before, comparison.Now);
            var html = new StringBuilder();
            static string Cell(string value) => value.Length == 0 ? "<td class=\"warn\">미입력</td>" : $"<td>{ResultReport.E(value)}</td>";
            void Row(string name, Func<RunSession, string> value) => html.Append($"<tr><td class=\"quiet\">{name}</td>{Cell(value(before))}{Cell(value(now))}</tr>\n");

            html.Append($"<!DOCTYPE html>\n<html lang=\"ko\">\n<meta charset=\"utf-8\">\n<title>{Title}</title>\n<style>\n{ResultReport.Style}\n{Style}\n</style>\n<body>\n<article class=\"paper\">\n<h1>{Title}</h1>\n<dl>\n");
            ResultReport.Info(html, "프로그램", now.Profile.Name);
            ResultReport.Info(html, "시험 방식", $"{now.Mode.Name} · 시험 대상 {string.Join(", ", now.Mode.Target.Select(now.Profile.NameOf))}");
            html.Append("</dl>\n<h2>비교한 기록</h2>\n<table class=\"two\"><thead><tr><th>항목</th><th>앞</th><th>뒤</th></tr></thead><tbody>\n");
            Row("시험 일시", session => session.CreatedAt.ToString("yyyy년 M월 d일 HH:mm", CultureInfo.InvariantCulture) + (session.Twin > 1 ? $" ({session.Twin})" : string.Empty));
            Row("설비 번호", session => session.Equipment);
            Row("시험자", session => session.Tester);
            Row("프로필", session => session.Profile.Version ?? string.Empty);
            Row("테스터 버전", session => string.Join(", ", session.Runs.Select(run => run.Version).OfType<string>().Distinct()));
            Row("종합 결과", session => ResultTable.TallyOf(session) is var tally ? $"{tally.OverallText} · {tally.Text}" : string.Empty);
            html.Append("</tbody></table>\n");
            foreach (string difference in comparison.Differences) html.Append($"<p class=\"part\">{ResultReport.E(difference)}</p>\n");

            html.Append($"<h2>변화</h2>\n<p>{ResultReport.E(comparison.Text)}</p>\n");
            html.Append("<table class=\"changes\"><thead><tr><th>변화</th><th>시나리오</th><th>앞</th><th>뒤</th><th>참고</th></tr></thead><tbody>\n");
            foreach (ScenarioChange change in comparison.Changes)
            {
                string tone = change.Kind switch
                {
                    ChangeKind.NewFail or ChangeKind.StillFail => " class=\"fail\"",
                    ChangeKind.Changed or ChangeKind.Slower or ChangeKind.NotRun => " class=\"warn\"",
                    ChangeKind.Same => " class=\"quiet\"",
                    _ => string.Empty,
                };
                html.Append($"<tr><td{tone}>{SessionComparison.NameOf(change.Kind)}</td><td><small class=\"id\">{ResultReport.E(change.Id)}</small>{ResultReport.E(change.Name)}</td>")
                    .Append($"<td>{ResultReport.Mark(change.Before)}</td><td>{ResultReport.Mark(change.Now)}</td><td>{string.Concat(change.Notes.Select(note => $"<div>{ResultReport.E(note)}</div>"))}</td></tr>\n");
            }

            html.Append($"</tbody></table>\n<p class=\"part\">시나리오마다 마지막 시험끼리 비교. 두 기록 모두 시험하지 않은 시나리오는 제외. {SessionComparison.SlowerRule}</p>\n</article>\n</body>\n</html>\n");
            return html.ToString();
        }
    }
}
