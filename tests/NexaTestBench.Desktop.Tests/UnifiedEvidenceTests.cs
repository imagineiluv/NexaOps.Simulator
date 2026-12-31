using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class UnifiedEvidenceTests
    {
        private static ScenarioPlan Plan()
        {
            var profile=ProfileFile.Open(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.json")).Profile!;
            return new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0]);
        }

        [Fact]
        public void Recorded_plc_and_secs_steps_are_shared_with_missing_data_kept_unknown()
        {
            var plan=Plan();var run=new RunRecord(plan,DateTimeOffset.UtcNow,Array.Empty<string>());
            int plc=plan.Visible.First(i=>plan.Scenario.Steps[i].Signal is not null);
            int secs=plan.Visible.First(i=>plan.Scenario.Steps[i].Message is not null);
            run.Add(new StepRecord(plc,StepResult.Pass,1.25));
            run.Add(new StepRecord(secs,StepResult.Fail,1.75){Why="observed mismatch"});
            var rows=UnifiedEvidence.StepRows(run);
            Assert.Equal("PLC",rows.Single(row=>row.Index==plc).Protocol);
            Assert.Equal("SECS",rows.Single(row=>row.Index==secs).Protocol);
            Assert.Equal(1.25,rows.Single(row=>row.Index==plc).ActualTime);
            Assert.Equal("observed mismatch",rows.Single(row=>row.Index==secs).Evidence);
            Assert.All(rows.Where(row=>row.Index!=plc&&row.Index!=secs),row=>Assert.Null(row.ActualTime));
        }

        [Fact]
        public void Actual_wire_file_combines_protocols_by_timestamp_without_inferred_step_correlation()
        {
            var plan=Plan();var dir=Path.Combine(Path.GetTempPath(),"evidence-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            try
            {
                var path=Path.Combine(dir,"wire.jsonl");
                File.WriteAllLines(path,new[]{
                    "{\"kind\":\"record\",\"schema\":\"nexa-wire/0.1\",\"profile\":\"client-plc-tc-demo\",\"mode\":\"client\",\"scenario\":\"H01\"}",
                    "{\"kind\":\"begin\",\"at\":\"2026-01-01T00:00:00Z\"}",
                    "{\"kind\":\"signal\",\"at\":\"2026-01-01T00:00:02Z\",\"link\":\"plc\",\"signal\":\"StartRequest\",\"on\":true}",
                    "{\"kind\":\"secs\",\"at\":\"2026-01-01T00:00:01Z\",\"link\":\"tc\",\"sent\":true,\"code\":\"S2F41\",\"wait\":true,\"number\":7,\"body\":\"\"}"
                });
                var trace=UnifiedEvidence.Read(plan,path);
                Assert.Equal(new[]{"SECS","PLC"},trace.Rows.Select(row=>row.Protocol));
                Assert.Equal(new[]{0d,1d},trace.Rows.Select(row=>row.RelativeTime));
                Assert.Equal(new long[]{4,3},trace.Rows.Select(row=>row.Line));
            }
            finally{Directory.Delete(dir,true);}
        }
    }
}
