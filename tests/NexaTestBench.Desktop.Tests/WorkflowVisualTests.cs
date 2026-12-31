using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class WorkflowVisualTests
    {
        private static string Sample => File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json"));
        [Fact]
        public void Move_keeps_time_slots_remaps_references_and_undo_redo_preserve_content()
        {
            var workspace=new WorkflowDraftWorkspace(null,Sample,Path.Combine(Path.GetTempPath(),"never-bundled"));
            var original=workspace.Draft.Written;
            Assert.Equal(2,workspace.Move(1,3,-1,true));
            var steps=workspace.Draft.StepsOf(1);
            Assert.Equal("cim",(string?)steps[2]["at"]);
            Assert.Equal(1d,(double?)steps[2]["t"]);
            Assert.Equal("eqp",(string?)steps[3]["at"]);
            Assert.Equal(2d,(double?)steps[3]["t"]);
            Assert.True(workspace.Draft.Undo());Assert.Equal(original,workspace.Draft.Written);
            Assert.True(workspace.Draft.Redo());Assert.Equal("cim",(string?)workspace.Draft.StepsOf(1)[2]["at"]);
            workspace.Patch(1,2,new Dictionary<string,JsonNode?> {["label"]=JsonValue.Create("edited")});
            Assert.Equal("edited",(string?)workspace.Draft.StepsOf(1)[2]["label"]);
            Assert.True((bool?)workspace.Draft.StepsOf(1)[2]["off"]);
        }

        [Fact]
        public void Save_as_is_atomic_and_stale_source_never_overwrites()
        {
            var dir=Path.Combine(Path.GetTempPath(),"workflow-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(dir);
            try
            {
                var source=Path.Combine(dir,"original.json");File.WriteAllText(source,Sample);
                var workspace=new WorkflowDraftWorkspace(source,Sample,Path.Combine(dir,"bundled"));
                workspace.Patch(0,0,new Dictionary<string,JsonNode?>{["note"]=JsonValue.Create("edited")});
                File.AppendAllText(source," ");
                Assert.NotNull(workspace.Save(source));
                Assert.Equal(Sample+" ",File.ReadAllText(source));
                var output=Path.Combine(dir,"copy.json");
                Assert.Null(workspace.Save(output));
                Assert.Equal("edited",ProfileFile.Open(output).Profile!.Scenarios[0].Steps[0].Note);
                workspace.Patch(0,0,new Dictionary<string,JsonNode?>{["note"]=JsonValue.Create("again")});
                Assert.Null(workspace.Save(output));
                Assert.Equal("edited",ProfileFile.Open(output+".bak").Profile!.Scenarios[0].Steps[0].Note);
                Assert.Equal("again",ProfileFile.Open(output).Profile!.Scenarios[0].Steps[0].Note);
                workspace.Patch(0,0,new Dictionary<string,JsonNode?>{["t"]=JsonValue.Create(-1)});
                Assert.NotNull(workspace.Save(Path.Combine(dir,"bad.json")));
                Assert.False(File.Exists(Path.Combine(dir,"bad.json")));
            }
            finally{Directory.Delete(dir,true);}
        }

        [Fact]
        public void Native_editor_displays_real_scenario_cards_and_no_hardware_connection() => PreviewTests.OnSta(()=>
        {
            var workspace=new WorkflowDraftWorkspace(null,Sample,Path.Combine(Path.GetTempPath(),"never-bundled"));
            var editor=new WorkflowEditorWindow(workspace,"T2","vendor");
            Assert.Equal(4,editor.CardCount);
            Assert.Equal(1,editor.SelectedScenario);
            Assert.Equal("PLC",workspace.Cards(1,"vendor")[0].Protocol);
                    Assert.False(workspace.Draft.IsChanged);
            var buttons=Descendants((DependencyObject)editor.Content).OfType<Button>().ToArray();
            buttons.Single(b=>Equals(b.Content,"단계 추가")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(5,editor.CardCount);
            // 그림만 있는 단추에는 이름과 풍선 도움말이 있어야 하고, 단축키는 도움말에 남는다.
            var icons=buttons.OfType<ButtonWidget>().Where(b=>b.Icon is not null&&b.Content is null).ToArray();
            Assert.All(icons,b=>Assert.False(string.IsNullOrEmpty(System.Windows.Automation.AutomationProperties.GetName(b))||b.ToolTip is not string));
            Assert.Equal("위로 이동 (Ctrl+↑)",icons.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="위로 이동").ToolTip);
            Assert.DoesNotContain(buttons,b=>b is not ButtonWidget);
            // 종류 목록은 한국어로 보이고, 고른 종류의 단계가 그대로 들어간다.
            var kinds=Descendants((DependencyObject)editor.Content).OfType<ComboBox>().Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="추가할 단계 종류");
            Assert.Equal(new string?[]{"사람 확인","메시지","PLC 신호","PLC 데이터","대기"},kinds.Items.Cast<object>().Select(kind=>kind.ToString()));
            buttons.Single(b=>System.Windows.Automation.AutomationProperties.GetName(b)=="실행 취소").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(4,editor.CardCount);Assert.False(workspace.Draft.IsChanged);
            var capture=Environment.GetEnvironmentVariable("NEXA_TESTBENCH_WPF_CAPTURE_DIR");
            if(!string.IsNullOrWhiteSpace(capture))
            {
                Directory.CreateDirectory(capture);
                var panel=(FrameworkElement)editor.Content;
                panel.Measure(new Size(1120,740));panel.Arrange(new Rect(0,0,1120,740));panel.UpdateLayout();
                foreach(double dpi in new[]{96d,144d})
                {
                    var bitmap=new RenderTargetBitmap((int)(1120*dpi/96),(int)(740*dpi/96),dpi,dpi,PixelFormats.Pbgra32);
                    bitmap.Render(panel);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream=File.Create(Path.Combine(capture,$"workflow-{dpi:0}dpi.png"));encoder.Save(stream);
                    Assert.True(stream.Length>1000);
                }
            }
            editor.Close();
        });

        [Fact]
        public void Step_reorder_updates_timer_and_since_and_keeps_unknown_extension_data()
        {
            var workspace=new WorkflowDraftWorkspace(null,Sample,Path.Combine(Path.GetTempPath(),"never-bundled"));
            workspace.Patch(1,1,new Dictionary<string,JsonNode?>{["since"]=JsonValue.Create(0),["futureExtension"]=new JsonObject{["value"]="keep"}});
            string before=workspace.Draft.Written;
            Assert.Equal(2,workspace.Move(1,1,1,true));
            var scenario=(JsonObject)workspace.Draft.ItemsOf(DraftList.Scenarios)[1].Node!;
            Assert.Equal(2,(int?)scenario["timers"]![0]![2]);
            var step=workspace.Draft.StepsOf(1)[2];
            Assert.Equal(0,(int?)step["since"]);
            Assert.Equal("keep",(string?)step["futureExtension"]!["value"]);
            Assert.Equal(1d,(double?)step["t"]);
            Assert.True(workspace.Draft.Undo());Assert.Equal(before,workspace.Draft.Written);
            Assert.True(workspace.Draft.Redo());
            workspace.Patch(1,2,new Dictionary<string,JsonNode?>{["note"]=JsonValue.Create("updated")});
            Assert.Equal("keep",(string?)workspace.Draft.StepsOf(1)[2]["futureExtension"]!["value"]);
        }

        [Fact]
        public void Adding_and_removing_a_new_manual_node_is_a_reversible_draft_edit()
        {
            var workspace=new WorkflowDraftWorkspace(null,Sample,Path.Combine(Path.GetTempPath(),"never-bundled"));
            int original=workspace.Draft.StepsOf(0).Count;
            int index=workspace.Add(0,0,"Manual");
            Assert.Equal(1,index);Assert.Equal(original+1,workspace.Draft.StepsOf(0).Count);
            workspace.Patch(0,index,new Dictionary<string,JsonNode?>{["label"]=JsonValue.Create("Operator"),["text"]=JsonValue.Create("Check"),["ask"]=JsonValue.Create("Done?")});
            workspace.Remove(0,index);
            Assert.Equal(original,workspace.Draft.StepsOf(0).Count);
            Assert.True(workspace.Draft.Undo());Assert.Equal(original+1,workspace.Draft.StepsOf(0).Count);
        }
        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach(var item in LogicalTreeHelper.GetChildren(root))
                if(item is DependencyObject child)
                    foreach(var descendant in Descendants(child))yield return descendant;
        }}
}
