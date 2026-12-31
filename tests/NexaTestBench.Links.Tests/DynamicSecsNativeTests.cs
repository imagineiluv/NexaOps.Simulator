using System.Linq;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaSimulator.Secs;
using Xunit;
using static NexaTestBench.Shared.DynamicSecsFixture;

namespace NexaTestBench.Links.Tests
{
    public sealed class DynamicSecsNativeTests
    {
        [Fact]
        public async Task Actual_native_HSMS_loopback_observes_variable_count_and_preserves_each_ack_identity()
        {
            string smd=SelectedSmd();
            Assert.True(NativeSecsShapeContract.TryCreate(smd,SourceHash,"Event",true,out var contract,out var problem),problem);
            SmdItem native=SmdFile.Parse(smd).Messages.Single().Body!;
            int port=Lab.FreePort();
            var equipmentSetup=Lab.Setup(Lab.Pair,"wait","hsms",port);
            equipmentSetup.Set(LinkOptionNames.SecsRole,"equipment");
            var hostSetup=Lab.Setup(Lab.Pair,"dial","hsms",port);
            hostSetup.Set(LinkOptionNames.SecsRole,"host");
            await using var equipment=new Watched(equipmentSetup);
            await using var host=new Watched(hostSetup);
            await equipment.Until(ConnectionState.Connected,20);
            await host.Until(ConnectionState.Connected,20);
            // UI settings edits must not relabel an existing opened HSMS session's received evidence.
            hostSetup.Set(LinkOptionNames.SecsRole,"equipment");
            Assert.Equal("equipment",hostSetup.ValueOf(LinkOptionNames.SecsRole));
            for(int count=0;count<=2;count++)
            {
                Item body=Item.L(Item.U4(1),Item.L(Enumerable.Range(0,count).Select(i=>Item.L(Item.U4((uint)(i+1)),Item.A("ACTUAL"+i))).ToList()));
                Task sending=equipment.SendAsync(new HsmsMessage(new SecsMessage(6,11,true,body)));
                await Lab.UntilAsync(()=>host.Received.Count==count+1,"dynamic report");
                HsmsMessage inbound=Assert.IsType<HsmsMessage>(host.Received.ElementAt(count));
                Assert.Equal("host",inbound.LocalSecsRole);
                SecsMessage actual=inbound.Message;
                Assert.Empty(SmdCheck.Compare(actual.Root,native,true));
                var observed=contract!.Observe(actual.Root);
                Assert.True(observed.Valid,observed.Problem);
                Assert.Equal(count.ToString(System.Globalization.CultureInfo.InvariantCulture),observed.Fields.Single(row=>row.Key=="REPORTS.#").Value);
                if(count>0)Assert.Equal("ACTUAL"+(count-1),observed.Fields.Single(row=>row.Key==$"REPORTS[{count}].VALUE").Value);
                await host.SendAsync(new HsmsMessage(actual.CreateReply(Item.B(0))));
                await sending;
                await Lab.UntilAsync(()=>equipment.Received.Count==count+1,"dynamic acknowledgement");
                HsmsMessage acknowledged=Assert.IsType<HsmsMessage>(equipment.Received.ElementAt(count));
                Assert.Equal("equipment",acknowledged.LocalSecsRole);
                SecsMessage ack=acknowledged.Message;
                Assert.Equal(actual.SystemBytes,ack.SystemBytes);
                Assert.Equal((byte)12,ack.Function);
                Assert.Equal(Item.B(0),ack.Root);
            }
        }
    }
}