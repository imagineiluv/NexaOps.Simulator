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
        [Fact]
        public void Unified_communication_filters_actual_fields_without_assuming_raw_frames_or_ack()=>With((model,plc,secsA,secsB)=>
        {
            LinkRow Row(string id)=>model.Links.Single(r=>r.Item.Setup.Link.Id==id);
            model.Connect(Row("plc"));model.Connect(Row("secs-a"));model.Connect(Row("secs-b"));
            var desk=(LinkDesk)typeof(BenchViewModel).GetField("_desk",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(model)!;
            plc.Boolean("Safe",false);plc.Boolean("Safe",true);plc.Typed("Qty","42");plc.Typed("Lot","LOT-042");
            secsA.Receive(new SecsMessage(6,11,true,0x11223344u,Item.L(Item.A("LOT-042"),Item.B((byte)0xAB))));
            desk.SendAsync(Row("secs-b").Item,new HsmsMessage(new SecsMessage(2,41,true,0u,Item.A("PLANNED")))).GetAwaiter().GetResult();
            model.Pulse();
            Assert.Contains(model.CommunicationRows,r=>r.Protocol=="PLC"&&r.Identity=="D18608"&&r.Value=="42");
            Assert.Contains(model.CommunicationRows,r=>r.Protocol=="PLC"&&r.Identity=="M100"&&r.IsChange);
            Assert.Equal("OFF → ON",model.CommunicationRows.Single(r=>r.Identity=="M100"&&r.IsChange).DisplayValue);
            Assert.Equal("미관측 → 42",model.CommunicationRows.Single(r=>r.Identity=="D18608").DisplayValue);
            var rx=Assert.Single(model.CommunicationRows.Where(r=>r.Direction=="RX 수신"));
            Assert.Equal("0x11223344",rx.Transaction);Assert.Contains("LOT-042",rx.Sml);Assert.Contains("AB",rx.Sml);
            Assert.Contains("미수집",rx.Hex);Assert.Contains("미확인",rx.StepEvidence);
            var tx=Assert.Single(model.CommunicationRows.Where(r=>r.Direction=="TX 시도"));
            Assert.Equal("미확정",tx.Transaction);Assert.Contains("PLANNED",tx.Sml);Assert.Contains("시도",tx.Detail);
            model.CommunicationSearch="LOT-042";Assert.Equal(2,model.CommunicationRows.Count);
            model.CommunicationProtocol="SECS";Assert.Equal(rx,Assert.Single(model.CommunicationRows));
            model.CommunicationSearch="0x11223344";Assert.Equal(rx,Assert.Single(model.CommunicationRows));
            model.CommunicationLink="secs-b";Assert.Empty(model.CommunicationRows);
            model.CommunicationLink="전체";model.CommunicationDirection="TX 시도";Assert.Empty(model.CommunicationRows);
            model.CommunicationDirection="전체";model.CommunicationProtocol="PLC";model.CommunicationSearch="D18608";Assert.Equal("42",Assert.Single(model.CommunicationRows).Value);
            Assert.Equal(0,plc.Reads+plc.Writes);Assert.Equal(0,secsA.Sends);Assert.Equal(1,secsB.Sends);
        });

        [Fact]
        public void Communication_pause_is_view_only_pin_and_bounds_remain_explicit()=>With((model,plc,secsA,secsB)=>
        {
            model.Connect(model.Links.Single(r=>r.Item.Setup.Link.Id=="secs-a"));
            secsA.Receive(new SecsMessage(6,11,false,1u,Item.A("PIN-ME")));model.Pulse();
            var first=Assert.Single(model.CommunicationRows);model.SelectedCommunicationRow=first;model.ToggleCommunicationPin();
            model.CommunicationPaused=true;
            for(uint n=2;n<=2200;n++)secsA.Receive(new SecsMessage(6,11,false,n,Item.A("actual-"+n)));
            model.Pulse();Assert.Equal(first,Assert.Single(model.CommunicationRows));
            Assert.True(model.CommunicationOmitted>0);Assert.Equal(0,secsA.Sends);Assert.Equal(1,secsA.Starts);
            model.CommunicationPaused=false;Assert.InRange(model.CommunicationRows.Count,1,500);
            Assert.Contains(model.CommunicationRows,r=>r.Transaction=="0x00000898");
            model.CommunicationOnlyPinned=true;Assert.Equal(first,Assert.Single(model.CommunicationRows));
            Assert.Contains("PIN-ME",model.SelectedCommunicationRow!.Sml);
            model.ToggleCommunicationPin();Assert.Empty(model.CommunicationRows);
        });

        [Fact]
        public void Watch_address_shows_future_actual_observations_and_large_body_is_explicitly_omitted()=>With((model,plc,secsA,secsB)=>
        {
            model.Connect(model.Links.Single(r=>r.Item.Setup.Link.Id=="plc"));
            model.Connect(model.Links.Single(r=>r.Item.Setup.Link.Id=="secs-a"));
            plc.Typed("Qty","42");model.Pulse();model.SelectedCommunicationRow=Assert.Single(model.CommunicationRows);
            model.ToggleCommunicationWatch();model.CommunicationWatchOnly=true;
            plc.Typed("Lot","LOT-OTHER");plc.Typed("Qty","43");model.Pulse();
            Assert.Equal(new[]{"43","42"},model.CommunicationRows.Select(r=>r.Value));
            Assert.Equal("42 → 43",model.CommunicationRows[0].DisplayValue);
            Assert.All(model.CommunicationRows,r=>Assert.Equal("D18608",r.Identity));
            model.CommunicationWatchOnly=false;
            secsA.Receive(new SecsMessage(6,11,false,77u,Item.A(new string('x',1024))));model.Pulse();
            var large=Assert.Single(model.CommunicationRows.Where(r=>r.Protocol=="SECS"));
            Assert.Contains("표시 생략",large.Sml);Assert.Empty(large.Value);Assert.Contains("미수집",large.Hex);
            model.CommunicationSearch=new string('x',20);Assert.Empty(model.CommunicationRows);
            model.CommunicationSearch="";model.CommunicationWatchOnly=true;Assert.Equal(2,model.CommunicationRows.Count);
            model.ClearCommunicationPinsAndWatches();Assert.Empty(model.CommunicationRows);model.ResetCommunicationFilters();Assert.Equal(4,model.CommunicationRows.Count);
            plc.Typed("Lot",new string('a',129)+"x");plc.Typed("Lot",new string('a',129)+"y");model.Pulse();
            var limitedPrior=model.CommunicationRows[0];Assert.True(limitedPrior.PreviousTruncated);Assert.Null(limitedPrior.PreviousValue);Assert.True(limitedPrior.IsChange);Assert.Contains("이전 표시 제한",limitedPrior.DisplayValue);
            Assert.Equal(0,plc.Reads+plc.Writes+secsA.Sends);
        });

        [Fact]
        public void Communication_grid_is_virtualized_readonly_and_selected_row_keeps_actual_evidence()=>With((model,plc,secsA,secsB)=>
        {
            var page=new LinkPage{DataContext=model};
            var grid=(System.Windows.Controls.DataGrid)page.FindName("CommunicationList");
            Assert.True(grid.IsReadOnly);Assert.True(grid.EnableRowVirtualization);Assert.True(grid.EnableColumnVirtualization);
            model.Connect(model.Links.Single(r=>r.Item.Setup.Link.Id=="plc"));plc.Typed("Qty","42");model.Pulse();
            page.Measure(new System.Windows.Size(1120,680));page.Arrange(new System.Windows.Rect(0,0,1120,680));page.UpdateLayout();RunTests.Settle();
            var row=Assert.IsType<CommunicationTimelineRow>(Assert.Single(grid.Items));grid.SelectedItem=row;
            Assert.Equal("D18608",model.SelectedCommunicationRow!.Identity);Assert.Contains("42",model.SelectedCommunicationRow.Detail);
            Assert.Equal(0,plc.Reads+plc.Writes);
        });

        [Fact]
        public void Communication_timeline_visual_fixture_light_dark_with_real_observations()=>With((model,plc,secsA,secsB)=>
        {
            LinkRow Row(string id)=>model.Links.Single(r=>r.Item.Setup.Link.Id==id);
            model.Connect(Row("plc"));model.Connect(Row("secs-a"));model.Connect(Row("secs-b"));
            var desk=(LinkDesk)typeof(BenchViewModel).GetField("_desk",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(model)!;
            plc.Boolean("Safe",true);plc.Typed("Qty","42");plc.Typed("Lot","LOT-042");
            secsA.Receive(new SecsMessage(6,11,true,0x11223344u,Item.L(Item.A("LOT-042"),Item.U4(42u),Item.B((byte)0xAB))));
            desk.SendAsync(Row("secs-b").Item,new HsmsMessage(new SecsMessage(2,41,true,0u,Item.A("START")))).GetAwaiter().GetResult();
            model.Pulse();model.SelectedCommunicationRow=model.CommunicationRows.Single(r=>r.Direction=="RX 수신");
            Assert.Contains("LOT-042",model.SelectedCommunicationRow.Sml);Assert.Contains("미수집",model.SelectedCommunicationRow.Hex);
            model.ToggleCommunicationWatch();model.SelectedLink=Row("plc");
            string? folder=Environment.GetEnvironmentVariable("NEXA_TIMELINE_CAPTURE");
            if(string.IsNullOrWhiteSpace(folder))return;
            Directory.CreateDirectory(folder);var window=new MainWindow(model);
            try
            {
                window.ShowLinks();var root=(System.Windows.FrameworkElement)window.Content;
                var connection=Assert.IsType<ConnectionPage>(Assert.IsAssignableFrom<System.Windows.Controls.ContentControl>(window.FindName("ConnectionHost")).Content);var linkPage=connection.Links;
                ((System.Windows.Controls.TabControl)linkPage.FindName("CommunicationDetailTabs")).SelectedIndex=0;
                foreach(bool dark in new[]{false,true})
                {
                    BenchTheme.Apply(window,dark);
                    foreach(var (width,height,dpi) in new[]{(1280,800,96d),(1280,800,144d),(1280,800,192d),(960,620,96d)})
                    {
                        EmulatorShellTests.Arrange(root,width,height);RunTests.Settle();root.UpdateLayout();
                        var back=new System.Windows.Media.DrawingVisual();using(var drawing=back.RenderOpen())drawing.DrawRectangle(window.Background,null,new System.Windows.Rect(0,0,width,height));
                        var image=new System.Windows.Media.Imaging.RenderTargetBitmap((int)(width*dpi/96),(int)(height*dpi/96),dpi,dpi,System.Windows.Media.PixelFormats.Pbgra32);
                        image.Render(back);image.Render(root);var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
                        using var stream=File.Create(Path.Combine(folder,$"timeline-{(dark?"dark":"light")}-{width}x{height}-{dpi}dpi.png"));encoder.Save(stream);Assert.True(stream.Length>1000);
                    }
                }
            }
            finally{window.Close();}
        });

        [Fact]
        public void Plc_display_conversion_is_bounded_definition_derived_and_never_raw_wire()=>With((model,plc,secsA,secsB)=>
        {
            model.Connect(model.Links.Single(r=>r.Item.Setup.Link.Id=="plc"));
            plc.Typed("Qty","42");plc.Boolean("Safe",true);model.Pulse();
            var qty=model.CommunicationRows.Single(r=>r.Value=="42");
            Assert.Contains("42 / 0x002A",qty.Hex);Assert.Contains("미수집",qty.Hex);
            Assert.Contains("환산",qty.Hex);Assert.Contains("원시 워드 아님",qty.Hex);
            Assert.Contains("1",model.CommunicationRows.Single(r=>r.Value=="ON").Hex);
            Assert.Contains("21 / 0x0015",CommunicationTimeline.PlcConversion(new PlcItemDefinition("D1","I",1,2),"42"));
            Assert.Contains("0x0041",CommunicationTimeline.PlcConversion(new PlcItemDefinition("D1","A",2),"A"));
            Assert.Contains("101",CommunicationTimeline.PlcConversion(new PlcItemDefinition("W1000.F","BIT",3),"101"));
            Assert.DoesNotContain("0x",CommunicationTimeline.PlcConversion(new PlcItemDefinition("W1000.F","BIT",3),"101"));
            Assert.Contains("환산 불가",CommunicationTimeline.PlcConversion(new PlcItemDefinition("D1","I",1),"bad"));
            Assert.Contains("환산 제한",CommunicationTimeline.PlcConversion(new PlcItemDefinition("D1","A",128),"A"));
            Assert.Contains("환산 제한",CommunicationTimeline.PlcConversion(new PlcItemDefinition("D1","A",2),new string('A',2049)));
            Assert.Equal(0,plc.Reads+plc.Writes);
        });

        [Fact]
        public void Timeline_100000_synthetic_events_rotate_exactly_and_project_bounded_view()=>With((model,plc,secsA,secsB)=>
        {
            var item=model.Links.Single(r=>r.Item.Setup.Link.Id=="secs-a").Item;
            var timeline=new CommunicationTimeline();long scope=timeline.ScopeOf(item.Setup.Profile);
            var now=new DateTimeOffset(2026,12,31,0,0,0,TimeSpan.Zero);var stopwatch=System.Diagnostics.Stopwatch.StartNew();
            for(uint n=1;n<=100000;n++)
            {
                timeline.Secs(item,n,now,false,new HsmsMessage(new SecsMessage(6,11,false,n,Item.A("LOT-"+n))));
                if(n==1)Assert.True(timeline.TogglePin(Assert.Single(timeline.Snapshot(scope))));
            }
            stopwatch.Stop();double ingest=stopwatch.Elapsed.TotalMilliseconds;stopwatch.Restart();
            var retained=timeline.Snapshot(scope);
            var visible=timeline.Project(retained,"SECS","RX 수신","secs-a","",false,false,false,out int matching);
            var pin=timeline.Project(retained,"전체","전체","전체","LOT-1",true,false,false,out int pinned);
            stopwatch.Stop();double projection=stopwatch.Elapsed.TotalMilliseconds;
            Assert.Equal(98000,timeline.Omitted);Assert.Equal(2001,retained.Length);Assert.Equal(2001,matching);Assert.Equal(500,visible.Count);
            Assert.Equal("0x000186A0",visible[0].Transaction);Assert.Equal(1,pinned);Assert.Single(pin);Assert.Contains("LOT-1",pin[0].Sml);
            Assert.Equal(0,plc.Reads+plc.Writes+secsA.Starts+secsA.Sends);
            if(Environment.GetEnvironmentVariable("NEXA_TIMELINE_CAPTURE") is {Length:>0} folder)
            {
                Directory.CreateDirectory(folder);File.WriteAllText(Path.Combine(folder,"timeline-100k-metrics.txt"),
                    $"synthetic decoded events=100000{Environment.NewLine}ingestion ms={ingest:F3}{Environment.NewLine}snapshot + 2 projections ms={projection:F3}{Environment.NewLine}ring=2000; separate pinned=1; projected=500; ring evictions=98000{Environment.NewLine}No I/O or hardware; not a hard SLA.");
            }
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