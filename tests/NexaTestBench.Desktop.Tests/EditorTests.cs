using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class EditorTests
    {
        [Fact]
        public void D018608_repair_save_open_clears_only_owned_load_notice()=>WithReload((model,path,original)=>
        {
            var draft=ProfileDraft.Read(original)!;
            draft.Root["signals"]!["Data.LOT"]="D018608";
            string bad=Path.Combine(Path.GetDirectoryName(path)!,"legacy.json");
            string map=Path.Combine(Path.GetDirectoryName(path)!,"legacy.xml");
            string saved=Path.Combine(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!,"fixed.json");
            File.WriteAllText(bad,draft.Written);
            File.WriteAllText(map,@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""18608"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""A""/></Block></BlockMap></PLCDriver>");
            var old=model.Profile;
            Assert.False(model.Open(bad));Assert.Same(old,model.Profile);
            Assert.Contains("D018608",model.Notice);
            var repair=Assert.IsType<ProfileEditWorkspace>(model.PendingRepair);
            Assert.Null(LegacyMapRepair.Preview(repair.Draft,map).Apply(repair.Draft,true,new Dictionary<string,string>()));
            Assert.Null(repair.SaveNew(saved));model.EndProfileRepair();
            Assert.True(model.Open(saved));Assert.DoesNotContain("D018608",model.Notice);
            Assert.Equal(18608,model.Profile!.Profile.PlcItems["Data.LOT"].Start);
            Assert.Equal(draft.Written,File.ReadAllText(bad));
            model.ShowNotice("unrelated active notice");
            Assert.True(model.Open(saved));Assert.Equal("unrelated active notice",model.Notice);
            Assert.All(model.Links,row=>Assert.False(row.Item.Status.IsOpen));
        });

        [Fact]
        public void Explicit_reload_repair_only_and_cancel_keeps_prior_snapshot()=>WithReload((model,path,original)=>
        {
            var old=model.Profile;var draft=ProfileDraft.Read(original)!;draft.Root["signals"]!["Data.LOT"]="D018608";
            File.WriteAllText(path,draft.Written);model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
            Assert.Null(model.PendingRepair);Assert.True(model.ProfileReloadPending);Assert.Same(old,model.Profile);
            Assert.False(model.ReloadProfile());Assert.NotNull(model.PendingRepair);Assert.False(model.CanStart);
            model.EndProfileRepair();Assert.Same(old,model.Profile);Assert.True(model.ProfileReloadPending);
            Assert.Contains("D018608",model.Notice);
            File.WriteAllText(path,original);model.ObserveProfileDisk(true);
            Assert.False(model.ProfileReloadPending);Assert.DoesNotContain("D018608",model.Notice);
        });

        [Fact]
        public void External_change_to_unsolicited_secs_reply_requires_explicit_reload_review()=>PreviewTests.OnSta(()=>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            string profiles=Path.Combine(root,"profiles");Directory.CreateDirectory(profiles);
            BenchViewModel? model=null;
            try
            {
                string path=Path.Combine(profiles,"test.json");
                var original=JsonNode.Parse(NexaTestBench.Shared.RepeatedSecsFixture.Document("[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"0\"]]"))!;
                original["messages"]!["S5F2"]=JsonNode.Parse("{\"kind\":\"secs\",\"title\":\"Alarm acknowledgement\",\"body\":\"ACKC5:B\"}");
                File.WriteAllText(path,original.ToJsonString());
                model=new BenchViewModel(profiles,Path.Combine(root,"data"),_=>throw new InvalidOperationException("No connection allowed"),a=>a());
                Assert.NotNull(model.Profile);
                var old=model.Profile;
                Assert.Null(old!.Profile.Messages["S5F2"].Answer);
                original["messages"]!["S5F2"]!["answer"]=JsonNode.Parse("[[\"ACKC5\",\"0\"]]");
                string changed=original.ToJsonString();
                Assert.NotNull(ProfileFile.Read(changed).Profile);
                File.WriteAllText(path,changed);
                model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
                Assert.Same(old,model.Profile);
                Assert.True(model.ProfileReloadPending);
                model.Confirm=(_,_)=>false;Assert.False(model.ReloadProfile());Assert.Same(old,model.Profile);
                model.Confirm=(_,_)=>true;Assert.True(model.ReloadProfile());
                Assert.NotNull(model.Profile!.Profile.Messages["S5F2"].Answer);
                var withAnswer=model.Profile;
                original["messages"]!["S5F2"]!["body"]="ACKC5:U1";
                string changedBody=original.ToJsonString();
                Assert.NotNull(ProfileFile.Read(changedBody).Profile);
                File.WriteAllText(path,changedBody);
                model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
                Assert.Same(withAnswer,model.Profile);
                Assert.True(model.ProfileReloadPending);
                Assert.True(model.ReloadProfile());
                Assert.Equal("U1",model.Profile!.Profile.Messages["S5F2"].Body!.Type);
                var withNewBody=model.Profile;
                original["messages"]!["S5F2"]!.AsObject().Remove("answer");
                File.WriteAllText(path,original.ToJsonString());
                model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
                Assert.Same(withNewBody,model.Profile);
                Assert.True(model.ReloadProfile());
                Assert.Null(model.Profile!.Profile.Messages["S5F2"].Answer);
                Assert.All(model.Links,row=>Assert.False(row.Item.Status.IsOpen));
            }
            finally
            {
                if(model is not null)model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Directory.Delete(root,true);
            }
        });
        [Fact]
        public void Header_reload_declined_review_does_not_bypass_confirmation()=>WithReload((model,path,original)=>
        {
            var old=model.Profile;var window=new MainWindow(model);
            try
            {
                model.Confirm=(_,_)=>false;
                File.WriteAllText(path,original.Replace("192.0.2.20:7000","192.0.2.21:7000"));
                var button=Assert.IsType<NexaFramework.Design.Wpf.ButtonWidget>(window.FindName("ReloadProfileButton"));
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Same(old,model.Profile);Assert.True(model.ProfileReloadPending);Assert.Null(model.PendingRepair);
            }
            finally {window.Close();}
        });

        [Fact]
        public void Typed_plc_mapping_change_requires_explicit_reload_review()=>WithReload((model,path,original)=>
        {
            string map=Path.Combine(Path.GetDirectoryName(path)!,"native.xml");
            var draft=ProfileDraft.Read(original)!;draft.Root["signals"]!["Data.LOT"]="D018608";
            File.WriteAllText(map,@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""18608"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""A""/></Block></BlockMap></PLCDriver>");
            Assert.Null(LegacyMapRepair.Preview(draft,map).Apply(draft,true,new Dictionary<string,string>()));
            File.WriteAllText(path,draft.Written);var old=model.Profile;
            model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
            Assert.Same(old,model.Profile);Assert.True(model.ProfileReloadPending);
            model.Confirm=(_,_)=>false;Assert.False(model.ReloadProfile());Assert.Same(old,model.Profile);
            model.Confirm=(_,_)=>true;Assert.True(model.ReloadProfile());
            Assert.Equal(18608,model.Profile!.Profile.PlcItems["Data.LOT"].Start);
        });
        [Fact]
        public void Legacy_MAP_repair_requires_exact_explicit_values_and_preserves_original()
        {
            string root=TestBcl.TempFolder("legacy-map-repair-").FullName;
            string map=Path.Combine(root,"native.xml");
            File.WriteAllText(map,@"<PLCDriver><BlockMap><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""18608"" Points=""10""><Item Name=""LOT"" Offset=""0"" Points=""10"" Representation=""A""/></Block></BlockMap></PLCDriver>");
            var draft=ProfileDraft.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")))!;
            draft.Root["signals"]!["Data.LOT"]="D018608";
            string original=draft.Written;string file=Path.Combine(root,"legacy.json");File.WriteAllText(file,original);
            var workspace=new ProfileEditWorkspace(file,original,Path.Combine(AppContext.BaseDirectory,"profiles"),Path.Combine(root,"drafts"),repair:true);
            Assert.Null(ProfileFile.Read(original).Profile);
            var plan=LegacyMapRepair.Preview(workspace.Draft,map);
            var row=Assert.Single(plan.Rows);Assert.Equal("D18608",row.NativeAddress);Assert.Equal("A×10",row.Representation);
            Assert.Empty(row.Steps);Assert.True(row.CanMove);
            Assert.NotNull(plan.Apply(workspace.Draft,false,new Dictionary<string,string>()));
            Assert.Equal(original,workspace.Draft.Written);
            var contents=File.ReadAllText(map);File.AppendAllText(map," ");
            Assert.NotNull(plan.Apply(workspace.Draft,true,new Dictionary<string,string>()));
            Assert.Equal(original,workspace.Draft.Written);
            File.WriteAllText(map,contents);
            plan=LegacyMapRepair.Preview(workspace.Draft,map);
            Assert.Null(plan.Apply(workspace.Draft,true,new Dictionary<string,string>()));
            var repaired=Assert.IsType<Profile>(ProfileFile.Read(workspace.Draft.Written).Profile);
            Assert.Equal(18608,repaired.PlcItems["Data.LOT"].Start);
            Assert.Equal(10,repaired.PlcItems["Data.LOT"].WordCount);
            Assert.Equal(original,File.ReadAllText(file));
            Assert.True(workspace.Draft.Undo());Assert.Equal(original,workspace.Draft.Written);
        }
        [Fact]
        public void Legacy_MAP_repair_modal_preserves_direction_and_requires_real_value_for_referenced_word()=>PreviewTests.OnSta(()=>{
            string root=TestBcl.TempFolder("legacy-map-step-").FullName;
            var profile=ProfileDraft.Read(@"{""schema"":""nexa-scenario/0.1"",""id"":""legacy"",""name"":""Legacy"",
                ""participants"":[{""id"":""hcm"",""name"":""HCM""},{""id"":""eq"",""name"":""PLC""}],
                ""modes"":[{""id"":""read"",""name"":""Read"",""target"":[""eq""],""hide"":[],""caution"":false}],
                ""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""hcm"",""server"":""eq"",""kind"":""mc3e"",""address"":""127.0.0.1:9999"",""signals"":true}],
                ""signals"":{""Status"":""D018608""},
                ""scenarios"":[{""id"":""T"",""name"":""Read"",""steps"":[{""t"":0,""from"":""eq"",""to"":""hcm"",""sig"":""Status"",""on"":true,""text"":""Status"",""expect"":""Value"",""limit"":""5초""}]}]}")!;
            string file=Path.Combine(root,"legacy.json"),map=Path.Combine(root,"native.xml");File.WriteAllText(file,profile.Written);
            File.WriteAllText(map,@"<PLCDriver><BlockMap><Block Name=""StatusBlock"" DeviceCode=""D"" HeadDevice=""18608"" Points=""1""><Item Name=""Status"" Offset=""0"" Points=""1"" Representation=""I""/></Block></BlockMap></PLCDriver>");
            var workspace=new ProfileEditWorkspace(file,profile.Written,Path.Combine(AppContext.BaseDirectory,"profiles"),Path.Combine(root,"drafts"),repair:true);
            var editor=new ProfileEditorWindow(workspace);
            var plan=LegacyMapRepair.Preview(workspace.Draft,map);
            var row=Assert.Single(plan.Rows);Assert.True(row.CanConvertSteps);var step=Assert.Single(row.Steps);Assert.Equal("eq",step.From);Assert.Equal("hcm",step.To);
            Assert.NotNull(plan.Apply(workspace.Draft,false,new Dictionary<string,string>()));Assert.Equal(profile.Written,workspace.Draft.Written);
            Assert.NotNull(editor.ApplyMapRepair(plan,new Dictionary<string,string>(),false));Assert.False(editor.SaveAllowed);
            Assert.NotNull(editor.ApplyMapRepair(plan,new Dictionary<string,string>{{step.Key,"65536"}},false));
            Assert.Equal(profile.Written,workspace.Draft.Written);
            Assert.Null(editor.ApplyMapRepair(plan,new Dictionary<string,string>{{step.Key,"42"}},false));Assert.True(editor.SaveAllowed);
            var repaired=Assert.IsType<Profile>(ProfileFile.Read(workspace.Draft.Written).Profile);
            var converted=Assert.Single(repaired.Scenarios.Single().Steps);
            Assert.Equal("Status",converted.PlcItem);Assert.Equal("42",converted.PlcValue);Assert.Equal("eq",converted.From);Assert.Equal("hcm",converted.To);Assert.Null(converted.Signal);Assert.Null(converted.On);
            Assert.NotNull(workspace.Save(file,()=>true));Assert.Equal(profile.Written,File.ReadAllText(file));
            Assert.Null(workspace.SaveNew(Path.Combine(root,"repaired.json")));
            editor.Close();
        });

        [Fact]
        public void Legacy_MAP_repair_real_EQ01_and_ambiguous_or_complex_references_stay_explicit()
        {
            string root=TestBcl.TempFolder("legacy-map-real-").FullName;
            string map=Path.Combine(root,"EQ01.xml");File.Copy(Path.Combine(AppContext.BaseDirectory,"profiles","EQ01_PLC_MAP.xml"),map);
            var draft=ProfileDraft.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")))!;
            draft.Root["signals"]!["LOT_START_REQ.LOT_ID"]="D02001";
            draft.Root["signals"]!["LoadRequest"]="W1000.1";
            var plan=LegacyMapRepair.Preview(draft,map);
            Assert.Contains(plan.Rows,r=>r.Name=="LOT_START_REQ.LOT_ID"&&r.NativeAddress=="D2001"&&r.CanMove);
            var complex=plan.Rows.Single(r=>r.Name=="LoadRequest");Assert.True(complex.CanMove);Assert.False(complex.CanConvertSteps);Assert.NotEmpty(complex.OtherReferences);
            Assert.Null(plan.Apply(draft,true,new Dictionary<string,string>(),declarationsOnly:true));
            Assert.Null(ProfileFile.Read(draft.Written).Profile); // original wave and boolean step remain visible, still invalid
            Assert.Equal("LoadRequest",(string?)draft.Root["scenarios"]![1]!["steps"]![0]!["sig"]);
            Assert.True(draft.Undo());
            draft.Root["signals"]!["Alias"]="D2001";
            Assert.All(LegacyMapRepair.Preview(draft,map).Rows.Where(r=>r.OldAddress=="D02001"||r.OldAddress=="D2001"),r=>Assert.False(r.CanMove));
        }
        [Fact]
        public void Native_word_addresses_open_only_as_repair_draft_and_never_change_original()=>PreviewTests.OnSta(()=>
        {
            string root=TestBcl.TempFolder("repair-native-map-").FullName;
            BenchViewModel? model=null;
            try
            {
                var catalog=NativeSettingsCatalog.Plc(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","EQ01_PLC_MAP.xml")),null,null);
                var word=catalog.Rows.First(row=>row.PlcItemJson is not null&&row.Address.StartsWith("W",StringComparison.Ordinal));
                var data=catalog.Rows.First(row=>row.PlcItemJson is not null&&row.Address.StartsWith("D",StringComparison.Ordinal));
                var bit=catalog.Rows.First(row=>row.CanImport&&row.Address.StartsWith("B",StringComparison.Ordinal));
                var main=NativeSettingsCatalog.Plc(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","MAIN_MAP.xml")),null,null);
                Assert.Contains(main.Rows,row=>row.Address=="D1000"&&row.PlcItemJson is not null);
                Assert.Contains(main.Rows,row=>row.Address=="D1023"&&row.PlcItemJson is not null);
                var draft=ProfileDraft.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")))!;
                draft.Root["id"]="repair-native-map";
                draft.Root["signals"]!["WordBit"]=word.Address;
                draft.Root["signals"]!["WordData"]=data.Address;
                draft.Root["signals"]!["NativeBit"]=bit.Address;
                string file=Path.Combine(root,"repair.json"), original=draft.Written;
                File.WriteAllText(file,original);
                var result=ProfileFile.Read(original);
                Assert.Null(result.Profile);Assert.True(result.CanRepair);
                model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),root,_=>throw new InvalidOperationException("must not connect"),action=>action());
                var old=model.Profile;
                Assert.False(model.Open(file));
                var workspace=Assert.IsType<ProfileEditWorkspace>(model.PendingRepair);
                Assert.True(workspace.IsRepair);Assert.Same(old,model.Profile);
                Assert.False(model.CanStart);Assert.All(model.Links,row=>Assert.False(row.CanConnect));
                Assert.Equal(word.Address,(string?)workspace.Draft.Root["signals"]!["WordBit"]);
                Assert.Equal(data.Address,(string?)workspace.Draft.Root["signals"]!["WordData"]);
                Assert.Equal(bit.Address,(string?)workspace.Draft.Root["signals"]!["NativeBit"]);
                Assert.Contains(workspace.Draft.Check(),p=>p.List==DraftList.Signals&&p.Field=="address");
                Assert.NotNull(workspace.Save(file,()=>true));Assert.Equal(original,File.ReadAllText(file));
                var editor=new ProfileEditorWindow(workspace);
                Assert.True(editor.NavigateToProblem(workspace.Draft.Check().First(p=>p.List==DraftList.Signals&&p.Field=="address")));
                Assert.False(editor.SaveAllowed);
                editor.Close();
                workspace.Draft.Change(()=>{workspace.Draft.Root["signals"]!["WordBit"]="M903";workspace.Draft.Root["signals"]!["WordData"]="M904";});
                Assert.Empty(workspace.Draft.Check());
                var repaired=Path.Combine(root,"repaired.json");
                Assert.Null(workspace.SaveNew(repaired));Assert.Equal(original,File.ReadAllText(file));
                model.EndProfileRepair();
                Assert.True(model.Open(repaired));Assert.Equal("repair-native-map",model.Profile!.Profile.Id);
                Assert.Equal(bit.Address,model.Profile.Profile.Signals["NativeBit"]);
                // The same entry point used by Open File and drag/drop shows the repair editor,
                // then leaves the valid selection untouched when the repair is cancelled.
                foreach(string bad in new[]{"{not-json","{\"schema\":\"nexa-scenario/0.1\",\"schema\":\"nexa-scenario/0.1\"}","{\"schema\":\"nexa-scenario/0.1\",\"id\":123}"})
                {
                    string badPath=Path.Combine(root,"bad.json");File.WriteAllText(badPath,bad);
                    Assert.False(model.Open(badPath));Assert.Null(model.PendingRepair);
                    Assert.False(ProfileFile.Read(bad).CanRepair);
                }
                string badUtf=Path.Combine(root,"utf.json");File.WriteAllBytes(badUtf,new byte[]{0xff,0xfe,0x01});
                Assert.False(model.Open(badUtf));Assert.Null(model.PendingRepair);
                string oversized=Path.Combine(root,"oversized.json");
                using(var large=new FileStream(oversized,FileMode.CreateNew))large.SetLength(16*1024*1024+1);
                Assert.False(model.Open(oversized));Assert.Null(model.PendingRepair);
                var valid=model.Profile;
                var mainWindow=new MainWindow(model);
                bool presented=false;
                try
                {
                    Assert.False(mainWindow.OpenProfilePath(file,showRepair:repair=>
                    {
                        presented=true;Assert.False(repair.SaveAllowed);Assert.NotNull(model.PendingRepair);
                        Assert.Contains("오류 수정",repair.Title);repair.Close();return false;
                    }));
                    Assert.True(presented);Assert.Null(model.PendingRepair);Assert.Same(valid,model.Profile);
                }
                finally{mainWindow.Close();}

            }
            finally{model?.DisposeAsync().AsTask().GetAwaiter().GetResult();Directory.Delete(root,true);}
        });
        [Fact]
        public void Header_reload_control_exists_for_the_current_profile() => PreviewTests.OnSta(() =>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            MainWindow? window=null;
            BenchViewModel? model=null;
            try
            {
                string profiles=Path.Combine(root,"profiles");Directory.CreateDirectory(profiles);
                File.Copy(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"),Path.Combine(profiles,"copy.json"));
                model=new BenchViewModel(profiles,Path.Combine(root,"data"),_=>throw new InvalidOperationException("must not connect"),a=>a());
                window=new MainWindow(model);
                Assert.NotNull(window.FindName("ReloadProfileButton"));
            }
            finally
            {
                if(model is not null)model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                window?.Close();
                Directory.Delete(root,true);
            }
        });
        [Fact]
        public void External_edit_reloads_idle_profile_twice_observed_preserving_scenario() => WithReload((model,path,original)=>
        {
            model.Scenario=model.Scenarios.Last();
            string id=model.Scenario!.Id;
            var old=model.Profile;
            var before=File.GetLastWriteTimeUtc(path);
            Assert.Null(ProfileFile.Save(path,original.Replace("EQP-01","EQP-02")));
            File.SetLastWriteTimeUtc(path,before);
            model.ObserveProfileDisk(true);
            Assert.True(model.ProfileReloadPending);
            Assert.Same(old,model.Profile);
            model.ObserveProfileDisk(true);
            Assert.False(model.ProfileReloadPending);
            Assert.NotSame(old,model.Profile);
            Assert.Equal(id,model.Scenario!.Id);
            Assert.Contains("EQP-02",model.Profile!.Profile.Written);
            Assert.Single(model.Profiles);
            var updated=model.Profile; model.ObserveProfileDisk(true); Assert.Same(updated,model.Profile);
            Assert.All(model.Links,row=>Assert.False(row.Item.Status.IsOpen));
        });

        [Fact]
        public void Invalid_or_deleted_external_profile_keeps_snapshot_and_blocks_new_actions() => WithReload((model,path,original)=>
        {
            var old=model.Profile;
            File.WriteAllText(path,"{not-json");
            model.ObserveProfileDisk(true); model.ObserveProfileDisk(true);
            Assert.True(model.ProfileReloadPending);
            Assert.Equal(model.ProfileReloadStatus,model.StartLock);
            Assert.Same(old,model.Profile);
            Assert.False(model.CanStart);
            Assert.All(model.Links,row=>Assert.False(row.CanConnect));
            Assert.False(model.ReloadProfile());
            File.Delete(path);
            model.ObserveProfileDisk(true);
            Assert.True(model.ProfileReloadPending);
            Assert.Same(old,model.Profile);
            File.WriteAllText(path,original);
            model.ObserveProfileDisk(true);
            Assert.False(model.ProfileReloadPending);
            Assert.Same(old,model.Profile);
        });

        [Fact]
        public void External_edit_is_deferred_when_modal_and_can_be_reloaded_by_header() => WithReload((model,path,original)=>
        {
            var old=model.Profile;
            var window=new MainWindow(model);
            try
            {
                File.WriteAllText(path,original.Replace("EQP-01","EQP-03"));
                model.ObserveProfileDisk(false);model.ObserveProfileDisk(false);
                Assert.True(model.ProfileReloadPending);Assert.Same(old,model.Profile);
                var button=Assert.IsType<NexaFramework.Design.Wpf.ButtonWidget>(window.FindName("ReloadProfileButton"));
                button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.False(model.ProfileReloadPending);
                Assert.Contains("EQP-03",model.Profile!.Profile.Written);
            }
            finally { window.Close(); }
        });

        [Fact]
        public void Connected_profile_is_not_reloaded_or_disconnected_and_stale_new_connections_are_refused()
        {
            var fake=new LinkTests.SignalFake();
            WithReload((model,path,original)=>
            {
                var old=model.Profile;
                var plc=model.Links.First(row=>row.Item.Setup.Link.Signals && row.Item.Setup.Role!=NexaTestBench.Core.LinkRole.None);
                model.Connect(plc);
                Assert.True(plc.Item.Status.IsOpen);
                File.WriteAllText(path,original.Replace("EQP-01","EQP-04"));
                model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
                Assert.Same(old,model.Profile);
                Assert.True(plc.Item.Status.IsOpen);
                Assert.False(model.CanReloadProfile);
                Assert.False(model.ReloadProfile());
                Assert.False(model.CanStart);
                model.Disconnect(plc);
                Assert.False(plc.Item.Status.IsOpen);
                model.ObserveProfileDisk(true);
                Assert.NotSame(old,model.Profile);
                Assert.False(model.ProfileReloadPending);
                Assert.All(model.Links,row=>Assert.False(row.Item.Status.IsOpen));
            },_=>fake);
        }

        [Fact]
        public void Connect_checks_disk_before_timer_catches_external_edit() => WithReload((model,path,original)=>
        {
            var row=model.Links.First(item=>item.Item.Setup.Role!=NexaTestBench.Core.LinkRole.None);
            File.WriteAllText(path,original.Replace("EQP-01","EQP-05"));
            model.Connect(row); // injected link factory throws if the stale plan tries to connect
            Assert.True(model.ProfileReloadPending);
            Assert.False(row.Item.Status.IsOpen);
        });

        [Fact]
        public void Connect_all_checks_disk_before_timer_and_does_not_start_any_link() => WithReload((model,path,original)=>
        {
            File.WriteAllText(path,original.Replace("EQP-01","EQP-05"));
            model.ConnectAll();
            Assert.True(model.ProfileReloadPending);
            Assert.All(model.Links,row=>Assert.False(row.Item.Status.IsOpen));
        });

        [Fact]
        public void Duplicate_profile_id_change_does_not_replace_other_loaded_file() => WithReload((model,path,original)=>
        {
            string other=Path.Combine(Path.GetDirectoryName(path)!,"other.json");
            File.WriteAllText(other,original.Replace("my-cim","other-id"));
            Assert.True(model.Open(other,choose:false));
            var old=model.Profile;
            File.WriteAllText(path,original.Replace("my-cim","other-id"));
            model.ObserveProfileDisk(true); model.ObserveProfileDisk(true);
            Assert.True(model.ProfileReloadPending);
            Assert.Same(old,model.Profile);
            Assert.Equal(2,model.Profiles.Count);
            Assert.False(model.ReloadProfile());
        });

        [Fact]
        public void Poll_detects_atomic_replacement_and_same_metadata_eventually() => WithReload((model,path,original)=>
        {
            model.PollProfileDisk(true);
            var old=model.Profile;
            var time=File.GetLastWriteTimeUtc(path);
            Assert.Null(ProfileFile.Save(path,original.Replace("EQP-01","EQP-06")));
            File.SetLastWriteTimeUtc(path,time);
            for(int i=0;i<8;i++)model.PollProfileDisk(true);
            Assert.NotSame(old,model.Profile);
            Assert.Contains("EQP-06",model.Profile!.Profile.Written);
            Assert.False(model.ProfileReloadPending);
        });

        [Fact]
        public void External_edit_during_active_run_does_not_replace_plan_or_stop_it() => PreviewTests.OnSta(()=>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            System.Threading.SynchronizationContext.SetSynchronizationContext(new System.Windows.Threading.DispatcherSynchronizationContext());
            var ui=System.Windows.Threading.Dispatcher.CurrentDispatcher;
            BenchViewModel? model=null;
            try
            {
                string profiles=Path.Combine(root,"profiles");Directory.CreateDirectory(profiles);
                string path=Path.Combine(profiles,"sample.json");
                string original=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
                File.WriteAllText(path,original);
                model=new BenchViewModel(profiles,Path.Combine(root,"data"),
                    setup=>setup.Link.Signals?(NexaTestBench.Links.ILinkConnection)new LinkTests.SignalFake():new RunTests.ConnectedFake(()=>{}),a=>ui.BeginInvoke(a)){Confirm=(_,_)=>true};
                model.ConnectAll();RunTests.Wait(()=>model.CanStart);
                var plan=model.Plan;
                var old=model.Profile;
                var run=model.StartAsync();
                RunTests.Wait(()=>model.IsRunning);
                File.WriteAllText(path,original.Replace("EQP-01","EQP-07"));
                model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
                Assert.True(model.ProfileReloadPending);
                Assert.True(model.IsRunning);
                Assert.Same(old,model.Profile);
                Assert.Same(plan,model.Plan);
                var stop=model.StopAndWaitAsync();RunTests.Wait(()=>stop.IsCompleted&&run.IsCompleted);
                Assert.NotNull(model.Record);
                var record=model.Record;
                model.DisconnectAll();
                RunTests.Wait(()=>model.Links.All(link=>!link.Item.Status.IsOpen));
                model.ObserveProfileDisk(true);
                Assert.Same(record,model.Record);
                Assert.Same(old,model.Profile);
                Assert.True(model.ReloadProfile());
                Assert.Null(model.Record);
                Assert.False(model.ProfileReloadPending);
            }
            finally
            {
                if(model is not null)
                {
                    if(model.IsRunning){var stop=model.StopAndWaitAsync();RunTests.Wait(()=>stop.IsCompleted);}
                    var closed=model.DisposeAsync().AsTask();RunTests.Wait(()=>closed.IsCompleted);
                }
                Directory.Delete(root,true);
            }
        });
        [Fact]
        public void Changed_connection_address_requires_explicit_reload_confirmation() => WithReload((model,path,original)=>
        {
            var old=model.Profile;
            string updated=original.Replace("192.0.2.20:7000","192.0.2.21:7000");
            Assert.NotEqual(original,updated);
            File.WriteAllText(path,updated);
            model.ObserveProfileDisk(true);model.ObserveProfileDisk(true);
            Assert.Same(old,model.Profile);
            Assert.True(model.ProfileReloadPending);
            model.Confirm=(_,_)=>false;
            Assert.False(model.ReloadProfile());
            Assert.Same(old,model.Profile);
            model.Confirm=(_,_)=>true;
            Assert.True(model.ReloadProfile());
            Assert.Contains("192.0.2.21:7000",model.Profile!.Profile.Written);
            Assert.False(model.ProfileReloadPending);
            Assert.All(model.Links,row=>Assert.False(row.Item.Status.IsOpen));
        });
        [Fact]
        public void Reload_confirmation_does_not_apply_replaced_candidate() => WithReload((model,path,original)=>
        {
            var old=model.Profile;
            string first=original.Replace("192.0.2.20:7000","192.0.2.21:7000");
            string later=original.Replace("192.0.2.20:7000","192.0.2.22:7000");
            File.WriteAllText(path,first);
            model.Confirm=(_,_)=>{File.WriteAllText(path,later);return true;};
            Assert.False(model.ReloadProfile());
            Assert.Same(old,model.Profile);
            Assert.True(model.ProfileReloadPending);
            model.Confirm=(_,_)=>true;
            Assert.True(model.ReloadProfile());
            Assert.Contains("192.0.2.22:7000",model.Profile!.Profile.Written);
        });
        private static void WithReload(Action<BenchViewModel,string,string> action,
            Func<NexaTestBench.Core.LinkSetup,NexaTestBench.Links.ILinkConnection>? open=null) => PreviewTests.OnSta(()=>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            BenchViewModel? model=null;
            try
            {
                string profiles=Path.Combine(root,"profiles");Directory.CreateDirectory(profiles);
                string path=Path.Combine(profiles,"sample.json");
                string original=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
                File.WriteAllText(path,original);
                model=new BenchViewModel(profiles,Path.Combine(root,"data"),open??(_=>throw new InvalidOperationException("no connection allowed")),a=>a());
                model.Confirm=(_,_)=>true;
                action(model,path,original);
            }
            finally
            {
                if(model is not null)model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                Directory.Delete(root,true);
            }
        });
        [Fact]
        public void Bundled_profile_is_never_overwritten_and_invalid_draft_cannot_save() => PreviewTests.OnSta(() =>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
            string bundles=Path.Combine(root,"profiles");Directory.CreateDirectory(bundles);
            try
            {
                string source=Path.Combine(bundles,"sample.json");
                string original=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
                File.WriteAllText(source,original);
                var workspace=new ProfileEditWorkspace(source,original,bundles,Path.Combine(root,"drafts"));
                workspace.Draft.Change(()=>workspace.Draft.Root["name"]="새 이름");
                Assert.NotNull(workspace.Save(source,()=>true));
                Assert.Equal(original,File.ReadAllText(source));
                string output=Path.Combine(root,"copy.json");
                Assert.Null(workspace.Save(output,()=>false));
                Assert.Equal("새 이름",ProfileFile.Read(File.ReadAllText(output)).Profile!.Name);
                workspace.Draft.Change(()=>workspace.Draft.Root.Remove("modes"));
                Assert.NotNull(workspace.Save(Path.Combine(root,"bad.json"),()=>true));
                Assert.False(File.Exists(Path.Combine(root,"bad.json")));
            }
            finally { Directory.Delete(root,true); }
        });

        [Fact]
        public void Concurrent_external_edit_requires_new_confirmation() => PreviewTests.OnSta(() =>
        {
            string root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(root);
            try
            {
                string source=Path.Combine(root,"source.json");
                string original=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
                File.WriteAllText(source,original);
                var workspace=new ProfileEditWorkspace(source,original,Path.Combine(root,"profiles"),Path.Combine(root,"drafts"));
                workspace.Draft.Change(()=>workspace.Draft.Root["name"]="변경");
                File.WriteAllText(source,"external edit");
                Assert.NotNull(workspace.Save(source,()=>false));
                Assert.Equal("external edit",File.ReadAllText(source));
                Assert.Null(workspace.Save(source,()=>true));
                Assert.Equal("external edit",File.ReadAllText(source+".bak"));
            }
            finally { Directory.Delete(root,true); }
        });
    }
}
