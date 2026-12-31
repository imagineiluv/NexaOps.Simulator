// Stage B acceptance contract. Not registered in Phase A.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class CanonicalMapAdmissionAcceptanceTests
    {
        private const string Raw=@"{""schema"":""nexa-scenario/0.1"",""id"":""bound"",""name"":""Bound"",
            ""participants"":[{""id"":""client"",""name"":""Client""},{""id"":""eq"",""name"":""PLC""}],
            ""modes"":[{""id"":""target"",""name"":""Target"",""target"":[""eq""],""hide"":[], ""caution"":false}],
            ""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""client"",""server"":""eq"",""kind"":""mc3e"",""address"":""127.0.0.1:57001"",""signals"":true,""nativeDefinition"":""native.xml""}],
            ""nativePlcBindings"":{""version"":1,""references"":[{""alias"":""Ready.RUN"",""linkId"":""plc"",""deviceId"":""EQ01"",""block"":""Ready"",""item"":""RUN"",""kind"":""signal""}]},
            ""scenarios"":[{""id"":""T"",""name"":""Write"",""prep"":""Confirm isolation"",""steps"":[{""t"":0,""from"":""client"",""to"":""eq"",""sig"":""Ready.RUN"",""on"":true,""text"":""Run""}]}]}";
        private static string Map(string head)=>
            $@"<PLCDriver><BlockMap><Block Name=""Ready"" DeviceCode=""M"" HeadDevice=""{head}"" Points=""1""><Item Name=""RUN"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block></BlockMap></PLCDriver>";

        [Fact]
        public void Map_changed_same_path_after_profile_open_blocks_connect_before_factory()=>WithProfile((model,path,map,fake)=>
        {
            Assert.Equal("M100",model.Profile!.Profile.Signals["Ready.RUN"]);
            var time=File.GetLastWriteTimeUtc(map);
            File.WriteAllText(map,Map("101"));
            File.SetLastWriteTimeUtc(map,time); // same bytes length and timestamp
            Assert.Equal(Raw,File.ReadAllText(path));
            model.Connect(Assert.Single(model.Links));
            Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
            Assert.False(model.CanStart);Assert.Equal("M100",model.Profile!.Profile.Signals["Ready.RUN"]);
        });

        [Fact]
        public void Map_changed_inside_start_confirmation_blocks_execute_without_rebinding_or_sending()=>WithProfile((model,path,map,fake)=>
        {
            var link=Assert.Single(model.Links);
            model.Connect(link);Assert.Equal(1,fake.Opens);
            Assert.True(model.CanStart);
            int confirmed=0;
            model.ConfirmStart=_=>{confirmed++;File.WriteAllText(map,Map("101"));return true;};
            model.StartAsync().GetAwaiter().GetResult();
            Assert.Equal(1,confirmed);Assert.Equal(1,fake.Opens);Assert.Equal(0,fake.Sends);
            Assert.Null(model.Record);Assert.Equal("M100",model.Profile!.Profile.Signals["Ready.RUN"]);
            Assert.True(link.Item.Status.IsOpen); // never auto-disconnect on stale configuration
        });

        [Fact]
        public void Missing_map_does_not_offer_bogus_legacy_bit_repair_or_connect()=>WithProfile((model,path,map,fake)=>
        {
            File.Delete(map);
            Assert.False(model.Open(path));Assert.Null(model.PendingRepair);
            model.Connect(Assert.Single(model.Links));Assert.Equal(0,fake.Opens);
        });

        private static void WithProfile(Action<BenchViewModel,string,string,CountingSignalFake> action)=>PreviewTests.OnSta(()=>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            BenchViewModel? model=null;
            try
            {
                string bundles=Path.Combine(root,"bundled"),selected=Path.Combine(root,"selected");
                Directory.CreateDirectory(bundles);Directory.CreateDirectory(selected);
                string profile=Path.Combine(selected,"bound.json"),map=Path.Combine(selected,"native.xml");
                File.WriteAllText(profile,Raw);File.WriteAllText(map,Map("100"));
                var fake=new CountingSignalFake();
                model=new BenchViewModel(bundles,Path.Combine(root,"data"),_=>{fake.Opens++;return fake;},a=>a()){Confirm=(_,_)=>true};
                Assert.True(model.Open(profile));
                action(model,profile,map,fake);
            }
            finally
            {
                if(model is not null)model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Directory.Delete(root,true);
            }
        });
        private sealed class CountingSignalFake:ISignalLink
        {
            public int Opens,Sends;
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted {add{} remove{}}
            public event Action<IReadOnlyDictionary<string,bool>>? SignalsChanged {add{} remove{}}
            public event Action<IReadOnlyList<string>>? SignalsRead {add{} remove{}}
            public void Start()=>StatusChanged?.Invoke(new(ConnectionState.Connected));
            public Task SetAsync(string signal,bool on,CancellationToken token){Sends++;return Task.CompletedTask;}
            public Task<bool> ReadAsync(string signal,CancellationToken token)=>Task.FromResult(false);
            public ValueTask DisposeAsync()=>default;
        }
    }
}
