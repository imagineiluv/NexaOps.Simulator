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
            Assert.Null(ws.TimeoutBatch(1,new[]{0,1},"10"));
            Assert.All(ws.Draft.StepsOf(1).Take(2),s=>Assert.Equal("10",(string?)s["limit"]));
            Assert.True(ws.Draft.Undo());Assert.Equal(before,ws.Draft.Written);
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
