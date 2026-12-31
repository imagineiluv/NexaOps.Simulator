// Canonical MAP Phase B acceptance.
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
            ""scenarios"":[{""id"":""T"",""name"":""Write"",""prep"":""Confirm isolation"",""steps"":[{""t"":0,""from"":""client"",""to"":""eq"",""sig"":""Ready.RUN"",""on"":true,""text"":""Run""},{""t"":1,""at"":""eq"",""label"":""Verify"",""text"":""Verify"",""ask"":""OK?""}]}]}";
        private static string Map(string head)=>
            $@"<PLCDriver><BlockMap><Block Name=""Ready"" DeviceCode=""M"" HeadDevice=""{head}"" Points=""1""><Item Name=""RUN"" Offset=""0"" Points=""1"" Representation=""BIT""/></Block></BlockMap></PLCDriver>";

        [Fact]
        public void Gui_converts_legacy_aliases_to_original_MAP_reference_copy_and_rechecks_save()=>WithProfile((model,path,map,fake)=>
        {
            var raw=System.Text.Json.Nodes.JsonNode.Parse(Raw)!.AsObject();
            raw.Remove("nativePlcBindings");raw["signals"]=new System.Text.Json.Nodes.JsonObject{["Ready.RUN"]="M100"};
            string legacy=Path.Combine(Path.GetDirectoryName(path)!,"legacy.json");
            raw["id"]="legacy-bound-test";File.WriteAllText(legacy,raw.ToJsonString());
            Assert.True(model.Open(legacy));
            var original=File.ReadAllText(legacy);var xml=File.ReadAllText(map);
            var window=new NativeSettingsImportWindow(model,model.Profile!,model.Mode!,new SimulatorWorkspace(SimulatorKind.Plc,new SimulatorProcessRunner()),new SimulatorWorkspace(SimulatorKind.Secs,new SimulatorProcessRunner()));
            try
            {
                Assert.True(window.ReadDefinitionFile(map));
                window.CanonicalPreviewButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(window.CanonicalSaveButton.IsEnabled,window.ImportStatus);
                string saved=Path.Combine(Path.GetDirectoryName(map)!,"canonical-copy.json");
                File.WriteAllText(map,Map("101"));Assert.False(window.SaveCanonicalTo(saved));Assert.False(File.Exists(saved));
                File.WriteAllText(map,xml);Assert.True(window.ReadDefinitionFile(map));
                window.CanonicalPreviewButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.True(window.SaveCanonicalTo(saved),window.ImportStatus);
                Assert.Equal(original,File.ReadAllText(legacy));Assert.Equal(xml,File.ReadAllText(map));
                string written=File.ReadAllText(saved);Assert.Contains("nativePlcBindings",written);Assert.DoesNotContain("M100",written);
                Assert.True(model.Open(saved));Assert.Equal("M100",model.Profile!.Profile.Signals["Ready.RUN"]);
                Assert.Equal(0,fake.Opens);
            }
            finally{window.Close();}
        });
        [Fact]
        public void Workflow_inspector_selects_native_typed_alias_and_saves_a_valid_reference_only_copy()=>WithProfile((model,path,map,fake)=>
        {
            var raw=System.Text.Json.Nodes.JsonNode.Parse(Raw)!.AsObject();
            raw["id"]="typed-workflow";
            raw["nativePlcBindings"]!["references"]=System.Text.Json.Nodes.JsonNode.Parse(@"[
                {""alias"":""Main.Quantity"",""linkId"":""plc"",""deviceId"":""EQ01"",""block"":""Main"",""item"":""Quantity"",""kind"":""typed""},
                {""alias"":""Main.Other"",""linkId"":""plc"",""deviceId"":""EQ01"",""block"":""Main"",""item"":""Other"",""kind"":""typed""}]");
            var step=raw["scenarios"]![0]!["steps"]![0]!.AsObject();
            step.Remove("sig");step.Remove("on");step["plcItem"]="Main.Quantity";step["plcValue"]="10";
            string xml=@"<PLCDriver><BlockMap><Block Name=""Main"" DeviceCode=""D"" HeadDevice=""18608"" Points=""2""><Item Name=""Quantity"" Offset=""0"" Points=""1"" Representation=""I""/><Item Name=""Other"" Offset=""1"" Points=""1"" Representation=""I""/></Block></BlockMap></PLCDriver>";
            string original=Path.Combine(Path.GetDirectoryName(path)!,"typed-workflow.json");
            File.WriteAllText(original,raw.ToJsonString());File.WriteAllText(map,xml);
            Assert.True(model.Open(original));
            var source=model.Profile!;
            string before=File.ReadAllText(original);
            var workspace=new WorkflowDraftWorkspace(original,before,model.ProfileFolder,source.Profile);
            Assert.Empty(workspace.Check());
            Assert.Equal(new[]{"Main.Other","Main.Quantity"},workspace.NativeAliases(NativeMapBindingKind.Typed));
            var editor=new WorkflowEditorWindow(workspace,"T","target");
            try
            {
                var all=EmulatorShellTests.Descendants((System.Windows.DependencyObject)editor.Content).ToArray();
                var combo=all.OfType<System.Windows.Controls.ComboBox>().Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)==StepDetail.Fields.Single(f=>f.Key=="plcItem").Label);
                Assert.Contains("Main.Other",combo.Items.Cast<object>().Select(x=>x.ToString()));
                combo.Text="Main.Other";
                var value=all.OfType<System.Windows.Controls.TextBox>().Single(c=>System.Windows.Automation.AutomationProperties.GetName(c)==StepDetail.Fields.Single(f=>f.Key=="plcValue").Label);
                value.Text="42";
                var apply=typeof(WorkflowEditorWindow).GetMethod("ApplyInspector",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)!;
                Assert.True((bool)apply.Invoke(editor,null)!);
                Assert.Empty(workspace.Check());
                string saved=Path.Combine(Path.GetDirectoryName(path)!,"workflow-copy.json");
                Assert.NotNull(workspace.Save(Path.Combine(model.ProfileFolder,"wrong-dir.json"),false));
                File.WriteAllText(map,xml.Replace("18608","18609"));Assert.NotNull(workspace.Save(saved,false));Assert.False(File.Exists(saved));
                File.WriteAllText(map,xml);Assert.Null(workspace.Save(saved,false));
                Assert.Equal(before,File.ReadAllText(original));Assert.Equal(xml,File.ReadAllText(map));
                Assert.DoesNotContain("D18609",File.ReadAllText(saved));
                Assert.True(model.Open(saved));Assert.Equal("D18609",model.Profile!.Profile.PlcItems["Main.Other"].Address);
                Assert.Equal("Main.Other",model.Profile.Profile.Scenarios[0].Steps[0].PlcItem);Assert.Equal("42",model.Profile.Profile.Scenarios[0].Steps[0].PlcValue);
                Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
            }
            finally{editor.Close();}
        });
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
