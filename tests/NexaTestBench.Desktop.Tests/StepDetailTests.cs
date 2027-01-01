using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NexaTestBench.Core;
using NexaTestBench.Desktop;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>워크플로우 편집기의 단계 상세는 그 종류의 단계에 쓰는 칸만 먼저 보인다.</summary>
    public sealed class StepDetailTests
    {
        private const string Document=@"{""schema"":""nexa-scenario/0.1"",""id"":""detail"",""name"":""Detail"",
""participants"":[{""id"":""client"",""name"":""client""},{""id"":""plc"",""name"":""PLC""}],
""modes"":[{""id"":""local"",""name"":""Local"",""target"":[""client""],""hide"":[],""caution"":false}],
""links"":[{""id"":""plc"",""name"":""PLC"",""client"":""client"",""server"":""plc"",""kind"":""mc3e"",""kindName"":""MC 3E"",""signals"":true,""address"":{""all"":""127.0.0.1:15000""}}],
""signals"":{""Ready"":""M100""},
""scenarios"":[{""id"":""test"",""name"":""Test"",""steps"":[
{""t"":0,""at"":""client"",""label"":""Observe"",""text"":""Observe result"",""ask"":""Did it match?""},
{""t"":1,""from"":""client"",""to"":""plc"",""sig"":""Ready"",""on"":true,""text"":""Turn on""},
{""t"":2,""from"":""client"",""to"":""plc"",""sig"":""Ready"",""on"":false,""text"":""Turn off"",""ask"":""Kept question"",""since"":0,""limit"":""3초""}
]}]}";
        private static WorkflowEditorWindow Open(out WorkflowDraftWorkspace workspace)
        {
            workspace=new WorkflowDraftWorkspace(null,Document,Path.Combine(Path.GetTempPath(),"never-bundled"));
            return new WorkflowEditorWindow(workspace,"test","local");
        }
        private static IEnumerable<DependencyObject> All(WorkflowEditorWindow editor)=>EmulatorShellTests.Descendants((DependencyObject)editor.Content);
        private static void Select(WorkflowEditorWindow editor,int index)=>All(editor).OfType<ListBox>().Single(box=>AutomationProperties.GetName(box)=="워크플로우 단계").SelectedIndex=index;
        private static Control Field(WorkflowEditorWindow editor,string label)=>All(editor).OfType<Control>().Single(one=>one is TextBox or ComboBox or SkipToggle&&AutomationProperties.GetName(one)==label);
        private static void Click(WorkflowEditorWindow editor,string name)=>All(editor).OfType<Button>().Single(one=>AutomationProperties.GetName(one)==name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        /// <summary>칸이 든 접는 상자의 제목. 접히지 않은 칸이면 null.</summary>
        private static string? FoldOf(DependencyObject? one)
        {
            for(;one is not null;one=LogicalTreeHelper.GetParent(one))if(one is Expander fold)return (string)fold.Header;
            return null;
        }

        [Fact]
        public void Each_kind_shows_its_own_fields_first_and_folds_the_others()=>PreviewTests.OnSta(()=>
        {
            var editor=Open(out _);
            Assert.Null(FoldOf(Field(editor,"수동 확인 질문")));Assert.Null(FoldOf(Field(editor,"정보 단계 SKIP")));
            Assert.StartsWith("다른 종류",FoldOf(Field(editor,"PLC 신호 ID")));Assert.StartsWith("다른 종류",FoldOf(Field(editor,"메시지 ID (SECS / 기타)")));

            Select(editor,1);
            foreach (string key in new[]{"PLC 신호 ID","보내는 참여자","받는 참여자","메시지 ID (SECS / 기타)","연결 ID"})
                Assert.False(Assert.IsType<ComboBox>(Field(editor,key)).IsEditable);
            Assert.False(Field(editor,"연결 ID").IsEnabled);
            Assert.IsType<ComboBox>(Field(editor,"판정 방법 (JSON)"));
            Assert.Equal("Ready · M100",((ComboBox)Field(editor,"PLC 신호 ID")).SelectedItem.ToString());
            foreach(string label in new[]{"PLC 신호 ID","PLC 값","보내는 참여자","받는 참여자","설명"})Assert.Null(FoldOf(Field(editor,label)));
            Assert.StartsWith("고급",FoldOf(Field(editor,"수동 확인 질문")));
            foreach(string label in new[]{"메시지 ID (SECS / 기타)","표시명","정보 단계 SKIP","참여자(로컬 확인)"})Assert.StartsWith("다른 종류",FoldOf(Field(editor,label)));
            // 이 종류에 안 쓰는 칸이라도 적힌 값은 접어 숨기지 않는다.
            Select(editor,2);Assert.Null(FoldOf(Field(editor,"수동 확인 질문")));
            editor.Close();
        });

        [Fact]
        public void Every_field_of_a_step_has_one_place_so_no_value_is_out_of_reach()
        {
            Assert.Equal(StepDetail.Fields.Length,StepDetail.Fields.Select(field=>field.Key).Distinct().Count());
            Assert.Equal(StepDetail.Fields.Length,StepDetail.Fields.Select(field=>field.Label).Distinct().Count());
            // 프로필의 단계가 받는 이름 전부. 하나라도 빠지면 그 값은 원본 JSON에서만 보인다.
            string[] known=new[]{"t","from","to","at","modes","both","reply","link","msg","sig","on","plcItem","plcValue","label","note","text","expect","ask","do","check","limit","since","wait","off","tone","src","srcNote","frame","items","json","see","early","skip"};
            Assert.Equal(known.Order(StringComparer.Ordinal),StepDetail.Fields.Select(field=>field.Key).Order(StringComparer.Ordinal));
        }

        [Fact]
        public void Typed_plc_step_template_needs_an_explicit_value_and_has_its_own_fields()=>PreviewTests.OnSta(()=>
        {
            var workspace=new WorkflowDraftWorkspace(null,Document,Path.Combine(Path.GetTempPath(),"never-bundled"));
            workspace.Draft.Change(()=>workspace.Draft.Root["plcItems"]=System.Text.Json.Nodes.JsonNode.Parse("{\"Lot\":{\"address\":\"D2001\",\"representation\":\"A\",\"points\":10}}"));
            int index=workspace.Add(0,2,"PLCData");
            var step=workspace.Draft.StepsOf(0)[index];
            Assert.Equal("Lot",ProfileDraft.TextOf(step,"plcItem"));
            Assert.Null(step["plcValue"]);
            Assert.Equal("5초",ProfileDraft.TextOf(step,"limit"));
            Assert.Null(step["sig"]);Assert.Null(step["on"]);
            Assert.Equal("PLC",workspace.Cards(0,"local")[index].Protocol);
            var editor=new WorkflowEditorWindow(workspace,"test","local");
            Select(editor,index);
            Assert.Null(FoldOf(Field(editor,"PLC 데이터 ID")));
            var value=(TextBox)Field(editor,"PLC 데이터 값");
            Assert.Equal("",value.Text);
            All(editor).OfType<CheckBox>().Single(box=>AutomationProperties.GetName(box)=="PLC 빈 문자열 지정").IsChecked=true;
            Click(editor,"편집 내용 적용");
            Assert.Equal("",workspace.Draft.StepsOf(0)[index]["plcValue"]!.GetValue<string>());
            while(workspace.Draft.CanUndo)Click(editor,"실행 취소");
            editor.Close();
        });

        [Fact]
        public void Looking_at_a_step_changes_nothing_and_a_choice_writes_the_value_of_the_profile()=>PreviewTests.OnSta(()=>
        {
            var editor=Open(out var workspace);string before=workspace.Draft.Written;
            for(int index=0;index<3;index++){Select(editor,index);Click(editor,"편집 내용 적용");}
            Assert.Equal(before,workspace.Draft.Written);

            Select(editor,2);
            var since=(ComboBox)Field(editor,"시간 기준 단계");
            Assert.Equal(new string?[]{"바로 앞 단계","1번 · Observe","2번 · Ready"},since.Items.Cast<object>().Select(item=>item.ToString()));Assert.Equal("1번 · Observe",since.SelectedItem.ToString());
            since.SelectedIndex=2;
            var value=(ComboBox)Field(editor,"PLC 값");Assert.Equal("OFF",value.SelectedItem.ToString());value.SelectedItem=value.Items.Cast<object>().Single(item=>item.ToString()=="ON");
            Click(editor,"편집 내용 적용");
            var step=workspace.Draft.StepsOf(0)[2];
            Assert.Equal("1",step["since"]!.ToJsonString());Assert.Equal("true",step["on"]!.ToJsonString());Assert.Equal("Kept question",ProfileDraft.TextOf(step,"ask"));
            Click(editor,"실행 취소");Assert.Equal(before,workspace.Draft.Written);editor.Close();
        });

        [Fact]
        public void Skip_always_says_it_is_not_a_pass_and_shows_its_rule_when_turned_on()=>PreviewTests.OnSta(()=>
        {
            var editor=Open(out _);
            string Shown()=>All(editor).OfType<TextBlock>().Select(text=>text.Text).Single(text=>text.StartsWith("SKIP은 통과가 아닙니다. 실행하면 '확인 못 함'으로 남습니다.",StringComparison.Ordinal));
            Assert.DoesNotContain("check:none",Shown());
            ((SkipToggle)Field(editor,"정보 단계 SKIP")).IsChecked=true;
            Assert.Contains("check:none",Shown());Assert.Contains("쓸 수 없습니다",Shown());
            ((SkipToggle)Field(editor,"정보 단계 SKIP")).IsChecked=false;Click(editor,"편집 내용 적용");editor.Close();
        });
    }
}
