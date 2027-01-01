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
                Assert.False(combo.IsEditable);
                Assert.Equal("Main.Quantity · D18608",combo.SelectedItem.ToString());
                combo.SelectedItem=Assert.Single(combo.Items.Cast<object>().Where(x=>x.ToString()=="Main.Other · D18609"));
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

        [Fact]
        public void Bound_plan_preview_reports_current_without_network_and_reports_map_status()=>WithProfile((model,path,map,fake)=>
        {
            var source=model.Profile!;
            Assert.NotNull(ProfileFile.Read(source.Profile.Written).Problems.Single()); // pre-fix bare read always fails
            Assert.True(model.ValidateCurrentPlan());
            Assert.Contains("프로필 검사 통과",model.Notice);
            var current=ProfileFile.InspectNativeMap(source.Profile,path);
            Assert.Equal(NativeMapSourceState.Current,current.State);
            Assert.Equal(current.StoredMapSha256,current.ObservedMapSha256);
            Assert.Equal(current.StoredBindingRevision,current.ObservedBindingRevision);
            string original=File.ReadAllText(map);
            File.WriteAllText(map,original+"<!-- bytes only -->");
            var bytes=ProfileFile.InspectNativeMap(source.Profile,path);
            Assert.Equal(NativeMapSourceState.BytesChanged,bytes.State);
            Assert.NotEqual(bytes.StoredMapSha256,bytes.ObservedMapSha256);
            Assert.NotEqual(bytes.StoredBindingRevision,bytes.ObservedBindingRevision);
            Assert.Empty(bytes.Changes);
            Assert.False(model.ValidateCurrentPlan());
            Assert.Same(source,model.Profile);
            File.WriteAllText(map,Map("101"));
            var change=ProfileFile.InspectNativeMap(source.Profile,path);
            Assert.Equal(NativeMapSourceState.BindingsChanged,change.State);
            Assert.Contains("M100",Assert.Single(change.Changes).Before);
            Assert.Contains("M101",Assert.Single(change.Changes).After);
            string? review=null;model.Confirm=(_,message)=>{review=message;return false;};
            Assert.False(model.ReloadProfile());
            Assert.Contains("M100",review!);Assert.Contains("M101",review!);
            Assert.Same(source,model.Profile);Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
            model.Confirm=(_,_)=>true;
            Assert.True(model.ReloadProfile());Assert.Equal("M101",model.Profile!.Profile.Signals["Ready.RUN"]);
            Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
            File.Delete(map);
            Assert.Equal(NativeMapSourceState.Missing,ProfileFile.InspectNativeMap(model.Profile.Profile,path).State);
            Assert.False(model.ValidateCurrentPlan());
            Assert.Contains("MAP",model.Notice);Assert.Equal(0,fake.Opens);
        });

        [Fact]
        public void D018608_actual_validation_button_uses_current_bound_source_not_bare_json()=>WithProfile((model,path,map,fake)=>
        {
            var raw=System.Text.Json.Nodes.JsonNode.Parse(Raw)!.AsObject();raw["id"]="d018608-preview";
            raw["nativePlcBindings"]!["references"]=System.Text.Json.Nodes.JsonNode.Parse(@"[{""alias"":""Main.Quantity"",""linkId"":""plc"",""deviceId"":""EQ01"",""block"":""Main"",""item"":""Quantity"",""kind"":""typed""}]");
            var step=raw["scenarios"]![0]!["steps"]![0]!.AsObject();step.Remove("sig");step.Remove("on");step["plcItem"]="Main.Quantity";step["plcValue"]="42";
            string typedPath=Path.Combine(Path.GetDirectoryName(path)!,"d018608.json");
            File.WriteAllText(typedPath,raw.ToJsonString());
            const string xml=@"<PLCDriver><BlockMap><Block Name=""Main"" DeviceCode=""D"" HeadDevice=""018608"" Points=""1""><Item Name=""Quantity"" Offset=""0"" Points=""1"" Representation=""I""/></Block></BlockMap></PLCDriver>";
            File.WriteAllText(map,xml);Assert.True(model.Open(typedPath));Assert.Equal("D18608",model.Profile!.Profile.PlcItems["Main.Quantity"].Address);
            var window=new MainWindow(model);
            try
            {
                var button=Assert.IsAssignableFrom<System.Windows.Controls.Button>(window.FindName("ValidateButton"));
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Contains("프로필 검사 통과",model.Notice);
                File.WriteAllText(map,"<bad-map />");
                Assert.Equal(NativeMapSourceState.Invalid,ProfileFile.InspectNativeMap(model.Profile.Profile,typedPath).State);
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.DoesNotContain("프로필 검사 통과",model.Notice);
                Assert.Equal("D18608",model.Profile.Profile.PlcItems["Main.Quantity"].Address);
                Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
            }
            finally{window.Close();}
        });

        [Fact]
        public void Canonical_link_settings_show_exact_source_no_override_or_default()=>WithProfile((model,path,map,fake)=>
        {
            var row=Assert.Single(model.Links);
            var workspace=model.NativeDefinitions(row);
            Assert.True(workspace.IsCanonical);
            Assert.True(workspace.IsCanonicalCompanion(map));
            Assert.False(workspace.IsCanonicalCompanion(Path.Combine(Path.GetDirectoryName(map)!,"other.xml")));
            var copy=Assert.Throws<InvalidDataException>(()=>NativeSettingsDraft.Build(model.Profile!.Profile,model.Mode!,new("plc",true,false,"127.0.0.1","57001",null,Array.Empty<NativeCatalogRow>())));
            Assert.Contains("MAP 단일 참조 프로필",copy.Message);
            Assert.Equal(NativeMapSourceState.Current,workspace.CanonicalInspection().State);
            Assert.Throws<InvalidDataException>(()=>workspace.Select(map));
            Assert.Throws<InvalidDataException>(()=>workspace.UseDefault());
            var dialog=new LinkSettingsDialog(model,row);
            try
            {
                Assert.NotNull(dialog.CanonicalDetails);
                Assert.Contains(path,dialog.CanonicalDetails!.Text);
                Assert.Contains(map,dialog.CanonicalDetails.Text);
                Assert.Contains(model.Profile!.Profile.EffectiveBindingRevision!,dialog.CanonicalDetails.Text);
                Assert.True(dialog.CanonicalDetails.IsReadOnly);
                Assert.NotNull(dialog.CanonicalReloadButton);
                Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
            }
            finally{dialog.Close();}
        });

        [Fact]
        public void Profile_specific_validation_notice_clears_on_new_valid_draft_but_runtime_notice_is_preserved()=>WithProfile((model,path,map,fake)=>
        {
            var bound=model.Profile!;
            var draft=System.Text.Json.Nodes.JsonNode.Parse(Raw)!.AsObject();draft["id"]="new-draft";
            draft.Remove("nativePlcBindings");draft["signals"]=new System.Text.Json.Nodes.JsonObject{["Ready.RUN"]="M100"};
            draft["links"]![0]!.AsObject().Remove("nativeDefinition");
            string other=Path.Combine(Path.GetDirectoryName(path)!,"new-draft.json");File.WriteAllText(other,draft.ToJsonString());
            Assert.True(model.ValidateCurrentPlan());Assert.Contains("프로필 검사 통과",model.Notice);
            Assert.True(model.Open(other));Assert.Equal("new-draft",model.Profile!.Profile.Id);
            Assert.DoesNotContain("프로필 검사 통과",model.Notice);
            model.Profile=bound;File.WriteAllText(map,Map("101"));
            Assert.False(model.ValidateCurrentPlan());Assert.True(model.ProfileReloadPending);Assert.Contains("MAP",model.Notice);
            var staleNotice=model.Notice;
            string invalid=Path.Combine(Path.GetDirectoryName(path)!,"invalid-new-draft.json");File.WriteAllText(invalid,"{invalid");
            Assert.False(model.Open(invalid));Assert.Same(bound,model.Profile);
            Assert.Contains("invalid-new-draft.json",model.Notice);Assert.True(model.ProfileReloadPending);
            Assert.True(model.Open(other));Assert.False(model.ProfileReloadPending);
            Assert.NotEqual(staleNotice,model.Notice);Assert.DoesNotContain("invalid-new-draft.json",model.Notice);
            // Notices from a connection or other operation are not erased by changing the selected profile.
            model.ShowNotice("통신 오류: 이전 작업 실패");model.Profile=bound;
            Assert.Equal("통신 오류: 이전 작업 실패",model.Notice);
            Assert.False(model.ValidateCurrentPlan());Assert.Same(bound,model.Profile);Assert.Equal(0,fake.Opens);Assert.Equal(0,fake.Sends);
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
