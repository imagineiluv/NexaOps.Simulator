using System;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    public class WorkflowQualityTests
    {
        static JsonObject Node(string id,string type,params string[] props)
        {
            var p=new JsonObject();
            for(int i=0;i<props.Length;i+=2)p[props[i]]=props[i+1];
            return new JsonObject{["id"]=id,["typeId"]=type,["properties"]=p};
        }
        static JsonObject Edge(string a,string b,string port="out")=>new JsonObject{["from"]=new JsonObject{["nodeId"]=a,["portId"]=port},["to"]=new JsonObject{["nodeId"]=b}};
        static JsonObject Graph(string id,JsonObject[] nodes,params JsonObject[] edges)=>new JsonObject{["metadata"]=new JsonObject{["id"]=id},["graph"]=new JsonObject{["nodes"]=new JsonArray(nodes),["edges"]=new JsonArray(edges)}};
        static WorkflowQuality.Report Check(JsonObject g,string? library=null,string? spec=null)=>WorkflowQuality.Check(g.ToJsonString(),CancellationToken.None,spec,library);
        [Fact]
        public void RelativeWriteAndBlockMemberConflictsArePotentialNotProven()
        {
            var g=Graph("root",new[]{
                Node("one","plc.write","tag","Block","writes","Status = 1"),
                Node("two","plc.copy","tag","Block","item","Status","fromTag","Other"),
                Node("three","plc.toggle","tag","Block"),
                Node("four","plc.write","tag","Other","item","Unrelated")});
            var rows=Check(g).Findings.Where(x=>x.Rule=="PLC.WRITE_RACE").ToArray();
            Assert.Contains(rows,x=>x.Nodes.SequenceEqual(new[]{"one","two"}));
            Assert.Contains(rows,x=>x.Nodes.Contains("three")&&x.Nodes.Contains("two"));
            Assert.All(rows,x=>Assert.Equal("review",x.Severity));
            Assert.DoesNotContain(rows,x=>x.Nodes.Contains("four"));
        }
        [Fact]
        public void ReciprocalWaitNeedsMatchedProducerNotTimeoutOnly()
        {
            var g=Graph("root",new[]{Node("a","plc.wait","tag","X"),Node("b","plc.wait","tag","Y"),Node("x","plc.write","tag","X"),Node("y","plc.write","tag","Y")},Edge("a","y","timeout"),Edge("b","x","matched"));
            Assert.DoesNotContain(Check(g).Findings,x=>x.Rule=="PLC.MUTUAL_WAIT");
            g["graph"]!["edges"]![0]!["from"]!["portId"]="matched";
            Assert.Contains(Check(g).Findings,x=>x.Rule=="PLC.MUTUAL_WAIT"&&x.Severity=="review");
        }
        [Fact]
        public void NestedHazardsUseQualifiedNodesWithoutInterlockSpecification()
        {
            var g=Graph("root",new[]{Node("call","flow.call","workflow","child")});
            var child=Graph("child",new[]{Node("a","plc.wait","tag","X"),Node("b","plc.wait","tag","Y"),Node("x","plc.write","tag","X"),Node("y","plc.write","tag","Y"),Node("copy","plc.copy","tag","X","fromTag","other")},Edge("a","y","matched"),Edge("b","x","matched"));
            var rows=Check(g,new JsonArray(child).ToJsonString()).Findings;
            Assert.Contains(rows,x=>x.Rule=="PLC.MUTUAL_WAIT"&&x.Nodes.All(n=>n.StartsWith("call/")));
            Assert.Contains(rows,x=>x.Rule=="PLC.TIMEOUT"&&x.Nodes.Contains("call/a"));
            Assert.Contains(rows,x=>x.Rule=="PLC.WRITE_RACE"&&x.Nodes.All(n=>n.StartsWith("call/")));
        }
        [Fact]
        public void CrossCallWriteRaceIsPotentialButOrderedCallsAreNotParallel()
        {
            var first=Graph("first",new[]{Node("write","plc.write","tag","X")});
            var second=Graph("second",new[]{Node("write","plc.copy","tag","X","fromTag","Y")});
            string library=new JsonArray(first,second).ToJsonString();
            var root=Graph("root",new[]{Node("a","flow.call","workflow","first"),Node("b","flow.call","workflow","second")});
            Assert.Contains(Check(root,library).Findings,x=>x.Rule=="PLC.WRITE_RACE"&&x.Nodes.SequenceEqual(new[]{"a/write","b/write"}));
            root["graph"]!["edges"]!.AsArray().Add(Edge("a","b"));
            Assert.DoesNotContain(Check(root,library).Findings,x=>x.Rule=="PLC.WRITE_RACE");
        }
        [Fact]
        public void ExplicitInvalidBoundsAreDetectedButNormalWaitAndRepeatAreNotErrors()
        {
            var g=Graph("root",new[]{Node("delay","delay","ms","-1"),Node("repeat","flow.repeat","count","0","workflow","child"),Node("wait","plc.wait","timeoutMs","5000","tag","X")},Edge("delay","repeat"),Edge("repeat","wait","done"));
            var rows=Check(g).Findings;
            Assert.Contains(rows,x=>x.Rule=="PLC.DELAY_BOUND"&&x.Nodes.Contains("delay"));
            Assert.Contains(rows,x=>x.Rule=="PLC.REPEAT_BOUND"&&x.Nodes.Contains("repeat"));
            g["graph"]!["nodes"]![0]!["properties"]!["ms"]="100";
            g["graph"]!["nodes"]![1]!["properties"]!["while"]="$index <= 5";
            Assert.DoesNotContain(Check(g).Findings,x=>x.Severity=="error");
        }
        [Fact]
        public void TimeoutRouteThatBypassesKnownMatchedResetRemainsReview()
        {
            var g=Graph("root",new[]{Node("wait","plc.wait","tag","Ack"),Node("reset","plc.write","tag","Req","item","Request","value","0"),Node("log","log","message","timeout")},Edge("wait","reset","matched"),Edge("wait","log","timeout"));
            g["metadata"]!["extensions"]=new JsonObject{["nexa.plcemu"]=new JsonObject{["trigger"]=new JsonObject{["on"]="write",["tag"]="Req",["item"]="Request",["op"]="eq",["value"]="1"}}};
            Assert.Contains(Check(g).Findings,x=>x.Rule=="PLC.RECOVERY_PATH"&&x.Nodes.SequenceEqual(new[]{"wait","reset"}));
            g["graph"]!["edges"]!.AsArray().Add(Edge("log","reset"));
            g["graph"]!["nodes"]![1]!["joinPolicy"]="any";
            Assert.DoesNotContain(Check(g).Findings,x=>x.Rule=="PLC.RECOVERY_PATH");
        }
        [Fact]
        public void DiagnosticBudgetMarksTailPartialRatherThanClaimingComplete()
        {
            var g=Graph("root",Enumerable.Range(0,35).Select(i=>Node("node"+i+new string('x',100),"plc.write","tag","X")).ToArray());
            var report=Check(g);
            Assert.True(report.Truncated);
            Assert.InRange(report.Findings.Length,1,200);
            Assert.False(report.Executed);
        }
        [Fact]
        public void CancelledAnalysisNeverReturnsAPass()
        {
            var g=Graph("root",new[]{Node("one","delay","ms","100")});
            Assert.Throws<OperationCanceledException>(()=>WorkflowQuality.Check(g.ToJsonString(),new CancellationToken(true)));
        }
    }
}