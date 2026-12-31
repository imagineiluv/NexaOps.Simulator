using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using ConnectionState=NexaTestBench.Links.ConnectionState;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class LinkProtocolDetailsTests
    {
        private const string Document=@"{""schema"":""nexa-scenario/0.1"",""id"":""details"",""name"":""Details"",
          ""participants"":[{""id"":""bench"",""name"":""Bench""},{""id"":""remote"",""name"":""Peer""}],
          ""modes"":[{""id"":""test"",""name"":""Test"",""target"":[""remote""],""hide"":[],""caution"":false}],
          ""links"":[
            {""id"":""plc"",""name"":""PLC"",""client"":""bench"",""server"":""remote"",""kind"":""mc3e"",""address"":""127.0.0.1:57301"",""signals"":true},
            {""id"":""secs-a"",""name"":""SECS A"",""client"":""bench"",""server"":""remote"",""kind"":""hsms"",""address"":""127.0.0.1:57302"",""options"":[[""SECS role"",""equipment""],[""SESSION"",""23""]]},
            {""id"":""secs-b"",""name"":""SECS B"",""client"":""remote"",""server"":""bench"",""kind"":""hsms"",""address"":""127.0.0.1:57303""},
            {""id"":""tcp"",""name"":""TCP"",""client"":""bench"",""server"":""remote"",""kind"":""tcp"",""address"":""127.0.0.1:57304""}],
          ""signals"":{""Safe"":""M100""},""safetyOn"":[""Safe""],
          ""plcItems"":{""Qty"":{""address"":""D18608"",""representation"":""I"",""points"":1},""Lot"":{""address"":""D18620"",""representation"":""A"",""points"":5}},
          ""scenarios"":[{""id"":""T"",""name"":""Confirm"",""steps"":[{""t"":0,""at"":""remote"",""label"":""Check"",""text"":""Confirm"",""ask"":""OK?""}]}]}";

        [Fact]
        public void Selection_switches_protocols_and_preserves_global_safety_without_io()=>With((model,plc,secsA,secsB)=>
        {
            LinkRow Row(string id)=>model.Links.Single(r=>r.Item.Setup.Link.Id==id);
            model.SelectedLink=Row("plc");
            Assert.Equal("mc3e",model.SelectedProtocol);
            Assert.Equal(3,model.SelectedSignals.Count);
            Assert.Equal("?",model.SelectedSignals.Single(r=>r.Name=="Safe").Value);
            var qty=model.SelectedSignals.Single(r=>r.Name=="Qty");
            Assert.True(qty.IsTyped);Assert.Equal("D18608",qty.Address);Assert.Contains("I",qty.DataType);
            Assert.Null(qty.ObservedAt);Assert.NotEqual("OFF",qty.Text);
            Assert.Equal(0,plc.Starts);
            model.Connect(Row("plc"));plc.Boolean("Safe",false);plc.Typed("Qty","42");
            Assert.Equal("42",model.SelectedSignals.Single(r=>r.Name=="Qty").Text);
            Assert.NotNull(model.SelectedSignals.Single(r=>r.Name=="Qty").ObservedAt);
            Assert.Null(model.SelectedSignals.Single(r=>r.Name=="Lot").ObservedAt);
            Assert.NotNull(model.SafetyAlarm);

            model.SelectedLink=Row("secs-a");
            Assert.Equal("hsms",model.SelectedProtocol);Assert.Empty(model.SelectedSignals);
            Assert.Contains("Equipment",model.SelectedLinkSummary);Assert.Contains("Active",model.SelectedLinkSummary);
            Assert.Contains("23",model.SelectedLinkSettings);
            Assert.Contains("T3",model.SelectedLinkSettings);
            Assert.Empty(model.SelectedSecsTraffic);Assert.NotNull(model.SafetyAlarm);
            model.SelectedLink=Row("tcp");Assert.Equal("tcp",model.SelectedProtocol);
            Assert.Empty(model.SelectedSignals);Assert.Empty(model.SelectedSecsTraffic);
            model.SelectedLink=Row("plc");Assert.Equal("42",model.SelectedSignals.Single(r=>r.Name=="Qty").Text);
            Assert.NotNull(model.SafetyAlarm);
            Assert.Equal(1,plc.Starts);Assert.Equal(0,plc.Reads);Assert.Equal(0,plc.Writes);
            Assert.Equal(0,secsA.Starts);Assert.Equal(0,secsB.Starts);
            model.Disconnect(Row("plc"));Assert.Equal("?",model.SelectedSignals.Single(r=>r.Name=="Safe").Value);
            Assert.True(model.SelectedSignals.Single(r=>r.Name=="Qty").IsStale);
            Assert.Null(model.SafetyAlarm);
            model.Connect(Row("plc"));Assert.Null(model.SelectedSignals.Single(r=>r.Name=="Qty").ObservedAt);
        });

        [Fact]
        public void Recent_secs_metadata_is_link_specific_bounded_and_distinguishes_attempt_from_rx()=>With((model,plc,secsA,secsB)=>
        {
            LinkRow Row(string id)=>model.Links.Single(r=>r.Item.Setup.Link.Id==id);
            model.Connect(Row("secs-a"));model.Connect(Row("secs-b"));
            var desk=(LinkDesk)typeof(BenchViewModel).GetField("_desk",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(model)!;
            secsA.Receive(new SecsMessage(6,11,true,0x11223344u,Item.A("NO_PAYLOAD_IN_DETAIL")));
            desk.SendAsync(Row("secs-a").Item,new HsmsMessage(new SecsMessage(2,41,true))).GetAwaiter().GetResult();
            secsB.Receive(new SecsMessage(6,11,true,0x11223344u,Item.L()));
            secsB.Receive(new SecsMessage(1,2,false,9u,Item.L()));
            model.SelectedLink=Row("secs-a");
            Assert.Equal(2,model.SelectedSecsTraffic.Count);
            var incoming=model.SelectedSecsTraffic.Single(m=>!m.IsAttempt);
            Assert.Equal("S6F11",incoming.Code);Assert.Equal("1",incoming.W);Assert.Equal("0x11223344",incoming.SystemBytes);
            Assert.DoesNotContain("NO_PAYLOAD_IN_DETAIL",incoming.ToString());
            var attempt=model.SelectedSecsTraffic.Single(m=>m.IsAttempt);
            Assert.Equal("S2F41",attempt.Code);Assert.DoesNotContain("0x00000000",attempt.SystemBytes);
            model.SelectedLink=Row("secs-b");Assert.Equal(2,model.SelectedSecsTraffic.Count);
            Assert.Equal("S1F2",model.SelectedSecsTraffic[0].Code);
            Assert.Contains("Equipment",model.SelectedLinkSummary);Assert.Contains("Passive",model.SelectedLinkSummary);
            for(uint i=1;i<=100;i++)secsB.Receive(new SecsMessage(1,2,false,i,Item.L()));
            Assert.InRange(model.SelectedSecsTraffic.Count,1,64);
            Assert.Equal("0x00000064",model.SelectedSecsTraffic[0].SystemBytes);
            Assert.Equal(1,secsA.Sends);Assert.Equal(0,secsB.Sends);
            secsB.Report(ConnectionState.Waiting);secsB.Report(ConnectionState.Connected);
            Assert.Empty(model.SelectedSecsTraffic); // new communication epoch, retired history never appears current
            secsB.FailNextSend=true;
            Assert.Throws<InvalidOperationException>(()=>desk.SendAsync(Row("secs-b").Item,new HsmsMessage(new SecsMessage(2,41,true))).GetAwaiter().GetResult());
            var failedAttempt=Assert.Single(model.SelectedSecsTraffic);Assert.True(failedAttempt.IsAttempt);
            Assert.DoesNotContain("0x00000000",failedAttempt.SystemBytes);
            model.SelectedLink=Row("plc");Assert.Empty(model.SelectedSecsTraffic);
        });

        [Fact]
        public void Wpf_pane_visibility_and_selection_track_actual_selected_link()=>With((model,plc,secsA,secsB)=>
        {
            var page=new LinkPage{DataContext=model};
            var table=(System.Windows.Controls.DataGrid)page.FindName("LinkTable");
            var plcPane=(System.Windows.FrameworkElement)page.FindName("PlcDetails");
            var secsPane=(System.Windows.FrameworkElement)page.FindName("SecsDetails");
            var plcGrid=(System.Windows.Controls.DataGrid)page.FindName("SignalList");
            var secsGrid=(System.Windows.Controls.DataGrid)page.FindName("SecsMessageList");
            void Choose(string id)
            {
                table.SelectedItem=model.Links.Single(r=>r.Item.Setup.Link.Id==id);
                page.Measure(new System.Windows.Size(1120,680));page.Arrange(new System.Windows.Rect(0,0,1120,680));page.UpdateLayout();
                RunTests.Settle();page.UpdateLayout();
                Assert.Equal(id,model.SelectedLink!.Item.Setup.Link.Id);
            }
            Choose("plc");Assert.Equal(System.Windows.Visibility.Visible,plcPane.Visibility);Assert.Equal(System.Windows.Visibility.Collapsed,secsPane.Visibility);
            Assert.Equal(3,plcGrid.Items.Count);
            Choose("secs-a");Assert.Equal(System.Windows.Visibility.Collapsed,plcPane.Visibility);Assert.Equal(System.Windows.Visibility.Visible,secsPane.Visibility);
            Assert.Empty(plcGrid.Items);Assert.Empty(secsGrid.Items);
            Choose("tcp");Assert.Equal(System.Windows.Visibility.Collapsed,plcPane.Visibility);Assert.Equal(System.Windows.Visibility.Collapsed,secsPane.Visibility);
            Choose("plc");Assert.Equal(3,plcGrid.Items.Count);
            Assert.Equal(0,plc.Starts+secsA.Starts+secsB.Starts);
        });
        private static void With(Action<BenchViewModel,PlcFake,SecsFake,SecsFake> run)=>PreviewTests.OnSta(()=>
        {
            string root=Path.Combine(Path.GetTempPath(),"nexa-link-detail-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            BenchViewModel? model=null;
            try
            {
                string path=Path.Combine(root,"details.json");File.WriteAllText(path,Document.Replace("SESSION",LinkOptionNames.Session));
                var plc=new PlcFake();var a=new SecsFake();var b=new SecsFake();
                model=new BenchViewModel(root,Path.Combine(root,"data"),setup=>setup.Link.Id=="plc"?plc:setup.Link.Id=="secs-a"?a:b,action=>action()){Confirm=(_,_)=>true};
                Assert.True(model.Open(path),model.Notice);
                run(model,plc,a,b);
            }
            finally{if(model is not null)model.DisposeAsync().AsTask().GetAwaiter().GetResult();Directory.Delete(root,true);}
        });

        private sealed class PlcFake:ISignalLink,ITypedPlcLink
        {
            public int Starts,Reads,Writes;
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted { add{} remove{} }
            public event Action<IReadOnlyDictionary<string,bool>>? SignalsChanged;
            public event Action<IReadOnlyList<string>>? SignalsRead {add{}remove{}}
            public event Action<string,string>? FieldObserved;
            public void Start(){Starts++;StatusChanged?.Invoke(new(ConnectionState.Connected));}
            public void Boolean(string name,bool value)=>SignalsChanged?.Invoke(new Dictionary<string,bool>{{name,value}});
            public void Typed(string name,string value)=>FieldObserved?.Invoke(name,value);
            public Task<bool> ReadAsync(string signal,CancellationToken token){Reads++;return Task.FromResult(false);}
            public Task SetAsync(string signal,bool on,CancellationToken token){Writes++;return Task.CompletedTask;}
            public Task<string> ReadFieldAsync(string name,CancellationToken token){Reads++;return Task.FromResult("");}
            public Task<string> WriteFieldAsync(string name,string value,CancellationToken token){Writes++;return Task.FromResult(value);}
            public ValueTask DisposeAsync()=>default;
        }
        private sealed class SecsFake:IMessageLink
        {
            public int Starts,Sends;public bool FailNextSend;
            public event Action<LinkStatus>? StatusChanged;
            public event Action<string>? Noted {add{}remove{}}
            public event Action<LinkMessage>? Received;
            public void Start(){Starts++;StatusChanged?.Invoke(new(ConnectionState.Connected));}
            public void Report(ConnectionState state)=>StatusChanged?.Invoke(new(state));
            public void Receive(SecsMessage message)=>Received?.Invoke(new HsmsMessage(message));
            public Task SendAsync(LinkMessage message,CancellationToken token){Sends++;if(FailNextSend)throw new InvalidOperationException("Synthetic failed write");return Task.CompletedTask;}
            public ValueTask DisposeAsync()=>default;
        }
    }
}