using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class RunBookTests
    {
        private static readonly Profile Indexer = ProfileFile.Open(Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json")).Profile!;
        private static readonly TestMode Vendor = Indexer.Modes.Single(mode => mode.Id == "vendor");
        private static readonly DateTimeOffset Noon = new(2026, 12, 17, 12, 0, 0, TimeSpan.FromHours(9));

        [Fact]
        public void Pdf_summary_reopens_with_Korean_coverage_history_and_long_identifiers()
        {
            var session=Mixed();
            var report=EvidenceReport.Capture(session,ResultFilter.All,new[]{"A","B","C","미시험분기"},new[]{"A","A","B","C"});
            using var stream=new MemoryStream();
            var name=string.Concat(Enumerable.Repeat("장비가동확인",80))+"END";
            var trials=report.Trials.Concat(new[]{report.Trials.First() with {Scenario=name}}).ToArray();
            EvidencePdf.Write(stream,report with {Trials=trials});
            using var pdf=UglyToad.PdfPig.PdfDocument.Open(stream.ToArray());
            Assert.True(pdf.NumberOfPages>1);
            var text=string.Concat(pdf.GetPages().Select(p=>p.Text)).Replace(" ","");
            Assert.Contains("부분결과",text);
            Assert.Contains("3/4(75%)",text);
            Assert.Contains("미시험분기",text);
            Assert.Contains("S02-11Fail",text);
            Assert.Contains("S02-12Pass",text);
            Assert.Contains("장비가동확인END",text);
            Assert.DoesNotContain("127.0.0.1",text);
            Assert.All(pdf.GetPages().SelectMany(p=>p.Letters),l=>Assert.InRange(l.Location.X,30d,555d));
        }
        [Fact]
        public void Workbook_matches_attempts_and_redacts_payload_without_formula_cells()
        {
            var session=Mixed();
            var report=EvidenceReport.Capture(session,ResultFilter.All,new[]{"A","B","C","D"},new[]{"A","B","C","A"});
            using var stream=new MemoryStream();
            var rows=report.Details.Concat(new[]{new[]{"=2+3","name","Fail","1","2","text","secret","secret"}}).ToArray();
            EvidenceWorkbook.Write(stream,report with { Details=rows });
            stream.Position=0;
            using var zip=new System.IO.Compression.ZipArchive(stream,System.IO.Compression.ZipArchiveMode.Read);
            System.Xml.Linq.XDocument Sheet(int i)
            {
                using var source=zip.GetEntry($"xl/worksheets/sheet{i}.xml")!.Open();
                return System.Xml.Linq.XDocument.Load(source);
            }
            System.Xml.Linq.XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            Assert.Contains("3/4 (75%)",Sheet(1).ToString());
            Assert.Equal(report.Trials.Count+1,Sheet(2).Descendants(ns+"row").Count());
            Assert.Equal(2,Sheet(2).Descendants(ns+"t").Count(c=>c.Value=="Fail"));
            Assert.DoesNotContain("secret",Sheet(3).ToString());
            Assert.Empty(Sheet(3).Descendants(ns+"f"));
            Assert.Contains("=2+3",Sheet(3).ToString());
            Assert.Contains("D",Sheet(4).Descendants(ns+"t").Select(c=>c.Value));
            Assert.Contains("실패 횟수 (재시험 포함)</dt><dd>2",ResultReport.Html(session,ResultFilter.All));
        }
        [Fact]
        public void Evidence_keeps_retry_history_and_counts_unique_branch_hits()
        {
            var session = Mixed();
            var targets = new[] { "a","b","c","d" };
            var report = EvidenceReport.Capture(session, ResultFilter.All, targets, new[] { "c","b","a","a" });
            Assert.True(report.Partial);
            Assert.Equal(75d,report.Branches.Percent);
            Assert.Equal("d",Assert.Single(report.Branches.Missing));
            Assert.Equal(2,report.FailedAttempts);
            Assert.Equal(1,report.Retests);
            Assert.Equal(new[] { "Fail","Pass" }, report.Trials.Where(t => t.Scenario == "S02-1").Select(t => t.Verdict));
            Assert.Equal(report.ScenarioCount-3,report.Trials.Count(t => t.Verdict == "NotRun"));
            var filtered = EvidenceReport.Capture(session,ResultFilter.Fail);
            Assert.True(filtered.Partial);
            Assert.Null(filtered.Branches.Percent);
            Assert.Equal(2,filtered.FailedAttempts);
            Assert.Equal(new[]{"T/2","T/10"},EvidenceCoverage.Measure(new[]{"T/2","T/10","T/2"},Array.Empty<string>()).Missing);
            Assert.Null(EvidenceCoverage.Measure(targets,targets,true).Percent);
            Assert.Null(EvidenceCoverage.Measure(null,targets).Percent);
            Assert.Null(EvidenceCoverage.Measure(targets,new[]{"unrelated"}).Percent);
            Assert.Equal(0d,EvidenceCoverage.Measure(targets,Array.Empty<string>()).Percent);
        }
        [Fact]
        public void Result_table_and_exports_show_recorded_values_even_when_they_match()
        {
            var run=Passed("S01",Noon);
            int index=run.Plan.Visible.First(i=>run.Plan.KindOf(i)==StepKind.Auto);
            run.Add(new StepRecord(index,StepResult.Pass,0.5)
            {
                Checks=new[] { new ValueCheck("Count","42","42",ValueState.Same),
                    new ValueCheck("LOT_ID","받은 값 사용","LOT-042",ValueState.Taken),
                    new ValueCheck("Code","011","011",ValueState.Same),
                    new ValueCheck("Empty","","",ValueState.Same) }
            });
            var book=new RunBook(Folder());
            var session=book.Add(run);
            var item=ResultTable.RowsOf(session,ResultFilter.All).Single(row=>row.Scenario.Id=="S01").Items.Single(i=>i.Index==index);
            Assert.Contains("42",item.Want);
            Assert.Contains("42",item.Got);
            Assert.Contains("LOT-042",item.Got);
            Assert.Contains("011",item.Got);
            Assert.Contains("빈 값",item.Got);
            var csv=ResultTable.CsvRows(session,ResultFilter.All).Single(row=>row[0]=="S01" && row[4]==item.Position.ToString());
            Assert.Equal(item.Want,csv[6]);
            Assert.Equal(item.Got,csv[7]);
            Assert.Contains("LOT-042",ResultReport.Html(session,ResultFilter.All));
            Assert.Equal(StepResult.Pass,item.Result);
        }

        [Fact]
        public void Results_are_saved_and_read_back_with_the_profile_they_used()
        {
            string folder = Folder();
            var book = new RunBook(folder);
            RunRecord failed = Failed("S02-1", Noon);
            RunSession session = book.Add(failed);
            (session.Tester, session.Memo) = ("시험자 갑", "첫 줄\n둘째 줄");
            Assert.Null(book.Save(session));
            Assert.Contains("nexa-scenario-record/0.1", File.ReadAllText(Assert.Single(Directory.GetFiles(folder))));

            var again = new RunBook(folder);
            Assert.Empty(again.Load(new[] { Indexer }));
            RunSession read = Assert.Single(again.Sessions);
            Assert.Same(Indexer, read.Profile);
            Assert.Equal(("IDX-FIELD-01", "시험자 갑", "첫 줄\n둘째 줄", Noon), (read.Equipment, read.Tester, read.Memo, read.CreatedAt));
            RunRecord back = Assert.Single(read.Runs);
            Assert.Equal((RunVerdict.Fail, true), (back.Verdict, back.IsOver));
            Assert.Equal(failed.Links, back.Links);
            Assert.Equal("0.1.0+시험", back.Version);
            Assert.Equal(failed.Others, back.Others);
            Assert.Equal(failed.Steps.Select(Text), back.Steps.Select(Text));
            Assert.Same(read, again.Current(Indexer, Vendor));
            Assert.Same(back, again.LastOf(Indexer, Vendor, failed.Plan.Scenario));
        }

        [Fact]
        public void A_removed_record_stays_when_its_file_cannot_be_discarded()
        {
            var book = new RunBook(Folder());
            RunSession first = book.Add(Failed("S02-1", Noon));
            Assert.Null(book.Save(first));
            Assert.StartsWith("시험 기록을 삭제하지 못했습니다. ", book.Remove(first, _ => throw new IOException("쓰는 중")), StringComparison.Ordinal);
            Assert.Same(first, Assert.Single(book.Sessions));

            // 앞의 것을 지워도 뒤에 만든 기록의 이름이 겹치지 않는다.
            RunSession second = book.Start(Indexer, Vendor, Noon.AddSeconds(5));
            Assert.Equal(2, second.Twin);
            Assert.Null(book.Remove(first, File.Delete));
            Assert.False(File.Exists(first.File));
            second.Add(Failed("S02-1", Noon.AddSeconds(6)));
            Assert.Equal(3, book.Start(Indexer, Vendor, Noon.AddSeconds(10)).Twin);
        }

        [Fact]
        public void What_passed_during_a_run_is_found_again_and_goes_away_with_the_record()
        {
            string folder = Folder();
            var book = new RunBook(folder);
            RunRecord run = Failed("S02-1", Noon.AddMilliseconds(123));
            string wire = book.WireOf(run)!;
            RunSession session = book.Add(run);
            Assert.Null(book.Save(session));
            Directory.CreateDirectory(Path.GetDirectoryName(wire)!);
            File.WriteAllText(wire, "오간 것");
            Assert.Null(new RunBook().WireOf(run));

            // 테스터를 다시 켜도 같은 파일을 가리키고, 기록으로 잘못 읽지 않는다.
            var again = new RunBook(folder);
            Assert.Empty(again.Load(new[] { Indexer }));
            RunSession read = Assert.Single(again.Sessions);
            Assert.Equal(wire, again.WireOf(read.Runs[0]));

            var thrown = new List<string>();
            Assert.Null(again.Remove(read, thrown.Add));
            Assert.Equal(new List<string> { read.File!, wire }, thrown);
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void An_imported_record_brings_what_passed_with_it(bool commandLine)
        {
            string from = Folder();
            var other = new RunBook(from);
            RunRecord run = Failed("S02-1", Noon);
            RunSession made = other.Add(run);
            Assert.Null(other.Save(made));
            string wire = commandLine ? Path.Combine(from, "wire-S02-1.jsonl") : other.WireOf(run)!;
            Directory.CreateDirectory(Path.GetDirectoryName(wire)!);
            File.WriteAllText(wire, "오간 것");

            var here = new RunBook(Folder());
            RunSession? got = here.Import(made.File!, new[] { Indexer }).Session;
            Assert.Equal("오간 것", File.ReadAllText(here.WireOf(got!.Runs[0])!));
            Assert.True(File.Exists(wire));
        }

        [Fact]
        public void A_record_held_by_another_program_is_unsaved_until_it_is_saved_again()
        {
            var book = new RunBook(Folder());
            RunSession session = book.Add(Passed("S01", Noon));
            Assert.Null(book.Save(session));
            Assert.Empty(book.Unsaved);

            book.Add(Failed("S02-1", Noon.AddMinutes(1)));
            using (new FileStream(session.File!, FileMode.Open, FileAccess.Read, FileShare.None))
                Assert.Equal("시험 기록을 저장하지 못했습니다. 다른 프로그램이 파일 사용 중. 그 프로그램에서 닫은 뒤 다시 저장.", book.Save(session));
            Assert.Same(session, Assert.Single(book.Unsaved));

            Assert.Null(book.Save(session));
            Assert.Empty(book.Unsaved);
        }

        [Fact]
        public void An_import_says_which_traffic_was_left_and_fills_it_the_next_time()
        {
            var other = new RunBook(Folder());
            RunRecord[] runs = new[] { Failed("S02-1", Noon), Failed("S02-1", Noon.AddMinutes(5)) };
            RunSession made = other.Add(runs[0]);
            Assert.Same(made, other.Add(runs[1]));
            Assert.Null(other.Save(made));
            foreach (RunRecord run in runs)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(other.WireOf(run)!)!);
                File.WriteAllText(other.WireOf(run)!, "오간 것");
            }

            var here = new RunBook(Folder());
            (RunSession? Session, bool Had, string? Problem) got;
            string busy = other.WireOf(runs[1])!;
            using (new FileStream(busy, FileMode.Open, FileAccess.Read, FileShare.None)) got = here.Import(made.File!, new[] { Indexer });
            Assert.False(got.Had);
            Assert.Equal($"저장하지 못한 통신 기록 1개: {Path.GetFileName(busy)}\n다른 프로그램이 파일 사용 중. 그 프로그램에서 닫은 뒤 다시 가져오기. 같은 기록을 다시 가져오면 빠진 것만 저장.", got.Problem);
            Assert.Equal(new[] { true, false }, got.Session!.Runs.Select(run => File.Exists(here.WireOf(run))));

            Assert.Equal((got.Session, true, null), here.Import(made.File!, new[] { Indexer }));
            Assert.Equal(new[] { true, true }, got.Session.Runs.Select(run => File.Exists(here.WireOf(run))));
        }

        [Fact]
        public void A_changed_profile_puts_its_results_in_a_new_record()
        {
            string folder = Folder();
            var book = new RunBook(folder);
            Assert.Null(book.Save(book.Add(Passed("S01", Noon))));
            Profile changed = ProfileFile.Read(Indexer.Written.Replace("\"version\":\"2026-12-15\"", "\"version\":\"2026-12-18\"", StringComparison.Ordinal)).Profile!;
            TestMode vendor = changed.Modes.Single(mode => mode.Id == "vendor");

            var again = new RunBook(folder);
            Assert.Empty(again.Load(new[] { changed }));
            RunSession old = Assert.Single(again.Sessions);
            Assert.NotSame(changed, old.Profile);
            Assert.Equal("2026-12-15", old.Profile.Version);
            Assert.Null(again.Current(changed, vendor));
            Assert.Null(again.LastOf(changed, vendor, changed.Scenarios[0]));

            RunSession fresh = again.Add(Passed("S01", Noon.AddMinutes(5), changed));
            Assert.NotSame(old, fresh);
            Assert.Equal(2, again.Sessions.Count);
            Assert.Same(old.Profile, again.Same(ProfileFile.Read(Indexer.Written).Profile!));
        }

        [Fact]
        public void Records_made_in_the_same_minute_are_numbered_and_an_empty_one_is_reused()
        {
            string folder = Folder();
            var book = new RunBook(folder, new Today(2026));
            RunSession first = book.Start(Indexer, Vendor, Noon);
            Assert.Same(first, book.Start(Indexer, Vendor, Noon.AddSeconds(5)));
            book.Add(Passed("S01", Noon.AddSeconds(10)));
            RunSession second = book.Start(Indexer, Vendor, Noon.AddSeconds(30));
            Assert.Equal(("12월 17일 12:00", "12월 17일 12:00 (2)"), (first.Name, second.Name));
            Assert.Null(book.Save(first));
            Assert.Null(book.Save(second));
            Assert.NotEqual(first.File, second.File);

            var again = new RunBook(folder, new Today(2026));
            Assert.Empty(again.Load(new[] { Indexer }));
            Assert.Equal(new[] { "12월 17일 12:00", "12월 17일 12:00 (2)" }, again.Sessions.Select(session => session.Name));
            // 해가 바뀌면 지난해의 기록과 헷갈리지 않게 연도를 붙인다.
            var later = new RunBook(folder, new Today(2027));
            Assert.Empty(later.Load(new[] { Indexer }));
            Assert.Equal(new[] { "2026년 12월 17일 12:00", "2026년 12월 17일 12:00 (2)" }, later.Sessions.Select(session => session.Name));
            Assert.Equal("indexer-vendor-NG-20261217-1200-2.html", ResultTable.FileNameOf(again.Sessions[1], ResultFilter.Fail, "html"));
        }

        [Fact]
        public void A_file_that_cannot_be_read_is_reported_and_the_rest_still_open()
        {
            string folder = Folder();
            var book = new RunBook(folder);
            Assert.Null(book.Save(book.Add(Passed("S01", Noon))));
            File.WriteAllText(Path.Combine(folder, "broken.json"), "{ 이것은 기록이 아닙니다");
            File.WriteAllText(Path.Combine(folder, "other.json"), "{\"schema\":\"nexa-scenario/0.1\"}");

            var again = new RunBook(folder);
            IReadOnlyList<string> problems = again.Load(new[] { Indexer });
            Assert.Equal(2, problems.Count);
            Assert.Contains(problems, problem => problem.StartsWith("읽지 못한 시험 기록: broken.json", StringComparison.Ordinal));
            Assert.Contains(problems, problem => problem.Contains("형식(nexa-scenario/0.1)", StringComparison.Ordinal));
            Assert.Single(again.Sessions);
        }

        [Fact]
        public void A_record_from_another_place_is_copied_and_gets_no_new_results()
        {
            string there = Folder(), folder = Folder();
            var other = new RunBook(there);
            RunSession made = other.Add(Passed("S01", Noon));
            Assert.Null(other.Save(made));
            // 명령줄 시험의 result.json을 골라도 거기 적힌 기록을 찾는다. 다른 폴더를 적었어도 같은 폴더에서만 찾는다.
            string result = Path.Combine(there, "result.json");
            File.WriteAllText(result, $@"{{""schema"":""{RunBook.ResultSchema}"",""record"":""../../{Path.GetFileName(made.File)}""}}");
            Assert.Equal(made.File, RunBook.RecordIn(result));
            Assert.Equal(made.File, RunBook.RecordIn(made.File!));
            Assert.Null(RunBook.RecordIn(Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json")));

            var book = new RunBook(folder);
            (RunSession? session, bool had, string? problem) = book.Import(made.File!, new[] { Indexer });
            Assert.Equal((false, null), (had, problem));
            Assert.True(session!.Imported);
            Assert.Equal(folder, Path.GetDirectoryName(session.File));
            Assert.True(File.Exists(made.File));
            Assert.Equal((session, true, null), book.Import(made.File!, new[] { Indexer }));
            Assert.Single(book.Sessions);
            Assert.EndsWith(" · 가져온 기록", session.FullName, StringComparison.Ordinal);
            Assert.Contains("<dt>기록</dt><dd>다른 곳에서 시험해 가져온 기록</dd>", ResultReport.Html(session, ResultFilter.All), StringComparison.Ordinal);
            Assert.Equal(new[] { $"{session.Name} 기록은 다른 곳에서 시험해 가져온 것입니다." }, SessionComparison.Of(session, new RunSession(session.Profile, session.Mode, Noon.AddDays(1)) { Equipment = session.Equipment }).Differences);

            // 다시 켜도 가져온 기록인 것을 안다.
            var again = new RunBook(folder);
            Assert.Empty(again.Load(new[] { Indexer }));
            Assert.True(Assert.Single(again.Sessions).Imported);
            Assert.Null(again.Current(Indexer, Vendor));
            Assert.False(again.Add(Passed("S01", Noon.AddMinutes(5))).Imported);
            Assert.Equal(2, again.Sessions.Count);
        }

        [Fact]
        public void A_record_that_could_not_be_seen_is_not_taken_in()
        {
            string there = Folder(), folder = Folder();
            var other = new RunBook(there);
            RunSession made = other.Start(Indexer, Vendor, Noon);
            Assert.Null(other.Save(made));
            var book = new RunBook(folder);
            Assert.Equal("시험한 결과가 없는 기록입니다.", book.Import(made.File!, new[] { Indexer }).Problem);
            made.Add(Passed("S01", Noon));
            Assert.Null(other.Save(made));
            Profile sample = ProfileFile.Open(Path.Combine(AppContext.BaseDirectory, "profiles", "sample-conveyor.json")).Profile!;
            Assert.EndsWith("그 프로필을 먼저 여세요.", book.Import(made.File!, new[] { sample }).Problem, StringComparison.Ordinal);
            string broken = Path.Combine(there, "broken.json");
            File.WriteAllText(broken, File.ReadAllText(made.File!).Replace("\"steps\": [", "\"steps\": [ null,", StringComparison.Ordinal));
            Assert.Equal("빠진 항목이 있습니다.", book.Import(broken, new[] { Indexer }).Problem);
            Assert.Empty(book.Sessions);
            Assert.Empty(Directory.GetFiles(folder));
        }

        /// <summary>어느 해의 한가운데에 멈춘 시계.</summary>
        private sealed class Today : TimeProvider
        {
            private readonly int _year;

            public Today(int year)
            {
                _year = year;
            }

            public override DateTimeOffset GetUtcNow() => new(_year, 7, 1, 0, 0, 0, TimeSpan.Zero);
        }

        [Fact]
        public void Filtering_by_NG_keeps_scenarios_that_failed_before()
        {
            RunSession session = Mixed();
            ResultTally tally = ResultTable.TallyOf(session);
            int total = session.Scenarios.Count();
            Assert.Equal((2, 1, 0, 0, total - 3), (tally.Pass, tally.Fail, tally.Unchecked, tally.Stopped, tally.NotRun));
            Assert.Equal((RunVerdict.Fail, "NG"), (tally.Overall, tally.OverallText));
            Assert.Equal($"OK 2 / {total} · NG 1 · 미실행 {total - 3}", tally.Text);

            IReadOnlyList<ResultRow> rows = ResultTable.RowsOf(session, ResultFilter.Fail);
            Assert.Equal(new[] { ("S02-2", false), ("S02-1", true) }, rows.Select(row => (row.Scenario.Id, row.Past)));
            ResultItem earlier = Assert.Single(rows[1].Items);
            Assert.Equal((0, StepResult.Fail), (earlier.Round, earlier.Result));
            Assert.Equal("NG 시나리오 1개와 앞서 NG였던 시나리오 1개", ResultTable.ScopeOf(session, ResultFilter.Fail));
            Assert.StartsWith($"{rows[0].Items[0].Position}단계 · 결과 1 (거절)", rows[0].Trouble, StringComparison.Ordinal);

            ResultRow again = ResultTable.RowsOf(session, ResultFilter.All).Single(row => row.Scenario.Id == "S02-1");
            Assert.Equal(("2회 시험 · NG 1회", RunVerdict.Pass), (again.Again, again.Verdict));
            Assert.Equal(new[] { "S01", "S02-1" }, ResultTable.RowsOf(session, ResultFilter.Pass).Select(row => row.Scenario.Id));
            Assert.Equal(total - 3, ResultTable.RowsOf(session, ResultFilter.NotRun).Count);
            Assert.False(ResultTable.Offers(session, ResultFilter.Stopped));
            Assert.True(ResultTable.Offers(session, ResultFilter.Fail));
            // 거르면 감춘 OK 항목의 개수를 적는다.
            Assert.Contains("OK", ResultTable.RowsOf(session, ResultFilter.Fail)[0].More, StringComparison.Ordinal);
        }

        [Fact]
        public void A_filtered_csv_holds_only_rows_that_the_full_csv_also_has()
        {
            RunSession session = Mixed();
            IReadOnlyList<IReadOnlyList<string?>> all = ResultTable.CsvRows(session, ResultFilter.All), ng = ResultTable.CsvRows(session, ResultFilter.Fail);
            int s021 = new ScenarioPlan(Indexer, Vendor, Indexer.Scenarios.Single(scenario => scenario.Id == "S02-1")).Visible.Count;
            Assert.Equal(2 * s021, all.Count(row => row[0] == "S02-1"));
            Assert.Equal(3, all.Single(row => row[0] == "S04-1").Count);
            Assert.Equal(2, ng.Count);
            Assert.Equal(new string?[] { "S02-2", "S02-1" }, ng.Select(row => row[0]));
            Assert.Equal(("OK", "1", "NG"), (ng[1][2], ng[1][3], ng[1][9]));
            Assert.All(ng, row => Assert.Contains(all, full => full.SequenceEqual(row)));
            Assert.All(all, row => Assert.True(row.Count is 3 or 14));
        }

        [Fact]
        public void A_partial_report_says_so_and_has_no_place_to_sign()
        {
            RunSession session = Mixed();
            session.Memo = "<b>현장</b>";
            string full = ResultReport.Html(session, ResultFilter.All), part = ResultReport.Html(session, ResultFilter.Fail);
            Assert.Contains("<h1>시나리오 시험 보고서</h1>", full, StringComparison.Ordinal);
            Assert.Contains("시험자 서명", full, StringComparison.Ordinal);
            Assert.Contains("&lt;b&gt;현장&lt;/b&gt;", full, StringComparison.Ordinal);
            Assert.Contains("설비 EQP 127.0.0.1:7100 · 접속 제한 3초", full, StringComparison.Ordinal);
            Assert.Contains("<h2>종합 결과</h2>", full, StringComparison.Ordinal);
            // 버전을 적기 전의 기록이 섞여 있으면 그렇다고 적는다.
            Assert.Contains("<dt>테스터 버전</dt><dd>0.1.0+시험 (일부 시험은 버전 기록 없음)</dd>", full, StringComparison.Ordinal);

            Assert.Contains("<h1>시나리오 시험 보고서 · NG만</h1>", part, StringComparison.Ordinal);
            Assert.Contains("NG 시나리오 1개와 앞서 NG였던 시나리오 1개만 담았습니다.", part, StringComparison.Ordinal);
            Assert.Contains("<h2>전체 시험의 종합 결과</h2>", part, StringComparison.Ordinal);
            Assert.Contains($"<h2>{ResultTable.PastTitle}</h2>", part, StringComparison.Ordinal);
            Assert.Contains("S02-2 글라스 놓기 (PUT)의 진행 순서", part, StringComparison.Ordinal);
            Assert.DoesNotContain("서명", part, StringComparison.Ordinal);
        }

        [Fact]
        public void The_report_of_an_NG_shows_what_was_really_sent_and_what_else_came()
        {
            RunRecord ng = Failed("S02-1", Noon);
            ng.Close(new[] { "S6F11 <이벤트>" }, new[] { "SendAble M104" });
            var book = new RunBook();
            book.Add(Passed("S01", Noon));
            string without = ResultReport.Html(book.Sessions[0], ResultFilter.All);
            Assert.DoesNotContain("주고받은 원문", without, StringComparison.Ordinal);
            Assert.DoesNotContain("가져온 기록", without, StringComparison.Ordinal);

            string html = ResultReport.Html(book.Add(ng), ResultFilter.All);
            int stopped = ng.Plan.Visible.ToList().IndexOf(ng.Steps.Last().Index) + 1;
            Assert.Contains("주고받은 원문", html, StringComparison.Ordinal);
            Assert.Contains($"<tr><td class=\"no\" rowspan=\"1\">{stopped}</td><td rowspan=\"1\" class=\"fail\">", html, StringComparison.Ordinal);
            Assert.Contains("<td class=\"piece\">머리 20바이트</td><td><code>22 00 31</code></td>", html, StringComparison.Ordinal);
            Assert.Contains("<code>S6F11 &lt;이벤트&gt;</code>", html, StringComparison.Ordinal);
            Assert.Contains("신호가 설비에 켜져 있었습니다. SendAble M104", html, StringComparison.Ordinal);
            // NG만 담아도 원문은 있어야 한다. 설비 업체에 보내는 것이 이 보고서다.
            Assert.Contains("22 00 31", ResultReport.Html(book.Sessions[0], ResultFilter.Fail), StringComparison.Ordinal);
        }

        [Fact]
        public void Times_of_every_round_are_put_together_without_what_never_came()
        {
            var book = new RunBook();
            RunSession session = book.Add(Passed("S01", Noon));
            Assert.Empty(ResultTable.TimesOf(session.Runs));
            Assert.DoesNotContain("단계별 시간", ResultReport.Html(session, ResultFilter.All), StringComparison.Ordinal);

            int index = 0;
            foreach ((double used, bool missed) in new[] { (0.2, false), (0.9, false), (0.4, false), (3.0, true) })
            {
                RunRecord run = Failed("S02-1", Noon.AddMinutes(1));
                StepRecord last = run.Steps.Last();
                index = last.Index;
                run.Add(last with { Used = used, Missed = missed, Result = missed ? StepResult.Fail : StepResult.Pass, Checks = Array.Empty<ValueCheck>() });
                book.Add(run);
            }

            StepTimes step = Assert.Single(ResultTable.TimesOf(session.RunsOf(session.Runs[^1].Plan.Scenario)));
            Assert.Equal((3, 0.2, 0.5, 0.9, 1), (step.Count, step.Min, Math.Round(step.Average, 6), step.Max, step.Failed));
            Assert.Equal(session.Runs[^1].Plan.LimitOf(index)!.Seconds, step.Limit);
            Assert.Equal(("NG 1번 · 평균 0.50초", "최소 0.20초 · 최대 0.90초 · 제한 3초 · 3번 잼"), (step.Head, step.Rest));
            string report = ResultReport.Html(session, ResultFilter.All);
            Assert.Contains("<h2>여러 번 시험한 시나리오의 단계별 시간</h2>", report, StringComparison.Ordinal);
            Assert.Contains("<td>0.20초</td><td>0.50초</td><td>0.90초</td><td>3초</td><td>3번</td><td class=\"fail\">1번</td>", report, StringComparison.Ordinal);
        }

        [Fact]
        public void Two_records_are_compared_by_the_last_run_of_each_scenario()
        {
            var before = new RunSession(Indexer, Vendor, Noon);
            var now = new RunSession(Indexer, Vendor, Noon.AddHours(1)) { Equipment = "IDX-FIELD-02" };
            foreach (RunRecord run in new[] { Timed("S01", 0.4), Failed("S02-1", Noon), Passed("S02-2", Noon), Failed("S04-1", Noon), Passed("S04-2", Noon), Timed("S05-1", 1.0) }) before.Add(run);
            // S02-1은 NG였다가 다시 시험해 OK다. 마지막 시험만 비교한다.
            foreach (RunRecord run in new[] { Timed("S01", 1.2), Failed("S02-1", Noon), Passed("S02-1", Noon), Failed("S02-2", Noon), Failed("S04-1", Noon), Passed("S05-2", Noon), Timed("S05-1", 1.4) }) now.Add(run);

            // 고르는 차례를 바꿔도 먼저 만든 기록이 앞이다.
            SessionComparison compared = SessionComparison.Of(now, before);
            Assert.Same(before, compared.Before);
            Assert.Equal(
                new (string, ChangeKind)[] { ("S02-2", ChangeKind.NewFail), ("S04-1", ChangeKind.StillFail), ("S01", ChangeKind.Slower), ("S02-1", ChangeKind.Fixed), ("S04-2", ChangeKind.NotRun), ("S05-2", ChangeKind.Added), ("S05-1", ChangeKind.Same) },
                compared.Changes.Select(change => (change.Id, change.Kind)));
            Assert.Equal("새로 NG 1 · 계속 NG 1 · 느려짐 1 · 고쳐짐 1 · 시험 안 함 1 · 새로 시험 1 · 같음 1", compared.Text);
            Assert.Equal(new[] { "설비 번호가 다릅니다. IDX-FIELD-01 → IDX-FIELD-02" }, compared.Differences);

            Assert.Contains("결과 1 (거절)", Assert.Single(compared.Changes[0].Notes), StringComparison.Ordinal);
            // 앞뒤의 까닭이 같으면 한 번만 적는다.
            Assert.Single(compared.Changes[1].Notes);
            Assert.All(compared.Changes[2].Notes, note => Assert.EndsWith(": 0.40초 → 1.20초", note, StringComparison.Ordinal));
            Assert.NotEmpty(compared.Changes[2].Notes);
            Assert.StartsWith("앞 기록: ", Assert.Single(compared.Changes[3].Notes), StringComparison.Ordinal);
            Assert.Empty(compared.Changes[^1].Notes);

            // 보고서와 CSV에는 화면에 보인 것이 모두 들어간다.
            Assert.Equal($"indexer-vendor-비교-{Noon:yyyyMMdd-HHmm}-{Noon.AddHours(1):yyyyMMdd-HHmm}.csv", ComparisonReport.FileNameOf(compared, "csv"));
            IReadOnlyList<IReadOnlyList<string?>> rows = ComparisonReport.CsvRows(compared);
            Assert.Equal(compared.Changes.Count, rows.Count);
            Assert.All(rows, row => Assert.Equal(ComparisonReport.CsvHeaders.Count, row.Count));
            Assert.Equal(new[] { "새로 NG", "S02-2" }, rows[0].Take(2));
            string html = ComparisonReport.Html(compared);
            Assert.Contains(compared.Text, html, StringComparison.Ordinal);
            Assert.Contains("IDX-FIELD-01", html, StringComparison.Ordinal);
            Assert.Contains("IDX-FIELD-02", html, StringComparison.Ordinal);
            Assert.All(compared.Changes, change => Assert.Contains($">{change.Id}</small>", html, StringComparison.Ordinal));

            static RunRecord Timed(string id, double used)
            {
                RunRecord run = Passed(id, Noon);
                foreach (StepRecord step in run.Steps.ToArray()) run.Add(step with { Used = used });
                return run;
            }
        }

        [Fact]
        public void Steps_are_matched_by_name_when_the_profile_changed()
        {
            // 앞에 단계가 하나 늘어 뒤의 단계가 모두 밀린 프로필.
            Scenario first = Indexer.Scenarios[0];
            System.Text.Json.Nodes.JsonNode root = System.Text.Json.Nodes.JsonNode.Parse(Indexer.Written)!;
            root["version"] = "2026-12-18";
            var steps = root["scenarios"]![0]!["steps"]!.AsArray();
            steps.Insert(0, System.Text.Json.Nodes.JsonNode.Parse("{\"at\":\"cim\",\"t\":0,\"label\":\"준비\",\"text\":\"먼저 하는 일\",\"expect\":\"준비됨\",\"check\":\"manual\",\"ask\":\"준비했나요?\"}"));
            ProfileReadResult read = ProfileFile.Read(root.ToJsonString());
            Assert.True(read.Profile is not null, string.Join("\n", read.Problems));
            Profile changed = read.Profile!;

            var before = new RunSession(Indexer, Vendor, Noon);
            var now = new RunSession(changed, changed.Modes.Single(mode => mode.Id == "vendor"), Noon.AddHours(1));
            RunRecord old = Passed(first.Id, Noon), fresh = Passed(first.Id, Noon, changed);
            foreach (StepRecord step in old.Steps.ToArray()) old.Add(step with { Used = step.Index + 1 });
            foreach (StepRecord step in fresh.Steps.ToArray()) fresh.Add(step with { Used = step.Index });
            before.Add(old);
            now.Add(fresh);
            SessionComparison compared = SessionComparison.Of(before, now);
            Assert.Equal(ChangeKind.Same, Assert.Single(compared.Changes).Kind);
            Assert.Equal(new[] { "시험할 때 쓴 프로필이 다릅니다. 2026-12-15 → 2026-12-18" }, compared.Differences);
        }

        /// <summary>S01과 S02-1은 OK(S02-1은 NG였다가 다시 시험), S02-2는 NG, 나머지는 시험하지 않은 기록.</summary>
        private static RunSession Mixed()
        {
            var book = new RunBook();
            book.Add(Passed("S01", Noon));
            book.Add(Failed("S02-1", Noon.AddMinutes(1)));
            book.Add(Passed("S02-1", Noon.AddMinutes(2)));
            return book.Add(Failed("S02-2", Noon.AddMinutes(3)));
        }

        private static RunRecord Passed(string id, DateTimeOffset at, Profile? profile = null)
        {
            profile ??= Indexer;
            var plan = new ScenarioPlan(profile, profile.Modes.Single(mode => mode.Id == "vendor"), profile.Scenarios.Single(scenario => scenario.Id == id));
            var run = new RunRecord(plan, at, new[] { "설비 EQP 127.0.0.1:7100 · 접속 제한 3초" });
            double time = 0;
            foreach (int index in plan.Visible) run.Add(new StepRecord(index, ScenarioPlan.IsJudged(plan.KindOf(index)) ? StepResult.Pass : StepResult.Done, time += 0.3));
            run.Close(Array.Empty<string>(), Array.Empty<string>());
            return run;
        }

        /// <summary>설비가 처음 보내는 메시지가 기대와 달라 멈춘 시험.</summary>
        private static RunRecord Failed(string id, DateTimeOffset at)
        {
            var plan = new ScenarioPlan(Indexer, Vendor, Indexer.Scenarios.Single(scenario => scenario.Id == id));
            var run = new RunRecord(plan, at, new[] { "설비 EQP 127.0.0.1:7100 · 접속 제한 3초" }) { Version = "0.1.0+시험" };
            double time = 0;
            foreach (int index in plan.Visible)
            {
                bool fails = plan.KindOf(index) == StepKind.Auto && plan.Scenario.Steps[index].Message is not null;
                run.Add(!fails ? new StepRecord(index, ScenarioPlan.IsJudged(plan.KindOf(index)) ? StepResult.Pass : StepResult.Done, time += 0.3) : new StepRecord(index, StepResult.Fail, time += 0.3)
                {
                    Used = 0.3, Mark = "내용 다름", Why = "받은 값이 기대와 다릅니다.",
                    Checks = new[] { new ValueCheck("결과", "0 (수락)", "1 (거절)", ValueState.Different), new ValueCheck("명령 번호", "CMD-0001", "CMD-0001", ValueState.Same) },
                    Content = new MessageContent(new KeyValuePair<string, string>[] { new("전체 길이", "34바이트"), new("구분", "REP") }, new KeyValuePair<string, string>[] { new("머리 20바이트", "22 00 31") }),
                });
                if (fails) break;
            }

            run.Close(new[] { "S1F1 (기다리지 않던 메시지)" }, Array.Empty<string>());
            return run;
        }

        private static string Text(StepRecord step) =>
            $"{step.Index}|{step.Result}|{step.Time}|{step.Used}|{step.Mark}|{step.Why}|{step.Note}|{step.Missed}|{step.Slow}|" +
            string.Join(";", step.Checks) + "|" + string.Join(";", step.Content?.Rows ?? Array.Empty<KeyValuePair<string, string>>()) + "|" + string.Join(";", step.Content?.Raw ?? Array.Empty<KeyValuePair<string, string>>());

        private static string Folder() => TestBcl.TempFolder("scenario-records-").FullName;
    }
}
