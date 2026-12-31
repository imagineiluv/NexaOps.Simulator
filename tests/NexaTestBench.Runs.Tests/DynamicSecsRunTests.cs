using System;
using System.Linq;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;
using static NexaTestBench.Shared.DynamicSecsFixture;

namespace NexaTestBench.Runs.Tests
{
    public sealed class DynamicSecsRunTests
    {
        private static (MessageWork Worker,Step Step,RunValues Values) Prepare(bool exact=false)
        {
            var read=ProfileFile.Read(DynamicDocument(exact).ToJsonString());
            Assert.Empty(read.Problems);
            var p=read.Profile!;
            var values=new RunValues();
            var work=new MessageWork(p,p.Modes.Single(),values);
            return (work,p.Scenarios.Single().Steps[0],values);
        }
        private static HsmsMessage Incoming(int count,uint data=1,bool wait=true,string? actualRole="host",bool session=true)=>
            new(new SecsMessage(6,11,wait,Item.L(Item.U4(data),
                Item.L(Enumerable.Range(0,count).Select(i=>Item.L(Item.U4((uint)(i+1)),Item.A("actual"+i))).ToList())))) { LocalSecsRole=actualRole,SessionEpoch=session?Guid.NewGuid():(Guid?)null };

        [Theory]
        [InlineData(0)]
        [InlineData(1)]
        [InlineData(2)]
        public void Dynamic_receive_checks_shape_and_actual_indexed_evidence_without_value_reuse(int count)
        {
            var (worker,step,values)=Prepare();
            var received=Incoming(count);
            var checks=worker.Compare(step,received,true);
            Assert.NotEmpty(checks);
            Assert.DoesNotContain(checks,c=>c.State==ValueState.Different||c.State==ValueState.Taken);
            Assert.DoesNotContain(checks,c=>c.Name=="DATAID"||c.Name.Contains("REPORTS["));
            var content=worker.ContentOf(step,received);
            Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture),content.Rows.Single(f=>f.Key=="REPORTS.#").Value);
            Assert.Null(values.Find("DATAID","1"));
            Assert.Null(values.Find("REPORTS[1].VALUE","actual0"));
            Assert.Throws<InvalidOperationException>(()=>worker.Build(step,null,true));
        }

        [Fact]
        public void Native_values_true_only_checks_literal_outside_repeat()
        {
            var (worker,step,values)=Prepare(exact:true);
            var bad=worker.Compare(step,Incoming(2,99),true);
            Assert.Contains(bad,c=>c.Name=="DATAID"&&c.State==ValueState.Different);
            Assert.DoesNotContain(bad,c=>c.State==ValueState.Taken);
            Assert.Null(values.Find("DATAID","1"));
            Assert.DoesNotContain(worker.Compare(step,Incoming(1),true),c=>c.State==ValueState.Different);
        }

        [Theory]
        [InlineData(null)]
        [InlineData("equipment")]
        [InlineData("listen")]
        public void Native_receive_effective_wire_role_cannot_be_assumed_from_static_profile_or_socket_mode(string? effective)
        {
            var (worker,step,values)=Prepare();
            Assert.Contains(worker.Compare(step,Incoming(1,actualRole:effective),true),c=>c.State==ValueState.Different);
            Assert.Null(values.Find("REPORTS[1].VALUE","actual0"));
        }

        [Fact]
        public void Dynamic_observation_without_actual_opened_session_epoch_is_not_wire_evidence()
        {
            var (worker,step,values)=Prepare();
            var message=Incoming(1,session:false);
            Assert.Contains(worker.Compare(step,message,true),check=>check.State==ValueState.Different&&check.Name=="Opened HSMS session");
            Assert.DoesNotContain(worker.ContentOf(step,message).Rows,row=>row.Key=="REPORTS.#");
            Assert.Null(values.Find("DATAID","1"));
        }

        [Fact]
        public void Wrong_W_bit_function_or_malformed_item_never_passes_dynamic_check()
        {
            var (worker,step,values)=Prepare();
            Assert.Contains(worker.Compare(step,Incoming(1,wait:false),true),c=>c.State==ValueState.Different);
            var abort=new HsmsMessage(new SecsMessage(6,0,false,null)){LocalSecsRole="host",SessionEpoch=Guid.NewGuid()};
            Assert.Contains(worker.Compare(step,abort,false),c=>c.State==ValueState.Different);
            var malformed=new HsmsMessage(new SecsMessage(6,11,true,Item.L(Item.U4(1),Item.L(Item.L(Item.A("wrong"),Item.U4(1)))))){LocalSecsRole="host",SessionEpoch=Guid.NewGuid()};
            Assert.Contains(worker.Compare(step,malformed,true),c=>c.State==ValueState.Different);
            Assert.DoesNotContain(worker.ContentOf(step,malformed).Rows,row=>row.Key.StartsWith("REPORTS[",StringComparison.Ordinal));
            Assert.Null(values.Find("REPORTS[1].VALUE","actual0"));
        }
    }
}