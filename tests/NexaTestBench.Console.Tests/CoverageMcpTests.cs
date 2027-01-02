using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using NexaTestBench.ConsoleHost;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Console.Tests
{
    public sealed class CoverageMcpTests
    {
        static JsonObject Plan(int seed=5)=>new(){["json"]=LabelProject.Sample(LabelTemplate.Combined),["seed"]=seed,["rounds"]=1,["timeoutSeconds"]=10,
            ["excludeCaseIds"]=new JsonArray(LabelSuite.Cases.Concat(LabelSuite.ExtendedCases).Where(c=>c.Id!="normal").Select(c=>(JsonNode?)JsonValue.Create(c.Id)).ToArray())};
        static JsonObject Run(string hash,string id)=>new(){["planFingerprint"]=hash,["requestId"]=id,["confirm"]=true,["resetConfirmed"]=true};
        [Fact]
        public void Plan_is_read_only_and_execution_requires_host_permission_and_explicit_reset()
        {
            var host=new CoverageMcp();
            var a=Assert.IsType<CoverageReport>(host.Call("tb_coverage_plan",Plan(),CancellationToken.None));
            Assert.Equal(0,a.Executed);
            Assert.Throws<InvalidOperationException>(()=>host.Call("tb_coverage_run",Run(a.PlanFingerprint,Guid.NewGuid().ToString("N")),CancellationToken.None));
            var enabled=new CoverageMcp(true);
            var b=Assert.IsType<CoverageReport>(enabled.Call("tb_coverage_plan",Plan(),CancellationToken.None));
            var req=Run(b.PlanFingerprint,Guid.NewGuid().ToString("N")); req["resetConfirmed"]=false;
            Assert.Throws<ArgumentException>(()=>enabled.Call("tb_coverage_run",req,CancellationToken.None));
            var bad=Plan();bad["rounds"]="1";
            Assert.Throws<ArgumentException>(()=>enabled.Call("tb_coverage_plan",bad,CancellationToken.None));
        }
        [Fact]
        public void Duplicate_execution_is_idempotent_and_conflicting_plan_is_refused()
        {
            var host=new CoverageMcp(true);
            var a=Assert.IsType<CoverageReport>(host.Call("tb_coverage_plan",Plan(),CancellationToken.None));
            var b=Assert.IsType<CoverageReport>(host.Call("tb_coverage_plan",Plan(6),CancellationToken.None));
            string id=Guid.NewGuid().ToString("N");
            var first=Assert.IsType<CoverageReport>(host.Call("tb_coverage_run",Run(a.PlanFingerprint,id),CancellationToken.None));
            Assert.Equal(1,first.Passed);
            var replay=Assert.IsType<CoverageReport>(host.Call("tb_coverage_run",Run(a.PlanFingerprint,id),CancellationToken.None));
            Assert.Equal(first.Attempts.Single().RunId,replay.Attempts.Single().RunId);
            Assert.Throws<ArgumentException>(()=>host.Call("tb_coverage_run",Run(b.PlanFingerprint,id),CancellationToken.None));
            var repeat=Assert.IsType<CoverageReport>(host.Call("tb_coverage_plan",Plan(),CancellationToken.None));
            Assert.Equal(1,repeat.Passed);
            var retry=Run(a.PlanFingerprint,Guid.NewGuid().ToString("N"));retry["selection"]="failed";
            var result=Assert.IsType<CoverageReport>(host.Call("tb_coverage_retest",retry,CancellationToken.None));
            Assert.Single(result.Attempts);
        }
    }
}
