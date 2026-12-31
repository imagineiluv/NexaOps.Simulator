using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>프로필 편집의 칸. 이름은 한국어로 보이고, 값은 고르거나 켜고 끈다.</summary>
    public sealed class ProfileFieldTests
    {
        [Fact]
        public void Every_field_of_every_page_has_a_korean_label()
        {
            var pages=((DraftList[])Enum.GetValues(typeof(DraftList))).Select(list=>((DraftList?)list,false)).Append((null,false)).Append((DraftList.Scenarios,true));
            foreach(var (list,step) in pages)
                foreach(var field in ProfileDraft.FieldsOf(list,step).Where(field=>field.Name is not ("id" or "schema")))
                    Assert.True(EditorText.LabelOf(list,step,field.Name).Any(letter=>letter is >='가' and <='힣'),$"{list}/{step}: {field.Name}");
            Assert.Equal("unknown",EditorText.LabelOf(null,false,"unknown"));
        }

        [Fact]
        public void A_step_is_edited_with_lists_and_check_boxes()=>With((window,draft,root)=>
        {
            Show(root,"시나리오 단계");
            var step=draft.StepsOf(0)[0];
            var labels=Fields(root).Select(field=>field.Label).ToArray();
            Assert.Contains("시각(초)",labels);Assert.Contains("설명",labels);
            Assert.DoesNotContain(labels,label=>label is "t" or "from" or "text" or "both");

            // 참여자는 이름으로 고르고 파일에는 id를 적는다.
            var from=Assert.IsType<ComboBox>(Field(root,"보내는 쪽").Content);
            string other=draft.ItemsOf(DraftList.Participants).First(item=>item.Id!=ProfileDraft.TextOf(step,"from")).Id;
            from.SelectedItem=from.Items.Cast<object>().First(item=>item.ToString()==ProfileDraft.TextOf(draft.ItemsOf(DraftList.Participants).First(one=>one.Id==other).Node,"name"));
            Assert.Equal(other,ProfileDraft.TextOf(step,"from"));

            // 더할 항목도 이름으로 고른다. 확인란을 끄면 항목이 없어진다.
            Pick(root,"앞 단계보다 먼저 와도 정상");Layout(root);
            Assert.True(ProfileDraft.FlagOf(step,"early"));
            var early=Assert.IsType<CheckBox>(Field(root,"앞 단계보다 먼저 와도 정상").Content);Assert.True(early.IsChecked);
            early.IsChecked=false;early.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.False(step.ContainsKey("early"));
        });

        [Fact]
        public void A_number_field_refuses_letters_and_a_cleared_optional_field_goes_away()=>With((window,draft,root)=>
        {
            Show(root,"시나리오 단계");
            var step=draft.StepsOf(0)[0];var field=Field(root,"시각(초)");var input=Assert.IsType<TextBox>(field.Content);
            string before=step["t"]!.ToJsonString();
            input.Text="십";Assert.Equal("숫자만 입력 가능",field.ErrorText);Assert.Equal(before,step["t"]!.ToJsonString());Assert.False(Button(root,"저장").IsEnabled);
            input.Text="0.25";Assert.False(field.HasError);Assert.Equal("0.25",step["t"]!.ToJsonString());

            // 꼭 적어야 하는 칸을 비우면 그 칸 아래에 말하고, 저장하지 않는다.
            var text=Field(root,"설명");var words=Assert.IsType<TextBox>(text.Content);string kept=words.Text;
            words.Text="";Assert.Equal("설명을 적으세요.",text.ErrorText);Assert.False(Button(root,"저장").IsEnabled);
            words.Text=kept;Assert.False(text.HasError);

            Pick(root,"덧붙일 말");Layout(root);
            var note=Assert.IsType<TextBox>(Field(root,"덧붙일 말").Content);
            note.Text="확인";Assert.Equal("확인",ProfileDraft.TextOf(step,"note"));
            note.Text="";Assert.False(step.ContainsKey("note"));
        });

        [Fact]
        public void Another_message_brings_its_own_values()=>With((window,draft,root)=>
        {
            int index=draft.StepsOf(0).ToList().FindIndex(step=>step["msg"] is not null);
            Show(root,"시나리오 단계",index);
            var messages=Assert.IsType<ComboBox>(Field(root,"메시지").Content);
            string old=ProfileDraft.TextOf(draft.StepsOf(0)[index],"msg")!;
            var next=draft.ItemsOf(DraftList.Messages).First(item=>item.Id!=old);
            messages.SelectedItem=messages.Items.Cast<object>().Single(item=>item.ToString()!.EndsWith($"({next.Id})",StringComparison.Ordinal));
            var step=draft.StepsOf(0)[index];
            Assert.Equal(next.Id,ProfileDraft.TextOf(step,"msg"));
            Assert.Single(new[]{"frame","items","json"},step.ContainsKey);
            Assert.True(draft.Undo());Assert.Equal(old,ProfileDraft.TextOf(draft.StepsOf(0)[index],"msg"));
        });

        [Fact]
        public void A_value_that_is_not_in_the_list_stays_until_it_is_changed()=>With((window,draft,root)=>
        {
            draft.StepsOf(0)[0]["from"]="ghost";
            Show(root,"시나리오 단계");
            var from=Assert.IsType<ComboBox>(Field(root,"보내는 쪽").Content);
            Assert.Equal("ghost (목록에 없음)",from.SelectedItem.ToString());
            Assert.Equal("ghost",ProfileDraft.TextOf(draft.StepsOf(0)[0],"from"));
        });

        [Fact]
        public void Turning_off_the_real_equipment_question_is_written_as_false_and_on_brings_the_warning_back()=>With((window,draft,root)=>
        {
            Show(root,"시험 방식");
            CheckBox Real()=>((StackPanel)Field(root,"확인 창의 제목").Content).Children.OfType<CheckBox>().Single();
            void Click(bool on){var box=Real();box.IsChecked=on;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));Layout(root);}
            var mode=draft.ItemsOf(DraftList.Modes)[0].Node!;
            Click(true);Assert.Equal("설비가 실제로 움직일 수 있습니다.",ProfileDraft.TextOf(mode,"caution"));
            Click(false);Assert.Equal("false",mode["caution"]!.ToJsonString());
            Assert.False(((StackPanel)Field(root,"확인 창의 제목").Content).Children.OfType<TextBox>().Single().IsEnabled);
        });

        [Fact]
        public void Picking_every_mode_removes_the_list_and_picking_none_is_told()=>With((window,draft,root)=>
        {
            Show(root,"시나리오 단계");
            Pick(root,"쓰는 시험 방식");Layout(root);
            var step=draft.StepsOf(0)[0];var field=Field(root,"쓰는 시험 방식");
            CheckBox[] boxes=((WrapPanel)field.Content).Children.OfType<CheckBox>().ToArray();
            Assert.Equal(draft.ItemsOf(DraftList.Modes).Count,boxes.Length);
            foreach(var box in boxes){box.IsChecked=false;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));}
            Assert.Empty(Assert.IsType<JsonArray>(step["modes"]));Assert.True(field.HasError);
            foreach(var box in boxes){box.IsChecked=true;box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));}
            Assert.False(step.ContainsKey("modes"));Assert.False(field.HasError);
        });

        [Fact]
        public void DynamicSecs_editor_saves_reviewed_snapshot_unchanged_without_generated_items()=>PreviewTests.OnSta(()=>
        {
            JsonNode doc=NexaTestBench.Shared.DynamicSecsFixture.DynamicDocument(true);
            string folder=TestBcl.TempFolder("nexa-dynamic-fields-").FullName;
            try
            {
                string source=Path.Combine(folder,"native.json");File.WriteAllText(source,doc.ToJsonString());
                var workspace=new ProfileEditWorkspace(source,doc.ToJsonString(),Path.Combine(AppContext.BaseDirectory,"profiles"),Path.Combine(folder,"drafts"));
                var window=new ProfileEditorWindow(workspace);var root=(FrameworkElement)window.Content;
                Layout(root);
                var page=All<ComboBox>(root).Single(box=>box.Items.Count==8);
                page.SelectedIndex=7;Layout(root);
                All<ListBox>(root).First().SelectedIndex=0;Layout(root);
                Assert.Contains(All<TextBox>(root),box=>box.Text=="nativeShape");
                Assert.True(window.SaveAllowed);
                string saved=Path.Combine(folder,"saved.json");
                Assert.Null(workspace.SaveNew(saved));
                var actual=JsonNode.Parse(File.ReadAllText(saved))!["scenarios"]![0]!["steps"]![0]!;
                var expected=doc["scenarios"]![0]!["steps"]![0]!;
                Assert.Null(actual["items"]);
                Assert.True(JsonNode.DeepEquals(expected["secsNative"],actual["secsNative"]));
                Assert.NotNull(ProfileFile.Read(File.ReadAllText(saved)).Profile);
                window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });

        [Fact]
        public void RepeatedSecs_editor_shows_unflattened_body_and_indexed_items_and_saves_unchanged_snapshot()=>PreviewTests.OnSta(()=>
        {
            const string items="[[\"DATAID\",\"1\"],[\"REPORTS.#\",\"2\"],[\"REPORTS[1].RPTID\",\"10\"],[\"REPORTS[1].VALUE\",\"LOT-A\"],[\"REPORTS[2].RPTID\",\"20\"],[\"REPORTS[2].VALUE\",\"LOT-B\"]]";
            string doc=NexaTestBench.Shared.RepeatedSecsFixture.Document(items);
            string folder=TestBcl.TempFolder("nexa-repeat-fields-").FullName;
            try
            {
                string source=Path.Combine(folder,"demo.json");File.WriteAllText(source,doc);
                var workspace=new ProfileEditWorkspace(source,doc,Path.Combine(AppContext.BaseDirectory,"profiles"),Path.Combine(folder,"drafts"));
                var window=new ProfileEditorWindow(workspace);var root=(FrameworkElement)window.Content;
                Layout(root);
                var page=All<ComboBox>(root).Single(box=>box.Items.Count==8);
                page.SelectedIndex=5;Layout(root);
                All<ListBox>(root).First().SelectedIndex=0;Layout(root);
                Assert.Contains(All<TextBox>(root),box=>box.Text.Contains("\"repeat\"")&&box.Text.Contains("REPORTS"));
                page.SelectedIndex=7;Layout(root);
                All<ListBox>(root).First().SelectedIndex=0;Layout(root);
                Assert.Contains(All<TextBox>(root),box=>box.Text.Contains("REPORTS.#")&&box.Text.Contains("REPORTS[2].VALUE")&&box.Text.Contains("LOT-B"));
                Assert.True(window.SaveAllowed);
                string saved=Path.Combine(folder,"saved.json");
                Assert.Null(workspace.SaveNew(saved));
                var output=JsonNode.Parse(File.ReadAllText(saved));
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(doc)!["messages"],output!["messages"]));
                Assert.True(JsonNode.DeepEquals(JsonNode.Parse(doc)!["scenarios"],output["scenarios"]));
                window.Close();
            }
            finally{Directory.Delete(folder,true);}
        });

        private static void With(Action<Window,ProfileDraft,FrameworkElement> test)=>PreviewTests.OnSta(()=>
        {
            string folder=TestBcl.TempFolder("nexa-fields-").FullName;
            try
            {
                string bundled=Path.Combine(AppContext.BaseDirectory,"profiles");
                var demo=ProfileFile.Open(Path.Combine(bundled,"client-plc-tc-demo.json")).Profile!;
                string source=Path.Combine(folder,"demo.json");File.WriteAllText(source,demo.Written);
                var workspace=new ProfileEditWorkspace(source,demo.Written,bundled,Path.Combine(folder,"drafts"));
                var window=new ProfileEditorWindow(workspace);var root=(FrameworkElement)window.Content;
                Layout(root);test(window,workspace.Draft,root);
            }
            finally{Directory.Delete(folder,true);}
        });

        private static void Layout(FrameworkElement root){EmulatorShellTests.Arrange(root,1040,760);root.Dispatcher.Invoke(()=>{},DispatcherPriority.ContextIdle);}

        private static void Show(FrameworkElement root,string page,int item=0)
        {
            All<ComboBox>(root).First(box=>box.Items.Contains("시나리오")).SelectedItem=page;Layout(root);
            All<ListBox>(root).First().SelectedIndex=item;Layout(root);
        }

        private static void Pick(FrameworkElement root,string label)=>
            Button(root,"항목 추가").ContextMenu!.Items.OfType<MenuItem>().Single(item=>Equals(item.Header,label)).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

        private static ButtonWidget Button(FrameworkElement root,string name)=>All<ButtonWidget>(root).Single(button=>Equals(button.Content,name));
        private static FormFieldWidget[] Fields(FrameworkElement root)=>All<FormFieldWidget>(root).ToArray();
        private static FormFieldWidget Field(FrameworkElement root,string label)=>Fields(root).Single(field=>field.Label==label);

        private static IEnumerable<T> All<T>(DependencyObject root) where T:DependencyObject
        {
            for(int index=0;index<System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);index++)
            {
                var child=System.Windows.Media.VisualTreeHelper.GetChild(root,index);
                if(child is T one)yield return one;
                foreach(var below in All<T>(child))yield return below;
            }
        }
    }
}
