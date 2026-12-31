using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.Desktop.Tests.MainScreenTests;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>연결 상태와 시뮬레이터 설정을 한곳에 모은 연결 화면.</summary>
    public sealed class ConnectionPageTests
    {
        private const string Plc="devices:\n  - name: PLC1\n    listenAddress: 127.0.0.1\n    port: 57930\n    mapFile: demo.map.xml\n    workflowFolder: workflows\n    writeInitValues: true\n";
        private const string Secs="secs:\n  - name: SECS1\n    role: host\n    mode: active\n    address: 127.0.0.1\n    port: 57931\n    deviceId: 23\n    autoReply: marked\n";
        private static void Click(Button button)=>button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        [Fact]
        public void Chosen_link_leads_to_the_settings_of_its_kind_and_back()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();
            Assert.Equal(new[] { "연결 상태","PLC 에뮬레이터","SECS 시뮬레이터","호환성 점검" },page.Sections.Select(section=>section.Name));
            Assert.Equal("status",page.Current);
            var button=(ButtonWidget)page.Links.FindName("SimulatorButton");var table=(DataGrid)page.Links.FindName("LinkTable");
            foreach(var row in place.Model.Links)
            {
                table.SelectedItem=row;Layout(panel);
                string? expected=row.Item.Setup.Link.Kind switch{"mc3e"=>"plc","hsms"=>"secs",_=>null};
                Assert.Equal(expected is not null,button.Visibility==Visibility.Visible);
                if(expected is null)continue;
                Click(button);Assert.Equal(expected,page.Current);
                window.ShowLinks();Assert.Equal("status",page.Current);
                window.ShowSimulatorSettings();Assert.Equal(expected,page.Current);window.ShowLinks();
            }
            Assert.Contains(place.Model.Links,row=>row.Item.Setup.Link.Kind=="mc3e");Assert.Contains(place.Model.Links,row=>row.Item.Setup.Link.Kind is null or "tcp");
            Assert.Equal(0,place.Runner.Calls);
            table.SelectedItem=place.Model.Links.First(row=>row.Item.Setup.Link.Kind=="mc3e");Layout(panel);RunTests.Settle();Layout(panel);Capture(panel,"page-links-light");
            window.Close();
        });

        [Fact]
        public void One_button_stands_out_as_the_next_thing_to_do()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();page.Show("plc");Layout(panel);
            var view=page.View<SimulatorSettingsView>("plc");
            ButtonWidget[] all=new ButtonWidget[]{view.FileButton,view.ReadButton,view.SaveButton,view.CheckButton};
            ButtonWidget Next()=>Assert.Single(all,button=>button.Variant==ButtonVariant.Primary);
            Assert.Same(view.ReadButton,Next());Assert.Equal("설정 파일 읽기 필요",view.CheckButton.DisabledReason);
            Click(view.ReadButton);Assert.Equal(Plc,view.Yaml.Text);Assert.Same(view.CheckButton,Next());Assert.Equal("바뀐 내용 없음",view.SaveButton.DisabledReason);
            Layout(panel);Capture(panel,"page-plc-light");
            view.Yaml.Text+="# 메모\n";Assert.Same(view.SaveButton,Next());Assert.False(view.CheckButton.IsEnabled);
            Assert.Contains("장치에는 적용하지 않음",view.Status);Assert.Equal(new[] { "PLC 에뮬레이터" },page.Unsaved);
            Assert.EndsWith("*",(string)((TabItem)((TabControl)page.FindName("SectionTabs")).Items[1]).Header);
            // 저장하기 전에는 파일이 그대로고, 저장하면 원래 내용이 백업으로 남는다.
            Assert.Equal(Plc,File.ReadAllText(place.PlcPath));
            Click(view.SaveButton);Assert.EndsWith("# 메모\n",File.ReadAllText(place.PlcPath));Assert.Contains(Directory.GetFiles(place.Folder),file=>file!=place.PlcPath&&!file.EndsWith(".exe")&&File.ReadAllText(file)==Plc);
            Assert.Empty(page.Unsaved);Assert.Same(view.CheckButton,Next());Assert.Equal(0,place.Runner.Calls);
            Click(view.CheckButton);RunTests.Settle();Assert.Equal(1,place.Runner.Calls);Assert.Contains("통과",view.Status);
            BenchTheme.Apply(window,true);Layout(panel);Capture(panel,"page-plc-dark");
            window.Close();
        });

        [Fact]
        public void Missing_choice_is_shown_where_it_is_made()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place(remembered:false);var (window,page,panel)=place.Open();page.Show("secs");Layout(panel);
            var view=page.View<SimulatorSettingsView>("secs");
            Assert.Equal(ButtonVariant.Primary,view.FileButton.Variant);Assert.False(view.ReadButton.IsEnabled);Assert.True(view.Programs.IsExpanded);
            Assert.All(Visuals(view).OfType<FormFieldWidget>(),field=>Assert.False(field.HasError));
            Assert.DoesNotContain(Visuals(view).OfType<Button>(),button=>button is not ButtonWidget&&button.Content is string);
            Capture(panel,"page-secs-empty-light");window.Close();
        });

        [Fact]
        public void Closing_with_unsaved_settings_asks_first()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,_)=place.Open();
            var asked=new List<string>();place.Model.Confirm=(title,text)=>{asked.Add(title+"\n"+text);return false;};
            var view=page.View<SimulatorSettingsView>("plc");Click(view.ReadButton);view.Yaml.Text+="# 메모\n";
            bool closed=false;window.Closed+=(_,_)=>closed=true;window.Close();RunTests.Settle();
            Assert.False(closed);Assert.Contains("PLC 에뮬레이터",Assert.Single(asked));Assert.EndsWith("# 메모\n",view.Yaml.Text);Assert.Equal(Plc,File.ReadAllText(place.PlcPath));
        });

        [Fact]
        public void Compatibility_check_shows_its_verdict_and_what_it_does_not_cover()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();page.Show("check");Layout(panel);
            var check=page.View<NativeCompatibilityPanel>("check");
            Click(page.View<SimulatorSettingsView>("plc").ReadButton);Click(page.View<SimulatorSettingsView>("secs").ReadButton);
            check.DeviceName.Text="PLC1";check.LinkName.Text="SECS1";Click(check.InspectButton);Layout(panel);RunTests.Settle();Layout(panel);Capture(panel,"page-check-light");
            Assert.True(check.Result!.CanMapTransport);
            Assert.Contains(check.Result.Settings,row=>row.StatusText=="지원 안 함"&&row.Tone==VisualTone.Warning);
            var badges=Visuals(check).OfType<StatusBadgeWidget>().Where(badge=>badge.DataContext is NativeCompatibilitySetting).ToArray();
            Assert.NotEmpty(badges);
            // 배지의 글이 "사용…"처럼 잘리지 않는다.
            Assert.All(badges,badge=>{var free=new StatusBadgeWidget{Text=badge.Text,Tone=badge.Tone,Style=badge.Style};free.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));Assert.True(badge.ActualWidth+13>=free.DesiredSize.Width,$"{badge.Text} {badge.ActualWidth} {free.DesiredSize.Width}");});
            check.DeviceName.Text="없는 이름";Assert.Null(check.Result);Click(check.InspectButton);BenchTheme.Apply(window,true);Layout(panel);RunTests.Settle();Layout(panel);Capture(panel,"page-check-dark");
            Assert.False(check.Result!.CanMapTransport);Assert.Equal(0,place.Runner.Calls);
            window.Close();
        });


        [Fact]
        public void Native_settings_import_has_a_visible_entrypoint_in_connection_workspace()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var (window,page,panel)=place.Open();
            var button=page.FindName("NativeSettingsImportButton") as ButtonWidget;
            Assert.NotNull(button);
            Assert.True(button!.IsEnabled);
            window.Close();
        });


        [Fact]
        public void Map_catalog_reuses_native_offsets_and_preserves_unsupported_word_rows()
        {
            const string map=@"<PLCDriver><BlockMap><Block Name=""Status"" DeviceCode=""M"" HeadDevice=""900"" Points=""10""><Item Name=""Ready"" Offset=""2"" Points=""1"" Representation=""BIT""/></Block><Block Name=""Data"" DeviceCode=""D"" HeadDevice=""100"" Points=""4""><Item Name=""LOT_ID"" Offset=""0"" Points=""2"" Representation=""A""/></Block></BlockMap></PLCDriver>";
            var catalog=NativeSettingsCatalog.Plc(map,null,null);
            var bit=Assert.Single(catalog.Rows.Where(r=>r.CanImport));
            Assert.Equal("Status.Ready",bit.Name);Assert.Equal("M902",bit.Address);
            Assert.Contains(catalog.Rows,r=>r.Name=="Data.LOT_ID"&&!r.CanImport&&r.Address=="D100");
            var profile=ProfileFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.json"))).Profile!;
            var draft=NativeSettingsDraft.Build(profile,profile.Modes.Single(),new("plc",true,true,"127.0.0.1","57930",null,new[]{bit}));
            var saved=ProfileFile.Read(draft.Written).Profile!;
            Assert.NotEqual(profile.Id,saved.Id);
            Assert.Equal("M902",saved.Signals["Status.Ready"]);
            Assert.Equal(profile.Scenarios.Count,saved.Scenarios.Count);
            Assert.False(profile.Signals.ContainsKey("Status.Ready"));
            Assert.Throws<InvalidDataException>(()=>NativeSettingsDraft.Build(profile,profile.Modes.Single(),new("plc",true,true,"127.0.0.1","57930",null,new[]{bit with{Address="M100"}})));
        }

        [Fact]
        public void Smd_catalog_and_yaml_apply_to_real_profile_link_without_touching_original()
        {
            const string smd=@"<SECSMessage><Request><Header><MessageName>NewReq</MessageName><Stream>2</Stream><Function>17</Function><Direction>H-&gt;E</Direction><Wait>True</Wait><AutoReply>False</AutoReply></Header><DataItem/></Request><Reply><Header><MessageName>NewAnswer</MessageName><Stream>2</Stream><Function>18</Function><Direction>H&lt;-E</Direction><Wait>False</Wait></Header><DataItem><A ItemName=""TIME"" Count=""16"" Fixed=""False"">DEMO</A></DataItem></Reply></SECSMessage>";
            const string yaml="secs:\n  - name: native\n    role: equipment\n    mode: passive\n    address: 127.0.0.1\n    port: 57932\n    deviceId: 7\n    t3: 8\n    smdFile: sample.smd\n";
            var catalog=NativeSettingsCatalog.Secs(smd);Assert.Equal(2,catalog.Rows.Count);Assert.All(catalog.Rows,r=>Assert.True(r.CanImport));
            Assert.Contains(catalog.Rows,r=>r.Address=="S2F17"&&r.Type.Contains("W"));
            var settings=NativeSimulatorConfigInspector.InspectSingle(yaml,false,"native");
            var profile=ProfileFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.json"))).Profile!;
            var selection=new NativeSettingsSelection("tc",false,false,"127.0.0.1","57932",settings,catalog.Rows);
            var draft=NativeSettingsDraft.Build(profile,profile.Modes.Single(),selection);
            var saved=ProfileFile.Read(draft.Written).Profile!;
            var link=LinkSetup.For(saved,saved.Modes.Single()).Single(s=>s.Link.Id=="tc");
            Assert.Equal("127.0.0.1:57932",link.Address);Assert.Equal("7",link.ValueOf(LinkOptionNames.Session));
            Assert.Equal("8",link.ValueOf("T3"));Assert.Equal("host",link.ValueOf(LinkOptionNames.SecsRole));
            Assert.True(saved.Messages.ContainsKey("S2F17"));Assert.True(saved.Messages.ContainsKey("S2F18"));
            Assert.False(profile.Messages.ContainsKey("S2F17"));
            Assert.Throws<InvalidDataException>(()=>NativeSettingsDraft.Build(profile,profile.Modes.Single(),selection with{ReplaceNative=true}));
        }

        [Fact]
        public void Source_snapshot_rejects_changed_definition_and_external_xml_resolution()
        {
            using var place=new Place();
            string path=Path.Combine(place.Folder,"local.xml");
            File.WriteAllText(path,"<PLCDriver/>");
            var snapshot=NativeSourceSnapshot.Read(path,".xml");
            Assert.True(snapshot.Current());File.WriteAllText(path,"<PLCDriver>change</PLCDriver>");Assert.False(snapshot.Current());
            Assert.Throws<System.Xml.XmlException>(()=>NativeSettingsCatalog.Plc("<!DOCTYPE PLCDriver SYSTEM 'file:///unread.xml'><PLCDriver/>",null,null));
        }


        [Fact]
        public void Connect_all_stops_before_opening_any_socket_when_a_link_setting_is_invalid()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="my-cim");
            var active=model.Links.Where(row=>row.Item.Setup.Role!=LinkRole.None).ToArray();
            Assert.True(active.Length>1);
            active.Last().Item.Setup.Set(LinkSetup.PortField,"0");
            model.ConnectAll(); // fixture throws if any link opens
            Assert.All(active,row=>Assert.False(row.Item.Status.IsOpen));
            Assert.NotEmpty(model.Notice);
        });

        [Fact]
        public void Link_settings_save_failure_retains_prior_value_and_does_not_close_dialog()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            var row=model.Links.First(r=>r.CanEdit);string prior=row.Item.Setup.Port;
            Directory.CreateDirectory(Path.Combine(place.Folder,"links.json"));
            Assert.False(model.ApplySettings(row,new Dictionary<string,string>{{LinkSetup.PortField,"55777"}}));
            Assert.Equal(prior,row.Item.Setup.Port);
        });


        [Fact]
        public void Native_import_dialog_reads_existing_yaml_and_previews_selected_definition_on_sta()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="client-plc-tc-demo");
            File.WriteAllText(Path.Combine(place.Folder,"demo.map.xml"),@"<PLCDriver><BlockMap><Block Name=""Status"" DeviceCode=""M"" HeadDevice=""900"" Points=""10""><Item Name=""Ready"" Offset=""2"" Points=""1"" Representation=""BIT""/></Block></BlockMap></PLCDriver>");
            var plc=new SimulatorWorkspace(SimulatorKind.Plc,place.Runner);plc.Configure(new(place.Folder,place.PlcPath));
            var secs=new SimulatorWorkspace(SimulatorKind.Secs,place.Runner);
            var dialog=new NativeSettingsImportWindow(model,model.Profile!,model.Mode!,plc,secs);
            // The modal import window owns Ctrl+F, never the background connection log.
            Assert.True(System.Windows.Input.ApplicationCommands.Find.CanExecute(null,dialog));
            Assert.Contains(dialog.InputBindings.OfType<System.Windows.Input.KeyBinding>(),binding=>
                binding.Key==System.Windows.Input.Key.F&&binding.Modifiers==System.Windows.Input.ModifierKeys.Control&&binding.Command==System.Windows.Input.ApplicationCommands.Find);
            var search=Assert.IsType<TextBox>(dialog.Search);
            search.Text="Ready";search.SelectionLength=0;
            System.Windows.Input.ApplicationCommands.Find.Execute(null,dialog);
            Assert.Equal(search.Text.Length,search.SelectionLength);
            search.Clear();
            Assert.Contains(HelpTopic.Of(dialog)!.Keys,key=>key.Keys=="Ctrl+F");
            var item=Assert.Single(dialog.CatalogGrid.Items.OfType<NativeCatalogRow>());
            dialog.CatalogGrid.SelectedItem=item;
            Click(dialog.PreviewButton);
            Assert.True(dialog.SaveButton.IsEnabled,dialog.ImportStatus);
            Assert.Contains("M902",dialog.PreviewDraft!.Written);
            string output=Path.Combine(place.Folder,"imported.json");
            Assert.True(dialog.SaveTo(output),dialog.ImportStatus);
            Assert.True(File.Exists(output));Assert.False(dialog.SaveTo(output));
            File.AppendAllText(Path.Combine(place.Folder,"demo.map.xml"),"<!-- changed -->");
            Click(dialog.PreviewButton);
            Assert.False(dialog.SaveButton.IsEnabled);
            Assert.False(dialog.SaveTo(Path.Combine(place.Folder,"stale.json")));
            Assert.True(model.Open(output));
            Assert.Equal("127.0.0.1:57930",model.Links.Single(r=>r.Item.Setup.Link.Id=="plc").Address);
            Assert.Equal("M902",model.Profile!.Profile.Signals["Status.Ready"]);
            Assert.Equal(0,place.Runner.Calls);
            dialog.Close();
        });


        [Fact]
        public void Native_import_save_new_is_create_only_and_keeps_existing_bytes()
        {
            using var place=new Place();
            string path=Path.Combine(place.Folder,"already.json");
            File.WriteAllText(path,"existing bytes");
            var workspace=new ProfileEditWorkspace(null,place.Model.Profile!.Profile.Written,place.Model.ProfileFolder,Path.Combine(place.Folder,"draft"));
            Assert.NotNull(workspace.SaveNew(path));
            Assert.Equal("existing bytes",File.ReadAllText(path));
            Assert.Null(workspace.SavedPath);
        }

        [Fact]
        public void Native_default_definitions_are_created_once_and_explicit_invalid_selection_blocks()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="client-plc-tc-extended-demo");
            foreach(var row in model.Links.Where(r=>r.Item.Setup.Role!=LinkRole.None&&r.Item.Setup.Link.Kind is "mc3e" or "hsms"))
            {
                var definition=new NativeDefinitionWorkspace(place.Folder,row.Item.Setup);
                var first=definition.Ensure();
                Assert.True(first.Generated);
                Assert.NotEmpty(first.Catalog.Rows);
                var original=File.ReadAllBytes(first.Path);
                Assert.Equal(first.Path,definition.Ensure().Path);
                var selected=Path.Combine(place.Folder,Guid.NewGuid()+Path.GetExtension(first.Path));
                File.WriteAllBytes(selected,original);
                definition.Select(selected);
                Assert.False(definition.Ensure().Generated);
                File.WriteAllText(selected,"invalid XML");
                Assert.ThrowsAny<Exception>(()=>definition.Ensure());
                Assert.Equal("invalid XML",File.ReadAllText(selected));
                Assert.Equal(original,File.ReadAllBytes(first.Path));

                definition.UseDefault();
                Assert.Equal(first.Path,definition.Ensure().Path);
                Assert.ThrowsAny<Exception>(()=>definition.Select(selected));
                Assert.ThrowsAny<Exception>(()=>definition.Ensure());
                definition.UseDefault();
                File.WriteAllText(first.Path,"invalid default");
                Assert.ThrowsAny<Exception>(()=>definition.Ensure());
                Assert.Equal("invalid default",File.ReadAllText(first.Path));
            }
        });
        [Fact]
        public void Invalid_explicit_definition_blocks_connection_before_open()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="client-plc-tc-extended-demo");
            var row=model.Links.First(r=>r.CanConnect&&r.Item.Setup.Link.Kind=="mc3e");
            var workspace=new NativeDefinitionWorkspace(place.Folder,row.Item.Setup);
            var valid=workspace.Ensure();
            var file=Path.Combine(place.Folder,"selected.xml");
            File.Copy(valid.Path,file);
            workspace.Select(file);File.WriteAllText(file,"invalid");
            model.Connect(row);
            Assert.False(row.Item.Status.IsOpen);
            Assert.Contains("MAP/SMD",model.Notice);
            Assert.Equal("invalid",File.ReadAllText(file));
        });
        [Fact]
        public void Shipped_native_demo_catalog_matches_profile_signals_and_secs_shapes()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="client-plc-tc-demo");
            var profile=model.Profile!.Profile;
            var plc=NativeSettingsCatalog.Plc(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.map.xml")),null,null);
            var secs=NativeSettingsCatalog.Secs(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","client-plc-tc-demo.smd")));
            Assert.Equal(profile.Signals.Values.OrderBy(v=>v),plc.Rows.Where(r=>r.CanImport).Select(r=>r.Address).OrderBy(v=>v));
            foreach(var entry in profile.Messages)
            {
                var row=Assert.Single(secs.Rows.Where(r=>r.Address==entry.Key));
                Assert.True(row.CanImport,row.Name);
                var original=System.Text.Json.Nodes.JsonNode.Parse(profile.Written)!["messages"]![entry.Key]!["body"];
                var imported=System.Text.Json.Nodes.JsonNode.Parse(row.DefinitionJson!)!["body"];
                Assert.Equal(original!.ToJsonString(),imported!.ToJsonString());
            }
        });
        [Fact]
        public void Native_EQ01_MAP_mixed_selection_previews_valid_bit_signals_and_preserves_reference()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place();var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="client-plc-tc-demo");
            var source=model.Profile!;
            model.SelectedLink=model.Links.Single(r=>r.Item.Setup.Link.Id=="plc");
            string file=Path.Combine(place.Folder,"demo.map.xml");
            File.Copy(Path.Combine(AppContext.BaseDirectory,"profiles","EQ01_PLC_MAP.xml"),file);
            byte[] original=File.ReadAllBytes(file);
            var native=NexaEmulator.Tags.PlcMapReader.Load(file);
            var plc=new SimulatorWorkspace(SimulatorKind.Plc,place.Runner);plc.Configure(new(place.Folder,place.PlcPath));
            var secs=new SimulatorWorkspace(SimulatorKind.Secs,place.Runner);
            var dialog=new NativeSettingsImportWindow(model,source,model.Mode!,plc,secs);
            var rows=dialog.CatalogGrid.Items.OfType<NativeCatalogRow>().ToArray();
            Assert.Equal(native.Blocks.Sum(b=>b.Items.Count),rows.Length);
            Assert.Contains(rows,r=>r.Address=="W1000.0"&&!r.CanImport);
            Assert.Contains(rows,r=>r.Address=="D2001"&&!r.CanImport);
            Assert.Contains(rows,r=>r.Address=="B1A0"&&r.CanImport);
            foreach(var row in rows)dialog.CatalogGrid.SelectedItems.Add(row);
            Click(dialog.PreviewButton);
            Assert.True(dialog.SaveButton.IsEnabled,dialog.ImportStatus);
            Assert.Contains("참고",dialog.ImportStatus);
            Assert.Contains("D2001",dialog.PreviewText);
            Assert.Contains("W1000.0",dialog.PreviewText);
            string output=Path.Combine(place.Folder,"map-imported.json");
            Assert.True(dialog.SaveTo(output),dialog.ImportStatus);
            Assert.True(model.Open(output),model.Notice);
            var profile=model.Profile!.Profile;
            Assert.Equal(source.Profile.Signals.Count+rows.Count(r=>r.CanImport),profile.Signals.Count);
            foreach(var row in rows.Where(r=>r.CanImport))Assert.Equal(row.Address,profile.Signals[row.Name]);
            foreach(var row in rows.Where(r=>!r.CanImport))Assert.DoesNotContain(row.Name,profile.Signals.Keys);
            Assert.Equal(file,model.NativeDefinitions(model.Links.Single(r=>r.Item.Setup.Link.Id=="plc")).Ensure().Path);
            Assert.Equal(Path.Combine(Path.GetDirectoryName(source.Path)!,"client-plc-tc-demo.smd"),model.NativeDefinitions(model.Links.Single(r=>r.Item.Setup.Link.Id=="tc")).Ensure().Path);
            Assert.Equal(original,File.ReadAllBytes(file));Assert.Equal(0,place.Runner.Calls);
            dialog.Close();
        });

        [Fact]
        public void Native_MAIN_MAP_word_only_is_readable_and_copyable_without_executable_signal_import()=>PreviewTests.OnSta(()=>
        {
            using var place=new Place(false);var model=place.Model;
            model.Profile=model.Profiles.First(p=>p.Profile.Id=="client-plc-tc-demo");
            var source=model.Profile!;
            model.SelectedLink=model.Links.Single(r=>r.Item.Setup.Link.Id=="plc");
            var plc=new SimulatorWorkspace(SimulatorKind.Plc,place.Runner);var secs=new SimulatorWorkspace(SimulatorKind.Secs,place.Runner);
            var copied=new List<string>();
            var dialog=new NativeSettingsImportWindow(model,source,model.Mode!,plc,secs){WriteClipboard=copied.Add};
            string file=Path.Combine(place.Folder,"MAIN_MAP.xml");
            File.Copy(Path.Combine(AppContext.BaseDirectory,"profiles","MAIN_MAP.xml"),file);
            byte[] original=File.ReadAllBytes(file);
            Assert.True(dialog.ReadDefinitionFile(file),dialog.ImportStatus);
            var rows=dialog.CatalogGrid.Items.OfType<NativeCatalogRow>().ToArray();
            Assert.Equal(NexaEmulator.Tags.PlcMapReader.Load(file).Blocks.Sum(b=>b.Items.Count),rows.Length);
            Assert.All(rows,row=>Assert.False(row.CanImport));
            var lot=Assert.Single(rows.Where(r=>r.Address=="D1023"));
            Assert.Contains("A",lot.Type);Assert.Contains("10",lot.Detail);Assert.Contains("문자열",lot.Support);
            Assert.Contains(rows,r=>r.Address=="D1000"&&r.Type=="I");
            foreach(var row in rows)dialog.CatalogGrid.SelectedItems.Add(row);
            Click(dialog.CopyCatalogButton);
            Assert.Contains("D1023",Assert.Single(copied));Assert.Contains("D1000",copied[0]);
            Click(dialog.PreviewButton);Assert.False(dialog.SaveButton.IsEnabled);Assert.Contains("참고 전용",dialog.ImportStatus);
            Assert.Null(dialog.PreviewDraft);Assert.Same(source,model.Profile);
            var workspace=model.NativeDefinitions(model.Links.Single(r=>r.Item.Setup.Link.Id=="plc"));
            workspace.Select(file);Assert.Equal(file,workspace.Ensure().Path);Assert.Equal(rows.Length,workspace.Ensure().Catalog.Rows.Count);
            Assert.Same(source,model.Profile); // reference selection alone never rewrites or executes the profile
            string invalid=Path.Combine(place.Folder,"invalid-map.xml");File.WriteAllText(invalid,"not XML");
            Assert.False(dialog.ReadDefinitionFile(invalid));Click(dialog.PreviewButton);
            Assert.False(dialog.SaveButton.IsEnabled);Assert.DoesNotContain("원본은 열렸습니다",dialog.ImportStatus);
            Assert.Equal(original,File.ReadAllBytes(file));Assert.Equal(0,place.Runner.Calls);
            dialog.Close();
        });
        private sealed class Runner:ISimulatorProcessRunner
        {
            public int Calls {get;private set;}
            public Task<SimulatorProcessResult> CheckAsync(SimulatorProcessSpec spec,TimeSpan timeout,CancellationToken token){Calls++;return Task.FromResult(new SimulatorProcessResult(0,false,"checked 1 file","") );}
            public int Launch(SimulatorProcessSpec spec)=>throw new InvalidOperationException("must not launch");
        }
        private sealed class Place:IDisposable
        {
            public string Folder {get;}=TestBcl.TempFolder("connection-page-").FullName;
            public string PlcPath=>Path.Combine(Folder,"emulator.yaml");
            public Runner Runner {get;}=new();
            public BenchViewModel Model {get;}
            public Place(bool remembered=true)
            {
                string secs=Path.Combine(Folder,"simulator.yaml"),cli=Path.Combine(Folder,"NexaEmulator.Console.exe"),editor=Path.Combine(Folder,"NexaEmulator.exe");
                File.WriteAllText(PlcPath,Plc);File.WriteAllText(secs,Secs);File.WriteAllText(cli,"");File.WriteAllText(editor,"");
                if(remembered)Assert.Null(new SimulatorWorkspacePreferences{Plc=new(Folder,PlcPath,cli,editor),Secs=new(Folder,secs,LinkName:"SECS1")}.Save(Path.Combine(Folder,"simulator-workspaces.json")));
                Model=new(Path.Combine(AppContext.BaseDirectory,"profiles"),Folder,_=>throw new InvalidOperationException("settings must never connect"),action=>action()){Confirm=(_,_)=>true};
                Assert.True(Model.Open(Path.Combine(AppContext.BaseDirectory,"profiles","indexer.json")));
            }
            public (MainWindow Window,ConnectionPage Page,FrameworkElement Panel) Open()
            {
                MainWindow.SimulatorRunner=Runner;
                try
                {
                    var (window,panel)=MainScreenTests.Open(Model);((TabControl)window.FindName("Tabs")).SelectedIndex=0;Layout(panel);
                    return(window,(ConnectionPage)((ContentControl)window.FindName("ConnectionHost")).Content,panel);
                }
                finally{MainWindow.SimulatorRunner=null;}
            }
            public void Dispose(){Model.DisposeAsync().AsTask().GetAwaiter().GetResult();SynchronizationContext.SetSynchronizationContext(null);Directory.Delete(Folder,true);}
        }
    }
}
