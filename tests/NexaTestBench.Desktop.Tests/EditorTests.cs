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
