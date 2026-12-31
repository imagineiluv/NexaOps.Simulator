using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Logs;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>창의 표에 보일 다른 점 하나.</summary>
    /// <param name="At">시험 로그의 시각. 기준에만 있으면 기준 로그의 시각이다.</param>
    /// <param name="Place">로그 파일의 이름과 줄 번호.</param>
    public sealed record TraceLine(TraceVerdict Verdict, string At, string Text, string Place);

    /// <summary>비교 결과를 파일 하나로 된 HTML과 명령줄의 글로 만든다. 인터넷이 없는 PC에서도 열리게 밖의 것을 쓰지 않는다.</summary>
    public static class TraceReport
    {
        /// <summary>다른 줄의 앞뒤로 함께 보일 같은 줄의 수.</summary>
        private const int Near = 2;

        /// <summary>표에 담을 최대 줄 수. 넘으면 앞의 것부터 담고 몇 줄을 뺐는지 적는다.</summary>
        internal const int MaximumRows = 1000;

        private const string Style = @"body{margin:0;background:#fff;color:#14171a;font:14px/20px ""Malgun Gothic"",""Apple SD Gothic Neo"",""Noto Sans KR"",sans-serif;font-variant-numeric:tabular-nums;word-break:keep-all;overflow-wrap:anywhere}
.paper{max-width:1080px;box-sizing:border-box;margin:auto;padding:40px 48px}
h1{font-size:20px;line-height:28px;margin:0 0 16px}
h2{font-size:16px;line-height:24px;margin:32px 0 8px}
p{margin:8px 0}
dl{display:grid;grid-template-columns:minmax(80px,auto) minmax(0,1fr);margin:0}
dt,dd{margin:0;padding:8px 0;border-top:1px solid #dfdfda}
dt{color:#565c64;padding-right:16px;white-space:nowrap}
table{width:100%;border-collapse:collapse;text-align:left;table-layout:fixed}
th{height:32px;padding:0 16px 0 0;border-bottom:1px solid #c9cbc6;font-size:12px;font-weight:400;color:#565c64;white-space:nowrap}
td{padding:6px 16px 6px 0;border-bottom:1px solid #dfdfda;vertical-align:top}
.t{width:96px}.v{width:96px}
.same td{color:#565c64}
.gap td{padding:4px 0;font-size:12px;line-height:16px;color:#565c64;background:#f7f7f4;text-align:center}
.none{color:#565c64}
.part{font-size:12px;line-height:16px;color:#565c64}
.path,.raw{font-family:Consolas,""D2Coding"",""Malgun Gothic"",monospace}
.why{margin:4px 0 0}
.ok{color:#14171a}.warn{color:#b45309}.fail{color:#c81e1e}
.verdict{font-weight:600}
details{margin-top:4px}summary{font-size:12px;line-height:16px;color:#565c64;cursor:pointer}
.raw{margin:4px 0;font-size:12px;line-height:18px;white-space:pre-wrap}
@media print{.paper{padding:0}tr{break-inside:avoid}}";

        /// <summary>한 줄로 적은 결과. 예: NG. 빠짐 1건, 번호 다름 1건.</summary>
        public static string Summary(TraceComparison result)
        {
            string counts = string.Join(", ", result.Counts.Select(count => $"{(count.Verdict == TraceVerdict.Accepted ? "넘긴 " : string.Empty)}{TraceText.NameOf(count.Kind)} {count.Count:N0}건"));
            return $"{TraceText.NameOf(result.Verdict)}. {(counts.Length == 0 ? $"{result.Rows.Count:N0}건 모두 같음" : counts)}.";
        }

        /// <summary>비교하지 않은 연결. 없으면 null. 결과만 보고 모두 같다고 믿지 않게 결과 바로 뒤에 적는다.</summary>
        public static string? NotCompared(TraceComparison result) => result.NotCompared.Count == 0 ? null
            : $"{string.Join(", ", result.NotCompared.Select(link => KindOf(link) is { Length: > 0 } kind ? $"{link.Name}({kind})" : link.Name))}. 두 로그에 기록 없음.";

        private static string? KindOf(ProfileLink link) => link.KindName ?? (link.Kind is string kind ? LinkOptionNames.Kinds.GetValueOrDefault(kind) : null);

        /// <summary>명령줄에 적을 글.</summary>
        public static IEnumerable<string> Lines(TraceComparison result, TimeZoneInfo zone, int limit)
        {
            yield return $"기준 {Range(result.Base, zone)}";
            yield return $"시험 {Range(result.Test, zone)}";
            yield return string.Empty;
            foreach (TraceDifference one in result.Whole.Take(limit)) yield return $"  {TraceText.NameOf(one.Verdict)}  {one.Text}";
            TraceRow[] rows = result.Rows.Where(row => row.Differences.Count > 0).ToArray();
            foreach (TraceRow row in rows.Take(limit))
                foreach (TraceDifference one in row.Differences)
                    yield return $"  {TraceText.NameOf(one.Verdict)}  {Clock((row.Test ?? row.Base)!, zone)}{(row.Test is null ? " (기준)" : string.Empty)}  {one.Text}{(one.Accepted is null ? string.Empty : $" 넘긴 사유: {one.Accepted}")}";
            if (rows.Length > limit) yield return $"  그 밖에 {rows.Length - limit:N0}줄";
            if (result.Whole.Count + rows.Length > 0) yield return string.Empty;
            yield return Summary(result);
            if (NotCompared(result) is string silent) yield return $"비교하지 않음: {silent}";
        }

        /// <summary>창의 표에 보일 다른 점. 로그의 순서이며, 한 줄에 붙일 수 없는 것이 맨 앞이다.</summary>
        public static IEnumerable<TraceLine> Table(TraceComparison result, TimeZoneInfo zone)
        {
            foreach (TraceDifference one in result.Whole) yield return new(one.Verdict, string.Empty, one.Text, string.Empty);
            foreach (TraceRow row in result.Rows)
                foreach (TraceDifference one in row.Differences)
                {
                    TraceEvent at = (row.Test ?? row.Base)!;
                    yield return new(one.Verdict, Clock(at, zone) + (row.Test is null ? "\n(기준)" : string.Empty),
                        one.Text + (one.Accepted is null ? string.Empty : $"\n넘긴 사유: {one.Accepted}"), $"{Path.GetFileName(at.Path)}:{at.Line}");
                }
        }

        public static string Html(TraceComparison result, string program, TimeZoneInfo zone, DateTimeOffset now)
        {
            var html = new StringBuilder($"<!DOCTYPE html>\n<html lang=\"ko\">\n<meta charset=\"utf-8\">\n<title>로그 비교</title>\n<style>\n{Style}\n</style>\n<body>\n<article class=\"paper\">\n<h1>로그 비교</h1>\n");
            html.Append("<dl>\n");
            Fact("결과", $"<span class=\"verdict {ClassOf(result.Verdict)}\">{E(TraceText.NameOf(result.Verdict))}</span> {E(Summary(result)[(TraceText.NameOf(result.Verdict).Length + 2)..])}");
            if (NotCompared(result) is string silent) Fact("비교하지 않음", $"<span class=\"warn\">{E(silent)}</span>");
            Fact("프로그램", E(program));
            Fact("기준 로그", Files(result.Base, zone));
            Fact("시험 로그", Files(result.Test, zone));
            Fact("주기 메시지", $"{result.Periodic:N0}건. 횟수와 순서는 보지 않음.");
            Fact("만든 때", E(TimeText.Show(now, zone)[..16]));
            html.Append("</dl>\n");
            if (result.Verdict == TraceVerdict.Unknown) html.Append("<p>확인하지 못한 곳이 있어 OK로 세지 않음.</p>\n");

            if (result.Whole.Count > 0)
            {
                html.Append("<h2>먼저 볼 것</h2>\n<ul>\n");
                foreach (TraceDifference one in result.Whole) html.Append($"<li class=\"{ClassOf(one.Verdict)}\">{E(one.Text)}</li>\n");
                html.Append("</ul>\n");
            }

            if (result.Rows.Any(row => row.Differences.Count > 0)) Rows();
            return html.Append("</article>\n</body>\n</html>\n").ToString();

            void Fact(string name, string value) => html.Append($"<dt>{name}</dt><dd>{value}</dd>\n");

            void Rows()
            {
                html.Append($"<h2>다른 곳</h2>\n<p class=\"part\">다른 줄과 그 앞뒤 {Near}줄. 시각은 로그마다 따로 적음.</p>\n");
                html.Append("<table><thead><tr><th class=\"v\">결과</th><th class=\"t\">기준 시각</th><th>기준</th><th class=\"t\">시험 시각</th><th>시험</th></tr></thead><tbody>\n");
                IReadOnlyList<TraceRow> rows = result.Rows;
                var shown = new bool[rows.Count];
                for (int at = 0; at < rows.Count; at++)
                    if (rows[at].Differences.Count > 0)
                        for (int near = Math.Max(0, at - Near); near <= Math.Min(rows.Count - 1, at + Near); near++) shown[near] = true;
                int count = 0;
                for (int at = 0; at < rows.Count; at++)
                {
                    if (count == MaximumRows)
                    {
                        html.Append($"<tr class=\"gap\"><td colspan=\"5\">표가 길어 여기까지만 담음. 뒤에 다른 줄 {rows.Skip(at).Count(row => row.Differences.Count > 0):N0}개가 더 있음.</td></tr>\n");
                        break;
                    }

                    if (!shown[at])
                    {
                        int from = at;
                        while (at + 1 < rows.Count && !shown[at + 1]) at++;
                        html.Append($"<tr class=\"gap\"><td colspan=\"5\">같은 {at - from + 1:N0}줄 생략</td></tr>\n");
                        continue;
                    }

                    count++;
                    Row(rows[at]);
                }

                html.Append("</tbody></table>\n");
            }

            void Row(TraceRow row)
            {
                bool same = row.Differences.Count == 0;
                html.Append($"<tr{(same ? " class=\"same\"" : string.Empty)}><td class=\"{ClassOf(row.Verdict)}\">{E(same ? "같음" : row.Verdict == TraceVerdict.Different ? $"NG {string.Join(", ", row.Differences.Where(one => one.Verdict == TraceVerdict.Different).Select(one => TraceText.NameOf(one.Kind)).Distinct())}" : TraceText.NameOf(row.Verdict))}</td>");
                Side(row.Base, Array.Empty<TraceDifference>());
                Side(row.Test, row.Differences);
                html.Append("</tr>\n");
            }

            void Side(TraceEvent? one, IReadOnlyList<TraceDifference> differences)
            {
                html.Append($"<td class=\"t\">{(one is null ? string.Empty : Clock(one, zone))}</td><td>");
                if (one is null) html.Append("<span class=\"none\">없음</span>");
                else html.Append(E($"{TraceText.SenderOf(one)}: {one.Title}{ValuesOf(one)}"));
                if (one?.Reply is TraceEvent answer) html.Append($"<div>{E($"{TraceText.SenderOf(answer)}: {answer.Title}{ValuesOf(answer)}, {TraceText.Seconds(answer.At - one.At)}")}</div>");
                foreach (TraceDifference difference in differences) html.Append($"<p class=\"why {ClassOf(difference.Verdict)}\">{E(difference.Text)}{(difference.Accepted is null ? string.Empty : $"<br>넘긴 사유: {E(difference.Accepted)}")}</p>");
                if (one is not null && !one.IsSignal)
                {
                    html.Append($"<details><summary>원문</summary><div class=\"raw\">{E($"{one.Path}:{one.Line}\n{one.Raw}")}</div>");
                    if (one.Reply is TraceEvent reply) html.Append($"<div class=\"raw\">{E($"{reply.Path}:{reply.Line}\n{reply.Raw}")}</div>");
                    html.Append("</details>");
                }

                html.Append("</td>");
            }
        }

        /// <summary>표에 보일 값. 늘 같은 머리의 칸과 짜임새는 원문에만 둔다.</summary>
        private static string ValuesOf(TraceEvent one)
        {
            string values = string.Join(" · ", one.Values.Where(value => value.Name is not ("종류" or "사유" or SecsValues.Shape) && value.Value.Length > 0).Select(value => value.Value));
            return values.Length == 0 ? string.Empty : " " + (values.Length > 200 ? values[..200] + "…" : values);
        }

        private static string Clock(TraceEvent one, TimeZoneInfo zone) => TimeText.Show(one.At, zone)[11..];

        private static string Range(Trace trace, TimeZoneInfo zone) => trace.First is not DateTimeOffset first ? "읽은 것 없음"
            : FormattableString.Invariant($"{TimeText.Show(first, zone)[..19]}부터 {TimeText.Show(trace.Last!.Value, zone)[..19]}까지, {trace.Events.Count:N0}건");

        private static string Files(Trace trace, TimeZoneInfo zone) => E(Range(trace, zone)) + string.Concat(trace.Files.Select(file => $"<div class=\"path\">{E(file)}</div>"));

        private static string ClassOf(TraceVerdict verdict) => verdict switch { TraceVerdict.Different => "fail", TraceVerdict.Unknown or TraceVerdict.Caution => "warn", _ => "ok" };

        private static string E(string text) => WebUtility.HtmlEncode(text);
    }
}
