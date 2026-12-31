using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>도움말이 보고 있는 화면의 것인지, 잠긴 단추가 사유를 말하는지 본다. 창은 화면에 띄우지 않는다.</summary>
    public sealed class HelpTests
    {
        [Fact]
        public void Help_is_about_the_screen_in_view_and_tells_what_to_do_about_the_ng()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=MainScreenTests.Open(model);
            Assert.Same(HelpTopic.Workflow,window.TopicNow());Assert.Null(window.TroubleNow());
            MainScreenTests.Run(model,"A3",StepResult.Fail);
            Assert.Equal("다름",window.TroubleNow()?.Mark);
            window.ShowLinks();Assert.Same(HelpTopic.Links,window.TopicNow());Assert.Null(window.TroubleNow());
            window.ShowSimulatorSettings();Assert.Same(HelpTopic.Settings,window.TopicNow());
            ((TabControl)window.FindName("Tabs")).SelectedIndex=2;Assert.Same(HelpTopic.Results,window.TopicNow());
            model.SelectedResult=model.Results.Single(result=>result.Id=="A3");Assert.Equal("다름",window.TroubleNow()?.Mark);
            // 표에서 단계를 고르면 사유와 확인할 것이 아래에 한국어로 나온다.
            model.SelectedResultStep=model.ResultSteps.First(step=>step.Item.Result==StepResult.Fail);
            Assert.Contains("사람이 다르다고 판정했습니다.",model.SelectedResultStep.Detail);Assert.Contains("확인할 것: ",model.SelectedResultStep.Detail);
            MainScreenTests.Layout(panel);RunTests.Settle();MainScreenTests.Layout(panel);Capture(panel,"result-detail-light");
            Assert.InRange(Assert.IsType<ButtonWidget>(((FrameworkElement)((TabItem)((TabControl)window.FindName("Tabs")).Items[2]).Content).FindName("ShowRunButton")).ActualHeight,24,40);
            window.Close();
        });

        [Fact]
        public void Every_topic_is_short_and_a_question_window_has_none()=>PreviewTests.OnSta(()=>
        {
            var topics=new[]{HelpTopic.Links,HelpTopic.Settings,HelpTopic.Workflow,HelpTopic.Results,HelpTopic.Of(new TraceCompareWindow(Sample(),Sample().Modes[0]))!};
            foreach(var topic in topics)
            {
                Assert.InRange(topic.Items.Length,2,6);Assert.Contains(topic.Keys,key=>key.Keys=="F1");
                Assert.All(topic.Items,item=>Assert.InRange(item.Text.Length,5,60));
            }
            Assert.True(HelpTopic.Links.Safety&&HelpTopic.Workflow.Safety&&HelpTopic.Results.Safety);
            Assert.Null(HelpTopic.Of(new ConfirmDialog("확인","내용")));Assert.Null(HelpTopic.Of(new HelpWindow(HelpTopic.Links)));
            Assert.Contains(HelpWindow.Caution,Texts(new HelpWindow(HelpTopic.Workflow)));
            var late=new HelpWindow(HelpTopic.Results,TroubleHelp.Of("늦게 접속"));
            Assert.Contains("이 시험 · 늦게 접속",Texts(late));
        });

        [Fact]
        public void A_locked_start_button_says_which_connection_is_missing()=>PreviewTests.OnSta(()=>
        {
            string folder=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));Directory.CreateDirectory(folder);
            try
            {
                var fake=new LinkTests.SignalFake();var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>fake,action=>action());
                model.Confirm=(_,_)=>true;model.Profile=model.Profiles.Single(profile=>profile.Profile.Id=="indexer");
                model.Mode=model.Modes.First(mode=>LinkSetup.For(model.Profile.Profile,mode).Any(setup=>setup.Link.Signals&&setup.Role!=LinkRole.None));
                model.Scenario=model.Scenarios.First(scenario=>!scenario.Fresh&&new ScenarioPlan(model.Profile.Profile,model.Mode,scenario).Links.Any(link=>link.Signals));
                var (window,panel)=MainScreenTests.Open(model);var start=Assert.IsType<ButtonWidget>(window.FindName("StartRunButton"));
                var link=model.Links.First(row=>row.Item.Setup.Link.Signals&&row.Item.Setup.Role!=LinkRole.None);
                Assert.False(start.IsEnabled);Assert.StartsWith("연결 필요: ",start.DisabledReason);Assert.Contains(link.Name,start.DisabledReason);
                Assert.Equal(start.DisabledReason,model.RunStatus);Assert.Equal(start.DisabledReason,start.ToolTip);
                Assert.Null(model.EditLock);
                model.Connect(link);fake.Report("Emergency",true);
                Assert.DoesNotContain(link.Name,model.StartLock??"");Assert.Equal("연결을 모두 끊은 뒤 사용",model.EditLock);
                MainScreenTests.Layout(panel);Capture(panel,"locked-start-light");
                model.Disconnect(link);Assert.Null(model.EditLock);
                window.Close();model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally{Directory.Delete(folder,true);}
        });

        private static Profile Sample()=>ProfileFile.Open(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")).Profile!;

        private static string[] Texts(DependencyObject root)=>LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
            .SelectMany(child=>child is TextBlock text?new[]{text.Text}:Texts(child)).ToArray();
    }
}
