using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaSimulator.Secs;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public sealed class NativeSecsInteropTests
    {
        [Theory]
        [InlineData(1,true)]
        [InlineData(3600,true)]
        [InlineData(0,false)]
        [InlineData(3601,false)]
        public void Native_session_validator_and_selected_testbench_settings_share_timer_bounds(int timer,bool valid)
        {
            Assert.Equal(valid,new SecsSessionSettings { T3=timer }.Problem() is null);
            var inspection=NativeSimulatorConfigInspector.Inspect(@"devices:
  - name: P
    listenAddress: 127.0.0.1
    port: 53001
    mapFile: fake.xml",$@"secs:
  - name: S
    role: host
    mode: active
    address: 127.0.0.1
    port: 53002
    t3: {timer}","P","S");
            Assert.Equal(valid,inspection.CanMapTransport);
            if(valid) Assert.Equal(timer.ToString(System.Globalization.CultureInfo.InvariantCulture),inspection.Hsms!.Options.Single(o=>o.Name=="T3").Value);
            else Assert.Null(inspection.Hsms);
        }

        [Fact]
        public void Native_ascii_padding_is_not_silently_converted_to_empty_outgoing_value()
        {
            const string smd=@"<SECSMessage>
  <Start><Header><MessageName>Start</MessageName><Stream>2</Stream><Function>41</Function><Direction>H-&gt;E</Direction><Wait>True</Wait></Header><DataItem><A ItemName=""RCMD"" Count=""3"" Fixed=""False"">   </A></DataItem></Start>
  <Answer><Header><MessageName>Answer</MessageName><Stream>2</Stream><Function>42</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><B ItemName=""HCACK"" Count=""1"" Fixed=""True"">0</B></DataItem></Answer>
</SECSMessage>";
            const string yaml=@"name: synthetic
start: manual
steps:
  - send: Start
    reply: Answer
    values: true";
            NativeWorkflowImportResult Import(string xml)=>NativeWorkflowImporter.Import(new NativeWorkflowImportRequest
            {
                SecsScenario=new("synthetic.scenario.yaml",yaml),
                SecsSmd=new("synthetic.smd",xml),
                SecsOwner=NativeSecsOwner.TcHost,
                SecsT3Seconds=3
            });
            var malformed=Import(smd);
            Assert.False(malformed.IsSuccess);
            Assert.Contains(malformed.Diagnostics,d=>d.Code=="SECS.SMD_VALUE");
            var valid=Import(smd.Replace(">   </A>",">ABC</A>"));
            Assert.True(valid.IsSuccess,string.Join("; ",valid.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            Assert.Equal("ABC",(string?)JsonNode.Parse(valid.DraftJson!)!["scenarios"]![0]!["steps"]![0]!["items"]![0]![1]);
        }
        [Fact]
        public void Explicit_literal_override_does_not_evaluate_native_dynamic_smd_placeholder()
        {
            const string smd = @"<SECSMessage>
  <Start><Header><MessageName>Start</MessageName><Stream>2</Stream><Function>41</Function><Direction>H-&gt;E</Direction><Wait>True</Wait></Header><DataItem><A ItemName=""RCMD"" Count=""30"" Fixed=""False"">{now}</A></DataItem></Start>
  <Answer><Header><MessageName>Answer</MessageName><Stream>2</Stream><Function>42</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><B ItemName=""HCACK"" Count=""1"" Fixed=""True"">0x00</B></DataItem></Answer>
</SECSMessage>";
            Assert.True(SmdFile.Parse(smd).Messages[0].Body!.HasPlaceholder);
            const string yaml = @"name: synthetic
start: manual
steps:
  - send: Start
    reply: Answer
    values: true";
            NativeWorkflowImportResult Import(string scenario)=>NativeWorkflowImporter.Import(new NativeWorkflowImportRequest
            {
                SecsScenario=new("synthetic.scenario.yaml",scenario),
                SecsSmd=new("synthetic.smd",smd),
                SecsOwner=NativeSecsOwner.TcHost,
                SecsT3Seconds=3
            });
            var dynamic=Import(yaml);
            Assert.False(dynamic.IsSuccess);
            Assert.Contains(dynamic.Diagnostics,d=>d.Code=="SECS.SMD_VALUE");
            var literal=Import(yaml+"\n    set: { RCMD: DEMO_LITERAL }");
            Assert.True(literal.IsSuccess,string.Join("; ",literal.Diagnostics.Select(d=>d.Code+" "+d.Message)));
            JsonNode draft=JsonNode.Parse(literal.DraftJson!)!;
            var first=draft["scenarios"]![0]!["steps"]![0]!;
            Assert.Equal("DEMO_LITERAL",(string?)first["items"]![0]![1]);
        }
    }
}
