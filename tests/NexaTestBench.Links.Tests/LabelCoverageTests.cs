using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class LabelCoverageTests
    {
        static Profile Profile() => ProfileFile.Read(LabelProject.Sample(LabelTemplate.Combined)).Profile!;
        static string[] Extended() => LabelSuite.ExtendedCases.Select(x=>x.Id).ToArray();
        static string Request() => Guid.NewGuid().ToString("N");

        [Fact]
        public void Seed_fingerprint_and_exclusions_are_deterministic()
        {
            var a=LabelCoverageSession.Create(Profile(),17,2,60,new[]{"timeout","repeat-print"}).View();
            var b=LabelCoverageSession.Create(Profile(),17,2,60,new[]{"repeat-print","timeout"}).View();
            var c=LabelCoverageSession.Create(Profile(),18,2,60,new[]{"timeout","repeat-print"}).View();
            Assert.Equal(a.PlanFingerprint,b.PlanFingerprint);
            Assert.NotEqual(a.PlanFingerprint,c.PlanFingerprint);
            Assert.Equal(a.Cases.Where(x=>x.CaseId=="misread").Select(x=>x.WrongCode),b.Cases.Where(x=>x.CaseId=="misread").Select(x=>x.WrongCode));
            Assert.NotEqual(a.Cases.First(x=>x.CaseId=="misread").WrongCode,c.Cases.First(x=>x.CaseId=="misread").WrongCode);
            Assert.Equal(4,a.Excluded);
            Assert.True(a.Unsupported>0);
            Assert.Equal(0,a.Executed);
            Assert.Equal(a.Cases.Count,a.Unverified);
            Assert.All(a.Cases.Where(x=>x.Status=="unsupported" || x.Status=="excluded"),x=>Assert.False(string.IsNullOrWhiteSpace(x.Reason)));
        }

        [Fact]
        public async Task Five_label_cases_execute_real_isolated_loopback_and_excluded_recovery_is_unverified()
        {
            var s=LabelCoverageSession.Create(Profile(),123,1,45,Extended());
            var plan=s.View();
            var result=await s.RunAsync(plan.PlanFingerprint,Request(),"initial",CancellationToken.None);
            Assert.Equal(5,result.Passed);
            Assert.Equal(5,result.Executed);
            Assert.Equal(3,result.Excluded);
            Assert.Equal(result.Unsupported+result.Excluded,result.Unverified);
            Assert.Equal(5,result.Attempts.Select(x=>x.RunId).Distinct().Count());
            Assert.All(result.Cases.Where(x=>x.Status=="passed"),x=>{
                Assert.Equal(x.ExpectedPath,x.ActualPath);
                Assert.NotEmpty(x.ExpectedBranches);
                Assert.Equal(x.ExpectedBranches,x.ObservedBranches);
            });
        }

        [Fact]
        public async Task Failed_only_retry_appends_without_overwriting_other_receipts_and_duplicate_request_is_idempotent()
        {
            var s=LabelCoverageSession.Create(Profile(),7,1,45,Extended());
            string hash=s.View().PlanFingerprint, first=Request();
            int calls=0;
            Task<LabelEvidence> Attempt(string id,string? wrong,CancellationToken ct)
            {
                calls++;
                var c=LabelSuite.Cases.Concat(LabelSuite.ExtendedCases).Single(x=>x.Id==id);
                return Task.FromResult(new LabelEvidence(id,id!="normal"||calls>5,c.Expected,c.Remaining,c.Path.ToArray(),Request()));
            }
            var a=await s.RunWithAsync(hash,first,"initial",Attempt,CancellationToken.None);
            Assert.Equal(1,a.Failed); Assert.Equal(4,a.Passed); Assert.Equal(5,calls);
            var replay=await s.RunWithAsync(hash,first,"initial",Attempt,CancellationToken.None);
            Assert.Equal(5,calls); Assert.Equal(a.Attempts.Select(x=>x.RunId),replay.Attempts.Select(x=>x.RunId));
            var retry=await s.RunWithAsync(hash,Request(),"failed",Attempt,CancellationToken.None);
            Assert.Equal(6,calls); Assert.Equal(5,retry.Passed); Assert.Equal(0,retry.Failed);
            Assert.Equal(6,retry.Attempts.Count);
            Assert.Equal(a.Attempts.Select(x=>x.RunId),retry.Attempts.Take(5).Select(x=>x.RunId));
            Assert.Equal("normal",retry.Attempts.Last().CaseId);
            Assert.Equal(2,retry.Attempts.Last().Attempt);
            Assert.Equal(1,retry.Attempts.Count(x=>x.Status=="failed"));
            await Assert.ThrowsAsync<ArgumentException>(()=>s.RunWithAsync(hash,first,"failed",Attempt,CancellationToken.None));
        }

        [Fact]
        public async Task Cancelled_case_is_unverified_and_untested_selection_leaves_failed_history_unchanged()
        {
            var s=LabelCoverageSession.Create(Profile(),7,1,45,Extended());
            var plan=s.View(); using var stop=new CancellationTokenSource();
            Task<LabelEvidence> Cancel(string id,string? wrong,CancellationToken ct)
            { stop.Cancel(); ct.ThrowIfCancellationRequested(); throw new InvalidOperationException(); }
            var a=await s.RunWithAsync(plan.PlanFingerprint,Request(),"initial",Cancel,stop.Token);
            Assert.Equal(0,a.Passed); Assert.Equal(1,a.Interrupted); Assert.Equal(4,a.NotRun);
            Assert.Equal(a.Cases.Count,a.Unverified);
            Task<LabelEvidence> Pass(string id,string? wrong,CancellationToken ct)
            { var c=LabelSuite.Cases.Single(x=>x.Id==id); return Task.FromResult(new LabelEvidence(id,true,c.Expected,c.Remaining,c.Path.ToArray(),Request())); }
            var b=await s.RunWithAsync(plan.PlanFingerprint,Request(),"untested",Pass,CancellationToken.None);
            Assert.Equal(5,b.Passed); Assert.Equal(6,b.Attempts.Count); Assert.Equal("interrupted",b.Attempts[0].Status);
            await Assert.ThrowsAsync<ArgumentException>(()=>s.RunWithAsync(new string('0',64),Request(),"failed",Pass,CancellationToken.None));
        }

        [Fact]
        public async Task Worst_case_retry_ledger_fits_Mcp_envelope_and_truncation_is_explicit()
        {
            Assert.Throws<ArgumentException>(()=>LabelCoverageSession.Create(Profile(),1,3,120,Array.Empty<string>()));
            var session=LabelCoverageSession.Create(Profile(),1,2,120,Array.Empty<string>());
            string hash=session.View().PlanFingerprint;
            Task<LabelEvidence> Overflow(string id,string? wrong,CancellationToken ct)
                =>Task.FromResult(new LabelEvidence(id,true,"fake",0,Enumerable.Repeat("fake",1000).ToArray(),Request()));
            await session.RunWithAsync(hash,Request(),"initial",Overflow,CancellationToken.None);
            await session.RunWithAsync(hash,Request(),"failed",Overflow,CancellationToken.None);
            var report=await session.RunWithAsync(hash,Request(),"failed",Overflow,CancellationToken.None);
            Assert.Equal(48,report.Attempts.Count);
            Assert.Equal(16,report.Failed);
            Assert.Equal(0,report.Passed);
            Assert.All(report.Attempts,a=>{Assert.True(a.PathTruncated);Assert.Equal(8,a.ActualPath.Count);});
            Assert.All(report.Cases.Where(c=>c.Status=="failed"),c=>Assert.True(c.PathTruncated));
            string json=System.Text.Json.JsonSerializer.Serialize(report,new System.Text.Json.JsonSerializerOptions
                { PropertyNamingPolicy=System.Text.Json.JsonNamingPolicy.CamelCase });
            Assert.True(json.Length<=65536,"MCP envelope exceeded: "+json.Length);
            Assert.Equal(48,(await session.RunWithAsync(hash,Request(),"failed",Overflow,CancellationToken.None)).Attempts.Count);
        }

        [Fact]
        public async Task Unexpected_observed_path_never_qualifies_even_if_runner_claims_pass()
        {
            var s=LabelCoverageSession.Create(Profile(),99,1,30,Extended().Concat(new[]{"misread","no-read","timeout","reconnect"}).ToArray());
            var a=await s.RunWithAsync(s.View().PlanFingerprint,Request(),"initial",
                (id,wrong,ct)=>Task.FromResult(new LabelEvidence(id,true,"fake",0,new[]{"fake"},Request())),CancellationToken.None);
            Assert.Equal(0,a.Passed); Assert.Equal(1,a.Failed);
            Assert.DoesNotContain(a.Cases.Single(x=>x.CaseId=="normal").ObservedBranches,b=>b==a.Cases.Single(x=>x.CaseId=="normal").ExpectedBranches[0]);
        }
    }
}
