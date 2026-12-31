using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Threading;
using System.Windows.Controls.Primitives;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class NewProfileUxTests
    {
        [Fact]
        public void Blank_is_editable_without_a_profile_and_never_creates_fake_links_or_steps()=>PreviewTests.OnSta(()=>
        {
            string root=TestBcl.TempFolder("new-profile-blank-").FullName;
            var model=new BenchViewModel(Path.Combine(root,"empty-bundled"),Path.Combine(root,"data"),_=>throw new InvalidOperationException("must not open"),action=>action());
            try
            {
                Assert.Null(model.Profile);Assert.True(model.CanCreateProfile);
                var workspace=Assert.IsType<ProfileEditWorkspace>(model.Editor(true,blank:true));
                Assert.Empty(workspace.Draft.ItemsOf(DraftList.Participants));
                Assert.Empty(workspace.Draft.ItemsOf(DraftList.Modes));
                Assert.Empty(workspace.Draft.ItemsOf(DraftList.Links));
                Assert.Empty(workspace.Draft.ItemsOf(DraftList.Scenarios));
                Assert.NotEmpty(workspace.Check());Assert.Null(ProfileFile.Read(workspace.Draft.Written).Profile);
                Assert.EndsWith("blank-new.json",workspace.DraftPath);
                Assert.NotNull(workspace.Save(Path.Combine(root,"runtime.json"),()=>true));
                Assert.False(File.Exists(Path.Combine(root,"runtime.json")));
                Assert.Null(workspace.KeepDraft());Assert.True(File.Exists(workspace.DraftPath));
                var reopen=Assert.IsType<ProfileEditWorkspace>(model.Editor(true,blank:true));Assert.True(reopen.RestoreDraft());
                Assert.Equal(workspace.Draft.Written,reopen.Draft.Written);
                Assert.Null(model.Profile);Assert.False(model.CanStart);
            }
            finally {model.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });

        [Fact]
        public void Legacy_example_remains_explicit_and_creation_is_blocked_by_open_link()=>PreviewTests.OnSta(()=>
        {
            string root=TestBcl.TempFolder("new-profile-example-").FullName;
            var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),root,_=>new LinkTests.SignalFake(),action=>action()){Confirm=(_,_)=>true};
            try
            {
                model.Profile=model.Profiles.First(p=>p.Profile.Id=="my-cim");var source=model.Profile;
                var sample=Assert.IsType<ProfileEditWorkspace>(model.Editor(true));
                var blank=Assert.IsType<ProfileEditWorkspace>(model.Editor(true,blank:true));
                Assert.Empty(sample.Check());Assert.Equal(new[]{"T1","T2"},sample.Draft.ItemsOf(DraftList.Scenarios).Select(s=>s.Id));
                Assert.NotEqual(sample.DraftPath,blank.DraftPath);Assert.Same(source,model.Profile);
                var plc=model.Links.First(l=>l.Item.Setup.Link.Signals);
                model.Connect(plc);Assert.True(plc.Item.Status.IsOpen);
                Assert.False(model.CanCreateProfile);Assert.Null(model.Editor(true,blank:true));Assert.Null(model.Editor(true));
                Assert.True(plc.Item.Status.IsOpen);
                model.Disconnect(plc);Assert.True(model.CanCreateProfile);
            }
            finally {model.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });

        [Fact]
        public void Creation_is_blocked_by_running_manual_scenario_even_without_active_links()=>PreviewTests.OnSta(()=>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var ui=Dispatcher.CurrentDispatcher;
            string root=TestBcl.TempFolder("new-profile-running-").FullName;
            string path=Path.Combine(root,"manual.json");
            File.WriteAllText(path,@"{""schema"":""nexa-scenario/0.1"",""id"":""manual"",""name"":""manual"",""participants"":[{""id"":""tester"",""name"":""Tester""},{""id"":""eqp"",""name"":""Equipment""}],""modes"":[{""id"":""local"",""name"":""Local"",""target"":[""eqp""],""hide"":[],""caution"":false}],""links"":[],""scenarios"":[{""id"":""manual"",""name"":""Manual"",""steps"":[{""t"":0,""at"":""eqp"",""label"":""Check"",""text"":""Inspect"",""ask"":""Inspect""}]}]}");
            var model=new BenchViewModel(Path.Combine(root,"empty-bundled"),Path.Combine(root,"data"),_=>throw new InvalidOperationException("must not open"),a=>ui.BeginInvoke(a)){Confirm=(_,_)=>true};
            try
            {
                Assert.True(model.Open(path));Assert.Empty(model.Links);Assert.True(model.CanCreateProfile);
                var run=model.StartAsync();RunTests.Wait(()=>model.IsAnswering);
                Assert.True(model.IsRunning);Assert.False(model.CanCreateProfile);Assert.Null(model.Editor(true,blank:true));
                var stop=model.StopAndWaitAsync();RunTests.Wait(()=>stop.IsCompleted&&run.IsCompleted);
                Assert.True(model.CanCreateProfile);
            }
            finally {model.DisposeAsync().AsTask().GetAwaiter().GetResult();}
        });
        [Fact]
        public void Ambiguous_T1_links_navigate_to_missing_selector_without_choosing_a_link()=>PreviewTests.OnSta(()=>
        {
            string root=TestBcl.TempFolder("new-profile-validation-").FullName;
            string bundled=Path.Combine(AppContext.BaseDirectory,"profiles");
            var draft=ProfileDraft.Read(File.ReadAllText(Path.Combine(bundled,"sample-minimal.json")))!;
            ((JsonArray)draft.Root["links"]!).Add(new JsonObject{["id"]="secs",["name"]="HSMS",["client"]="cim",["server"]="eqp",["kind"]="hsms",["address"]="127.0.0.1:5001",["options"]=new JsonArray(new JsonArray("SECS role","host"))});
            var workspace=new ProfileEditWorkspace(null,draft.Written,bundled,Path.Combine(root,"drafts"));
            var error=workspace.Check().First(p=>p.Step==0&&p.Item==0&&p.Field=="link");
            string before=workspace.Draft.Written;
            var editor=new ProfileEditorWindow(workspace);var panel=(FrameworkElement)editor.Content;
            try
            {
                Assert.True(editor.NavigateToProblem(error));EmulatorShellTests.Arrange(panel,1040,760);
                panel.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);
                var field=All<FormFieldWidget>(panel).Single(w=>w.ToolTip?.ToString()=="파일의 항목 이름: link");
                var selector=Assert.IsType<ComboBox>(field.Content);
                Assert.Contains(selector.Items.Cast<object>(),x=>x.ToString()!.Contains("TCP"));
                Assert.Contains(selector.Items.Cast<object>(),x=>x.ToString()!.Contains("HSMS"));
                Assert.Equal(before,workspace.Draft.Written);Assert.Null(workspace.Draft.StepsOf(0)[0]["link"]);
                Assert.False(editor.SaveAllowed);
                selector.SelectedItem=selector.Items.Cast<object>().Single(x=>x.ToString()!.Contains("(cmd)"));
                Assert.Equal("cmd",ProfileDraft.TextOf(workspace.Draft.StepsOf(0)[0],"link"));
                Assert.Null(workspace.Draft.StepsOf(0)[1]["link"]);
                Assert.Contains(workspace.Check(),p=>p.Step==1&&p.Item==0&&p.Field=="link");
                Assert.True(workspace.Draft.Undo());Assert.Equal(before,workspace.Draft.Written);
            }
            finally {editor.Close();}
        });
        private static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T match)yield return match;
                foreach(T below in All<T>(child))yield return below;
            }
        }
    }
}