using System;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class WorkflowBulkTests
    {
        private static WorkflowDraftWorkspace Draft()=>new(null,File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")),Path.Combine(Path.GetTempPath(),"never-bundled"));

        [Fact]
        public void Move_multiple_steps_is_one_validated_undo_and_remaps_timer()
        {
            var ws=Draft();string before=ws.Draft.Written;
            Assert.Null(ws.MoveBatch(1,new[]{2,3},-1,true,out var moved));
            Assert.Equal(new[]{1,2},moved);
            Assert.Equal(0,(int?)ws.Draft.ItemsOf(NexaTestBench.Core.DraftList.Scenarios)[1].Node!["timers"]![0]![1]);
            Assert.True(ws.Draft.Undo());Assert.Equal(before,ws.Draft.Written);
            Assert.True(ws.Draft.Redo());
        }

        [Fact]
        public void Duplicate_closed_selection_and_reject_bad_clip_without_touching_draft()
        {
            var ws=Draft();string before=ws.Draft.Written;
            Assert.Null(ws.CopyBatch(1,new[]{2,3},out var clip));
            Assert.Null(ws.PasteBatch(1,3,clip!,out var inserted));
            Assert.Equal(new[]{4,5},inserted);
            Assert.Equal(6,ws.Draft.StepsOf(1).Count);
            Assert.True(ws.Draft.Undo());Assert.Equal(before,ws.Draft.Written);
            Assert.NotNull(ws.PasteBatch(1,3,"{bad",out _));
            Assert.Equal(before,ws.Draft.Written);
        }

        [Fact]
        public void Timeout_edit_is_atomic_and_invalid_values_are_rejected()
        {
            var ws=Draft();string before=ws.Draft.Written;
            Assert.NotNull(ws.TimeoutBatch(1,new[]{0,1},"invalid"));
            Assert.Equal(before,ws.Draft.Written);
            Assert.Null(ws.CopyBatch(0,new[]{0,1},out var clip));Assert.Null(ws.PasteBatch(0,1,clip!,out _));
            before=ws.Draft.Written;
            Assert.Null(ws.TimeoutBatch(0,new[]{1,3},"10"));
            Assert.All(new[]{1,3},i=>Assert.Equal("10초",(string?)ws.Draft.StepsOf(0)[i]["limit"]));
            Assert.True(ws.Draft.Undo());Assert.Equal(before,ws.Draft.Written);
        }

        [Fact]
        public void Invalid_reference_or_changed_definition_does_not_mutate_draft()
        {
            var ws=Draft();string before=ws.Draft.Written;
            Assert.NotNull(ws.MoveBatch(0,new[]{1},-1,true,out _));
            Assert.Equal(before,ws.Draft.Written);
            Assert.NotNull(ws.CopyBatch(0,new[]{1},out _));
            Assert.Null(ws.CopyBatch(0,new[]{0,1},out var clip));
            ws.Draft.Change(()=>ws.Draft.Root["messages"]!["STAT"]!["title"]="Changed");
            before=ws.Draft.Written;
            Assert.NotNull(ws.PasteBatch(0,1,clip!,out _));
            Assert.Equal(before,ws.Draft.Written);
        }

        [Fact]
        public void Pending_inspector_edit_is_applied_to_its_tab_and_invalid_input_blocks_switch() => PreviewTests.OnSta(()=>{
            var ws=Draft();var editor=new WorkflowEditorWindow(ws,"T2","vendor");
            TextBox Field(string key)=>EmulatorShellTests.Descendants((DependencyObject)editor.Content).OfType<TextBox>()
                .Single(x=>System.Windows.Automation.AutomationProperties.GetName(x)==StepDetail.Fields.Single(f=>f.Key==key).Label);
            editor.SelectSteps(new[]{2});
            var text=Field("text");text.Text="Edited pending";
            editor.SelectScenarioTab(0);
            Assert.Equal("Edited pending",(string?)ws.Draft.StepsOf(1)[2]["text"]);
            Assert.True(ws.Draft.IsChanged);
            Assert.Contains(EmulatorShellTests.Descendants((DependencyObject)editor.Content).OfType<TabItem>(),tab=>tab.Header?.ToString()=="T2 *");
            editor.SelectScenarioTab(1);
            Assert.Equal(new[]{2},editor.SelectedSteps);
            Assert.Equal("Edited pending",Field("text").Text);
            var time=Field("t");string before=time.Text;time.Text="{bad";
            editor.SelectScenarioTab(0);
            Assert.Equal(1,editor.SelectedScenario);Assert.Equal("{bad",Field("t").Text);
            time.Text=before;Assert.True(ws.Draft.Undo());Assert.False(ws.Draft.IsChanged);
            editor.Close();
        });

        [Fact]
        public void Actual_toolbar_move_applies_group_and_refuses_separating_request_reply() => PreviewTests.OnSta(()=>{
            var ws=Draft();var editor=new WorkflowEditorWindow(ws,"T2","vendor");string before=ws.Draft.Written;
            void Up()=>EmulatorShellTests.Descendants((DependencyObject)editor.Content).OfType<Button>()
                .Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="위로 이동").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            try
            {
                editor.SelectSteps(new[]{2,3});
                Up();
                Assert.Equal(new[]{1,2},editor.SelectedSteps);
                Assert.Equal("cim",(string?)ws.Draft.StepsOf(1)[2]["at"]);
                Assert.True(ws.Draft.Undo());Assert.Equal(before,ws.Draft.Written);
                editor.SelectScenarioTab(0);
                editor.SelectSteps(new[]{1});
                Up();
                Assert.Equal(before,ws.Draft.Written);
                Assert.Equal(new[]{1},editor.SelectedSteps);
                Assert.Contains(EmulatorShellTests.Descendants((DependencyObject)editor.Content).OfType<TextBlock>(),
                    text=>text.Text.Contains("시간 기준 단계")||text.Text.Contains("응답 단계"));
            }
            finally{while(ws.Draft.IsChanged&&ws.Draft.CanUndo)ws.Draft.Undo();editor.Close();}
        });

        [Fact]
        public void Wait_successor_pair_is_not_silently_split_by_move_copy_or_paste()
        {
            var ws=Draft();
            ws.Draft.InsertStep(1,2,new JsonObject{["t"]=0.9,["at"]="eqp",["wait"]=true,["label"]="Wait",["text"]="Wait",["limit"]="3초"});
            Assert.Empty(ws.Check());
            string before=ws.Draft.Written;
            Assert.NotNull(ws.MoveBatch(1,new[]{2},-1,true,out _));
            Assert.NotNull(ws.CopyBatch(1,new[]{2},out _));
            Assert.Null(ws.CopyBatch(1,new[]{3},out var solo));
            Assert.NotNull(ws.PasteBatch(1,2,solo!,out _));
            Assert.Equal(before,ws.Draft.Written);
            Assert.Null(ws.CopyBatch(1,new[]{2,3},out var pair));
            Assert.Null(ws.PasteBatch(1,4,pair!,out var inserted));
            Assert.Equal(new[]{5,6},inserted);
            Assert.Equal(0.1,(double)ws.Draft.StepsOf(1)[6]["t"]!-(double)ws.Draft.StepsOf(1)[5]["t"]!,8);
            Assert.True(ws.Draft.Undo());Assert.Equal(before,ws.Draft.Written);
            Assert.Null(ws.MoveBatch(1,new[]{2,3},-1,true,out var moved));
            Assert.Equal(new[]{1,2},moved);
        }

        [Theory]
        [InlineData("1.0")]
        [InlineData("1e0")]
        public void Integral_numeric_since_is_remapped_without_leaving_stale_index(string number)
        {
            var ws=Draft();
            ws.Draft.InsertStep(1,0,new JsonObject{["t"]=0,["at"]="eqp",["label"]="Manual",["text"]="Check",["ask"]="Done?"});
            ws.Patch(1,2,new System.Collections.Generic.Dictionary<string,JsonNode?>{["since"]=JsonNode.Parse(number)});
            Assert.Empty(ws.Check());
            Assert.Null(ws.MoveBatch(1,new[]{0},1,true,out _));
            Assert.Equal(0,(int?)ws.Draft.StepsOf(1)[2]["since"]);
        }

        [Fact]
        public void Scenario_tabs_keep_multi_selection_and_dirty_draft() => PreviewTests.OnSta(()=>{
            var ws=Draft();var editor=new WorkflowEditorWindow(ws,"T2","vendor");
            editor.SelectSteps(new[]{2,3});
            Assert.Equal(new[]{2,3},editor.SelectedSteps);
            editor.SelectScenarioTab(0);
            Assert.Equal(0,editor.SelectedScenario);
            editor.SelectScenarioTab(1);
            Assert.Equal(new[]{2,3},editor.SelectedSteps);
            Assert.False(ws.Draft.IsChanged);
            editor.Close();
        });
    }
}
