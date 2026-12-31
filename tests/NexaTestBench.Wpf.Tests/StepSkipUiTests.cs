using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Wpf.Tests
{
    public sealed class StepSkipUiTests
    {
        private const string Document=@"{""schema"":""nexa-scenario/0.1"",""id"":""skip-ui"",""name"":""Skip UI"",
""participants"":[{""id"":""client"",""name"":""client""},{""id"":""tc"",""name"":""TC""}],
""modes"":[{""id"":""local"",""name"":""Local"",""target"":[""client""],""hide"":[],""caution"":false}],
""links"":[],""scenarios"":[{""id"":""test"",""name"":""Test"",""steps"":[
{""t"":0,""at"":""client"",""check"":""none"",""label"":""Info"",""text"":""Informational annotation""},
{""t"":0,""at"":""client"",""label"":""Observe"",""text"":""Observe result"",""ask"":""Did it match?""}
]}]}";

        [Fact]
        public void Actual_editor_checkbox_requests_skip_only_and_core_validation_approves_eligible_row()=>PreviewTests.OnSta(()=>
        {
            var workspace=new WorkflowDraftWorkspace(null,Document,Path.Combine(Path.GetTempPath(),"never-bundled"));
            var editor=new WorkflowEditorWindow(workspace,"test","local");
            Toggle(editor);
            var profile=ProfileFile.Read(workspace.Draft.Written).Profile!;
            Assert.True(profile.Scenarios[0].Steps[0].Skip);
            Assert.Null(new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0]).SkipProblem(0));
            Assert.Contains("SKIP",workspace.Cards(0,"local")[0].Kind);
            Assert.False(profile.Scenarios[0].Steps[1].Skip);
            // 목록 카드는 시나리오 카드처럼 SKIP 배지와 취소선으로 보이고, 화면 읽기는 아직 확인 전임을 알린다.
            var cards=Descendants((DependencyObject)editor.Content).OfType<ListBox>().Single(box=>AutomationProperties.GetName(box)=="워크플로우 단계").Items.Cast<ListBoxItem>().ToArray();
            TextBlock[] Texts(ListBoxItem item)=>Descendants((DependencyObject)item.Content).OfType<TextBlock>().ToArray();
            Assert.Contains(Texts(cards[0]),text=>text.Text=="SKIP");Assert.Equal(TextDecorations.Strikethrough,Texts(cards[0])[0].TextDecorations);
            Assert.EndsWith("SKIP 요청, 미확인",AutomationProperties.GetName(cards[0]));
            Assert.DoesNotContain(Texts(cards[1]),text=>text.Text=="SKIP");
            Assert.DoesNotContain(cards.SelectMany(Texts),text=>text.Text.Contains("LOCAL")||text.Text.Contains("Manual")||text.Text.Contains("Send"));
            var capture=Environment.GetEnvironmentVariable("NEXA_TESTBENCH_GROUP_CAPTURE_DIR");
            if(!string.IsNullOrWhiteSpace(capture))
            {
                Directory.CreateDirectory(capture);var view=(FrameworkElement)editor.Content;
                view.Measure(new Size(1120,740));view.Arrange(new Rect(0,0,1120,740));view.UpdateLayout();
                var bitmap=new RenderTargetBitmap(1120,740,96,96,PixelFormats.Pbgra32);bitmap.Render(view);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using(var stream=File.Create(Path.Combine(capture,"safe-step-skip-96dpi.png"))){encoder.Save(stream);Assert.True(stream.Length>1000);}
                var owner=new Window();BenchTheme.Apply(owner,true);editor.MatchTheme(owner);view.UpdateLayout();var dark=new RenderTargetBitmap(1120,740,96,96,PixelFormats.Pbgra32);dark.Render(view);
                var darkEncoder=new PngBitmapEncoder();darkEncoder.Frames.Add(BitmapFrame.Create(dark));
                using var darkStream=File.Create(Path.Combine(capture,"safe-step-skip-dark-96dpi.png"));darkEncoder.Save(darkStream);Assert.True(darkStream.Length>1000);
            }
            Click(editor,"실행 취소");Assert.False(workspace.Draft.IsChanged);
            editor.Close();
        });

        [Fact]
        public void Requesting_skip_on_required_manual_row_does_not_remove_criterion_and_cannot_save()=>PreviewTests.OnSta(()=>
        {
            var workspace=new WorkflowDraftWorkspace(null,Document,Path.Combine(Path.GetTempPath(),"never-bundled"));
            var editor=new WorkflowEditorWindow(workspace,"test","local");
            var list=Descendants((DependencyObject)editor.Content).OfType<ListBox>().Single(box=>AutomationProperties.GetName(box)=="워크플로우 단계");
            list.SelectedIndex=1;Toggle(editor);
            Assert.Equal("Did it match?",ProfileDraft.TextOf(workspace.Draft.StepsOf(0)[1],"ask"));
            Assert.True(ProfileDraft.FlagOf(workspace.Draft.StepsOf(0)[1],"skip"));
            Assert.Null(ProfileFile.Read(workspace.Draft.Written).Profile);Assert.NotEmpty(workspace.Draft.Check());
            var folder=Directory.CreateTempSubdirectory("skip-rejected-").FullName;
            try{var path=Path.Combine(folder,"bad.json");Assert.NotNull(workspace.Save(path));Assert.False(File.Exists(path));}
            finally{Directory.Delete(folder,true);}
            Click(editor,"실행 취소");editor.Close();
        });

        [Fact]
        public void Actual_skip_evidence_is_unchecked_not_a_planned_or_batch_pass()
        {
            var draft=ProfileDraft.Read(Document)!;draft.Change(()=>draft.StepsOf(0)[0]["skip"]=true);
            var profile=ProfileFile.Read(draft.Written).Profile!;var plan=new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0]);
            var run=new RunRecord(plan,DateTimeOffset.UtcNow,Array.Empty<string>());
            run.Add(new StepRecord(0,StepResult.Unchecked,0){Mark="SKIP"});run.Add(new StepRecord(1,StepResult.Pass,0));run.Close(Array.Empty<string>(),Array.Empty<string>());
            Assert.Equal(RunVerdict.Unchecked,run.Verdict);
            var actual=BenchViewModel.BuildRows(plan,run)[0];Assert.Contains("SKIP",actual.VerdictText);Assert.Equal(StepResult.Unchecked,actual.ActualStep!.Result);
            Assert.Contains("SKIP",UnifiedEvidence.StepRows(run)[0].Verdict);
            Assert.Contains("SKIP",new ResultStepDisplay(new ResultItem(run,0,1,run.Of(0)!)).Verdict);
            var preview=BenchViewModel.BuildRows(plan)[0];Assert.Contains("SKIP",preview.KindText);Assert.Null(preview.ActualStep);Assert.Empty(preview.Verdict);
        }
        private static void Toggle(WorkflowEditorWindow editor)
        {
            var toggle=Descendants((DependencyObject)editor.Content).OfType<SkipToggle>().Single(box=>AutomationProperties.GetName(box)=="정보 단계 SKIP");
            toggle.IsChecked=true;Click(editor,"편집 내용 적용");
        }
        private static void Click(WorkflowEditorWindow editor,string title)
        {
            var button=Descendants((DependencyObject)editor.Content).OfType<Button>().Single(b=>AutomationProperties.GetName(b)==title);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        }
        private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            yield return root;
            foreach(var item in LogicalTreeHelper.GetChildren(root))
                if(item is DependencyObject child)
                    foreach(var descendant in Descendants(child))yield return descendant;
        }
    }
}
