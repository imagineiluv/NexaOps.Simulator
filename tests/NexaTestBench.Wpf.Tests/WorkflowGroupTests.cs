using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
    public sealed class WorkflowGroupTests
    {
        internal const string Grouped=@"{
  ""schema"":""nexa-scenario/0.1"",""id"":""grouped-demo"",""name"":""Group demo"",
  ""participants"":[{""id"":""tester"",""name"":""Tester""},{""id"":""eqp"",""name"":""Equipment""}],
  ""modes"":[{""id"":""one"",""name"":""One"",""target"":[""eqp""],""hide"":[],""caution"":false},{""id"":""two"",""name"":""Two"",""target"":[""eqp""],""hide"":[],""caution"":false}],
  ""links"":[{""id"":""cmd"",""name"":""Command"",""client"":""tester"",""server"":""eqp"",""kind"":""tcp"",""address"":""127.0.0.1:57001""}],
  ""messages"":{""STAT"":{""kind"":""frame"",""title"":""Status"",""fields"":[""value""]}},
  ""scenarios"":[
    {""id"":""A1"",""name"":""Manual A1"",""group"":""Alpha"",""steps"":[{""t"":0,""at"":""eqp"",""label"":""Check"",""text"":""Check"",""ask"":""OK?""}]},
    {""id"":""A2"",""name"":""Do not send"",""group"":""Alpha"",""fresh"":true,""steps"":[
       {""t"":0,""from"":""tester"",""to"":""eqp"",""msg"":""STAT"",""frame"":{""dir"":""REQ"",""result"":0,""body"":""X""},""text"":""Send""},
       {""t"":1,""at"":""eqp"",""label"":""Check"",""text"":""Check"",""ask"":""OK?""}]},
    {""id"":""A3"",""name"":""Manual A3"",""group"":""Alpha"",""steps"":[{""t"":0,""at"":""eqp"",""label"":""Check"",""text"":""Check"",""ask"":""OK?""}]},
    {""id"":""B1"",""name"":""Manual B1"",""group"":""Beta"",""steps"":[{""t"":0,""at"":""eqp"",""label"":""Check"",""text"":""Check"",""ask"":""OK?""}]},
    {""id"":""U1"",""name"":""Ungrouped"",""steps"":[{""t"":0,""at"":""eqp"",""label"":""Check"",""text"":""Check"",""ask"":""OK?""}]}
  ]
}";

        [Fact]
        public void Filter_includes_named_and_ungrouped_without_running_and_scope_change_resets_skips()=>PreviewTests.OnSta(()=>
        {
            using var f=new Fixture();var model=f.Model;
            Assert.Equal(5,model.Scenarios.Count);Assert.Equal(5,model.VisibleScenarios.Count);
            model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Beta");
            Assert.Equal(new[]{"B1"},model.VisibleScenarios.Select(s=>s.Id));Assert.Equal("B1",model.Scenario!.Id);
            model.GroupFilter=model.GroupOptions.Single(g=>g.Kind==ScenarioGroupKind.Ungrouped);
            Assert.Equal(new[]{"U1"},model.VisibleScenarios.Select(s=>s.Id));
            Assert.True(model.SetScenarioSkipped("U1",true));Assert.True(model.IsScenarioSkipped("U1"));
            model.Mode=model.Modes.Single(m=>m.Id=="two");
            Assert.False(model.IsScenarioSkipped("U1"));Assert.Equal(ScenarioGroupKind.All,model.GroupFilter.Kind);
            Assert.Equal(5,model.VisibleScenarios.Count);Assert.Equal(0,f.Opened);Assert.Null(model.Record);
        });

        [Fact]
        public void Chosen_group_batch_never_contacts_link_for_skipped_scenario_and_records_only_actual_runs()=>PreviewTests.OnSta(()=>
        {
            using var f=new Fixture();var model=f.Model;
            model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Alpha");
            Assert.True(model.SetScenarioSkipped("A2",true));
            model.Confirm=(_,_)=>true;
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsAnswering)&&model.IsAnswering)model.Answer(StepResult.Pass);};
            model.RunGroupAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            Assert.Equal(0,f.Opened);
            var batch=Assert.IsType<ScenarioBatchSummary>(model.LastBatch);
            Assert.Equal(new[]{"A1","A2","A3"},batch.RequestedIds);
            Assert.Equal(new[]{"A2"},batch.SkippedIds);
            Assert.Equal(new[]{"A1","A3"},batch.AttemptedIds);
            Assert.Equal(new[]{"A1","A3"},batch.PassedIds);
            Assert.Empty(batch.NotAttemptedIds);
            Assert.Equal(new[]{"A1","A3"},model.Sessions.SelectMany(s=>s.Runs).Select(run=>run.Plan.Scenario.Id));
            Assert.DoesNotContain(model.Sessions.SelectMany(s=>s.Runs),run=>run.Plan.Scenario.Id is "A2" or "B1" or "U1");
        });

        [Fact]
        public void Batch_stops_after_unchecked_and_reports_unattempted_separately()=>PreviewTests.OnSta(()=>
        {
            using var f=new Fixture();var model=f.Model;model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Alpha");
            model.SetScenarioSkipped("A2",true);model.Confirm=(_,_)=>true;
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsAnswering)&&model.IsAnswering)model.Answer(StepResult.Unchecked);};
            model.RunGroupAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            var result=model.LastBatch!;
            Assert.Equal(new[]{"A1"},result.AttemptedIds);Assert.Empty(result.PassedIds);
            Assert.Equal(new[]{"A2"},result.SkippedIds);Assert.Equal(new[]{"A3"},result.NotAttemptedIds);
            Assert.Equal(RunVerdict.Unchecked,model.Record!.Verdict);Assert.Equal(0,f.Opened);
            Assert.Equal("판정 확인 필요에서 중단",result.Status);
        });

        [Fact]
        public void Group_draft_assignment_rename_and_undo_preserve_ids_and_unknown_extensions()
        {
            var workspace=new WorkflowDraftWorkspace(null,Grouped,Path.Combine(Path.GetTempPath(),"no-bundle"));
            workspace.Draft.Change(()=>((JsonObject)workspace.Draft.ItemsOf(DraftList.Scenarios)[0].Node!)["future"]=new JsonObject{["keep"]=123});
            var ids=workspace.Draft.ItemsOf(DraftList.Scenarios).Select(item=>item.Id).ToArray();
            workspace.AssignGroup(4,"Alpha");
            Assert.Equal(4,workspace.RenameGroup("Alpha","Renamed"));
            Assert.Equal(ids,workspace.Draft.ItemsOf(DraftList.Scenarios).Select(item=>item.Id));
            Assert.Equal(123,(int?)workspace.Draft.ItemsOf(DraftList.Scenarios)[0].Node!["future"]!["keep"]);
            Assert.Equal("Renamed",ProfileDraft.TextOf(workspace.Draft.ItemsOf(DraftList.Scenarios)[4].Node,"group"));
            Assert.True(workspace.Draft.Undo());Assert.Equal("Alpha",ProfileDraft.TextOf(workspace.Draft.ItemsOf(DraftList.Scenarios)[4].Node,"group"));
            workspace.AssignGroup(4,null);Assert.Null(workspace.Draft.ItemsOf(DraftList.Scenarios)[4].Node!["group"]);
            var folder=Directory.CreateTempSubdirectory("grouped-draft-").FullName;
            try
            {
                var path=Path.Combine(folder,"grouped.json");Assert.NotNull(workspace.Save(path));Assert.False(File.Exists(path));
                // Unknown extensions are retained but the current profile schema rejects them at save time.
                workspace.Draft.Change(()=>((JsonObject)workspace.Draft.ItemsOf(DraftList.Scenarios)[0].Node!).Remove("future"));
                var validation=ProfileFile.Read(workspace.Draft.Written);Assert.True(validation.Profile is not null,string.Join("\n",validation.Problems));
                Assert.Null(workspace.Save(path));
                Assert.Null(ProfileFile.Open(path).Profile!.Scenarios[4].Group);
                Assert.Equal("Alpha",ProfileFile.Open(path).Profile!.Scenarios[0].Group);
            }
            finally{Directory.Delete(folder,true);}
        }

        [Fact]
        public void All_excluded_group_is_not_run_and_remaining_batch_uses_only_visible_suffix()=>PreviewTests.OnSta(()=>
        {
            using var f=new Fixture();var model=f.Model;model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Alpha");
            foreach(var scenario in model.VisibleScenarios)model.SetScenarioSkipped(scenario.Id,true);
            model.Confirm=(_,_)=>throw new InvalidOperationException("all excluded must not run");
            model.RunGroupAsync().GetAwaiter().GetResult();
            Assert.Equal(new[]{"A1","A2","A3"},model.LastBatch!.NotRunIds);Assert.Contains("미실행",model.LastBatch.Status);
            Assert.Empty(model.LastBatch.AttemptedIds);Assert.Empty(model.Sessions.SelectMany(s=>s.Runs));Assert.Equal(0,f.Opened);
            model.ClearScenarioSkips();model.Scenario=model.VisibleScenarios[1];model.SetScenarioSkipped("A2",true);
            model.Confirm=(_,_)=>true;
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsAnswering)&&model.IsAnswering)model.Answer(StepResult.Pass);};
            model.RunRemainingAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            Assert.Equal(new[]{"A2","A3"},model.LastBatch!.RequestedIds);Assert.Equal(new[]{"A2"},model.LastBatch.SkippedIds);
            Assert.Equal(new[]{"A3"},model.LastBatch.PassedIds);Assert.Equal(0,f.Opened);
        });

        [Fact]
        public void Context_drift_even_when_selection_returns_to_original_invalidates_approval()=>PreviewTests.OnSta(()=>
        {
            using var f=new Fixture();var model=f.Model;model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Alpha");
            model.SetScenarioSkipped("A2",true);
            model.Confirm=(_,_)=>
            {
                var original=model.Scenario;model.Scenario=model.VisibleScenarios[2];model.Scenario=original;
                return true;
            };
            model.RunGroupAsync().GetAwaiter().GetResult();Assert.Null(model.LastBatch);Assert.Null(model.Record);Assert.Equal(0,f.Opened);
        });

        [Fact]
        public void Fresh_case_has_individual_reset_warning_and_cancellation_stops_batch_before_opening_link()=>PreviewTests.OnSta(()=>
        {
            using var f=new Fixture();var model=f.Model;model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Alpha");
            int confirms=0;
            model.Confirm=(title,text)=>
            {
                confirms++;
                if(confirms==1)return true;
                Assert.Contains("A2",text);Assert.Contains("클라이언트",text);Assert.Contains("초기화하지 않습니다",text);
                return false;
            };
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsAnswering)&&model.IsAnswering)model.Answer(StepResult.Pass);};
            model.RunGroupAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            Assert.Equal(2,confirms);Assert.Equal(new[]{"A1"},model.LastBatch!.AttemptedIds);
            Assert.Equal(new[]{"A2","A3"},model.LastBatch.NotRunIds);Assert.Equal("A2",model.LastBatch.StoppedAtId);
            Assert.Equal(0,f.Opened);
        });

        [Fact]
        public void Native_group_dropdown_and_row_checkbox_update_batch_exclusion_without_running()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var window=new MainWindow(model);window.SelectScenario();
            var panel=(FrameworkElement)window.Content;
            panel.Measure(new Size(1350,820));panel.Arrange(new Rect(0,0,1350,820));panel.UpdateLayout();
            var filter=Visuals(panel).OfType<ComboBox>().Single(box=>AutomationProperties.GetName(box)=="워크플로우 그룹 필터");
            filter.SelectedItem=filter.Items.Cast<ScenarioGroupChoice>().Single(g=>g.Name=="Alpha");
            panel.UpdateLayout();Assert.Equal("Alpha",model.GroupFilter.Name);Assert.Equal(3,model.VisibleScenarios.Count);
            var list=Visuals(panel).OfType<ListBox>().Single(box=>box.Items.Count==3&&box.Items[0] is Scenario);
            list.ScrollIntoView(list.Items[1]);list.UpdateLayout();
            var container=(ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(1)!;
            var check=Visuals(container).OfType<SkipToggle>().Single();
            Assert.Equal("A2",check.Tag);Assert.EndsWith(" SKIP",AutomationProperties.GetName(check));
            Assert.Contains(Visuals(check).OfType<TextBlock>(),text=>text.Text=="SKIP");
            var name=Visuals(container).OfType<TextBlock>().First(text=>text.Text==((Scenario)list.Items[1]).Name);Assert.Empty(name.TextDecorations);
            check.SetCurrentValue(SkipToggle.IsCheckedProperty,true);
            check.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            Assert.True(model.IsScenarioSkipped("A2"));Assert.Equal(0,fixture.Opened);Assert.Null(model.Record);
            // 건너뛰는 시나리오는 이름에도 줄이 그어져, 단추를 보지 않아도 갈린다.
            panel.UpdateLayout();Assert.Equal(TextDecorations.Strikethrough,name.TextDecorations);
            foreach(bool dark in new[]{false,true})
            {
                BenchTheme.Apply(window,dark);panel.UpdateLayout();
                var label=Visuals(check).OfType<TextBlock>().Single();var badge=Visuals(check).OfType<Border>().First();
                Assert.True(ChartColorTests.Contrast(((SolidColorBrush)label.Foreground).Color,((SolidColorBrush)badge.Background).Color)>=4.5,$"{(dark?"어두운":"밝은")} 화면의 SKIP 배지");
                Capture(panel,$"workflow-skip-{(dark?"dark":"light")}");
            }
            Assert.Equal("SKIP 1개 (이 그룹 1개)",model.SkipSummary);
            window.Close();
        });
        internal static void Capture(FrameworkElement panel,string name)
        {
            var folder=Environment.GetEnvironmentVariable("NEXA_TESTBENCH_GROUP_CAPTURE_DIR");
            if(string.IsNullOrWhiteSpace(folder))return;
            Directory.CreateDirectory(folder);
            var bitmap=new RenderTargetBitmap((int)panel.ActualWidth*2,(int)panel.ActualHeight*2,192,192,PixelFormats.Pbgra32);bitmap.Render(panel);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var output=File.Create(Path.Combine(folder,name+".png"));encoder.Save(output);Assert.True(output.Length>1000);
        }
        internal static IEnumerable<DependencyObject> Visuals(DependencyObject source)
        {
            yield return source;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(source);i++)
                foreach(var child in Visuals(VisualTreeHelper.GetChild(source,i)))yield return child;
        }
        internal sealed class Fixture:IDisposable
        {
            public string Folder{get;}=Directory.CreateTempSubdirectory("grouped-workflow-").FullName;
            public int Opened{get;private set;}
            public BenchViewModel Model {get;}
            public Fixture()
            {
                string profiles=Path.Combine(Folder,"profiles");Directory.CreateDirectory(profiles);
                string file=Path.Combine(profiles,"grouped.json");File.WriteAllText(file,Grouped);
                var read=ProfileFile.Open(file);Assert.True(read.Profile is not null,string.Join("\n",read.Problems));
                Model=new BenchViewModel(profiles,Path.Combine(Folder,"data"),_=>{Opened++;throw new InvalidOperationException("skipped link must not open");},a=>a());
                Assert.True(Model.Open(file));
            }
            public void Dispose(){SynchronizationContext.SetSynchronizationContext(null);Model.DisposeAsync().AsTask().GetAwaiter().GetResult();Directory.Delete(Folder,true);}
        }
    }
}
