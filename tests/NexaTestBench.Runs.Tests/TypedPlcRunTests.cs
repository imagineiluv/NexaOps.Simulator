using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    public sealed class TypedPlcRunTests
    {
        [Fact]
        public void Both_roles_execute_typed_map_values_and_legacy_bits()
        {
            var read = ProfileFile.Read(@"
            {""schema"":""nexa-scenario/0.1"",""id"":""typed"",""name"":""Native MAP"",
             ""participants"":[{""id"":""hcm"",""name"":""HCM""},{""id"":""eq"",""name"":""EQ""}],
             ""modes"":[{""id"":""hcm"",""name"":""HCM"",""target"":[""hcm""],""hide"":[],""caution"":false},{""id"":""eq"",""name"":""EQ"",""target"":[""eq""],""hide"":[],""caution"":false}],
             ""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""hcm"",""server"":""eq"",""kind"":""mc3e"",""signals"":true,""address"":""127.0.0.1:1""}],
             ""signals"":{""Ready"":""B1A0""},
             ""plcItems"":{""Lot"":{""address"":""D2001"",""representation"":""A"",""points"":10},
                         ""MainLot"":{""address"":""D1023"",""representation"":""A"",""points"":10},
                         ""Run"":{""address"":""W1000.1"",""representation"":""BIT"",""points"":1},
                         ""Count"":{""address"":""ZR102"",""representation"":""I"",""points"":2}},
             ""scenarios"":[{""id"":""P01"",""name"":""Typed transfer"",""fresh"":true,""steps"":[
                 {""t"":0.2,""from"":""hcm"",""to"":""eq"",""plcItem"":""Lot"",""plcValue"":""LOT-001"",""text"":""LOT"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.4,""from"":""eq"",""to"":""hcm"",""plcItem"":""Run"",""plcValue"":""1"",""text"":""RUN"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.6,""from"":""hcm"",""to"":""eq"",""plcItem"":""MainLot"",""plcValue"":""MAIN-002"",""text"":""MAIN"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":0.8,""from"":""eq"",""to"":""hcm"",""plcItem"":""Count"",""plcValue"":""65536"",""text"":""Count"",""expect"":""Exact"",""limit"":""5초""},
                 {""t"":1.0,""from"":""hcm"",""to"":""eq"",""sig"":""Ready"",""on"":true,""text"":""Ready"",""expect"":""ON"",""limit"":""5초""},
                 {""t"":1.2,""from"":""hcm"",""to"":""eq"",""sig"":""Ready"",""on"":false,""text"":""Ready"",""expect"":""OFF"",""limit"":""5초""}]}]}
            ");
            Assert.True(read.Profile is not null, string.Join("\n",read.Problems));
            Profile profile = read.Profile!;
            int port = MirrorTests.FreePort();
            var pump = new Pump();
            var first = Desk(); var second = Desk();
            RunRecord[] results = pump.Run(async () =>
            {
                Task<RunRecord> eq = Run(second, "eq"), hcm = Run(first, "hcm");
                try { return await Task.WhenAll(eq,hcm); }
                finally { await Task.WhenAll(first.DisposeAsync().AsTask(),second.DisposeAsync().AsTask()); }
            });
            Assert.All(results, record => {
                Assert.True(record.Verdict == RunVerdict.Pass,
                    string.Join("\n",record.Steps.Select(step=>$"{step.Index} {step.Result} {step.Mark} {step.Why}")));
                foreach (var item in new[]{(0,"LOT-001"),(1,"1"),(2,"MAIN-002"),(3,"65536")})
                {
                    var check=Assert.Single(record.Of(item.Item1)!.Checks);
                    Assert.Equal(item.Item2,check.Actual);Assert.Equal(ValueState.Same,check.State);
                }
                Assert.Empty(record.LeftOn);
            });

            LinkDesk Desk() => new(new LinkChanges(Path.Combine(Path.GetTempPath(), $"typed-{Guid.NewGuid():N}.json")), callback => pump.Post(_=>callback(),null));
            Task<RunRecord> Run(LinkDesk desk,string modeName)
            {
                TestMode mode = profile.Modes.Single(x=>x.Id==modeName);
                foreach(LinkItem link in desk.ItemsOf(profile,mode)) link.Setup.Set(LinkSetup.PortField,port.ToString());
                return new ScenarioRun(desk,new ScenarioPlan(profile,mode,profile.Scenarios[0])) { IsConfirmed=true }.RunAsync();
            }
        }
    }
}
