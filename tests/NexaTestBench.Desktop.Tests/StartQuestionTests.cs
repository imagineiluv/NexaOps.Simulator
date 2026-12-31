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
using NexaTestBench.Links;
using Xunit;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>시험을 시작하기 전에 묻는 창의 내용. 무엇에 무엇을 보내는지 따로 보이고, 안전 글은 빠지지 않는다.</summary>
    public sealed class StartQuestionTests
    {
        [Fact]
        public void Targets_and_sends_stand_apart_from_the_safety_texts()=>With("my-cim",model=>
        {
            model.Scenario=model.Scenarios.First(scenario=>scenario.Id=="T1");
            var plan=model.Plan!;Assert.True(plan.NeedsCaution);
            var question=model.QuestionFor(plan);
            Assert.Equal(plan.Mode.Caution,question.Danger);
            // 예제의 192.0.2.20은 이 PC가 아니다.
            var target=question.Groups.Single(group=>group.Label=="연결 대상").Items.Single(item=>item.Detail?.StartsWith("192.0.2.20:7000",StringComparison.Ordinal)==true);
            Assert.Equal(("다른 PC",VisualTone.Warning),(target.Mark,target.Tone));
            Assert.Contains("현재 연결 안 됨",target.Detail);
            Assert.Contains("시작 후",target.Detail);
            var sent=question.Groups.Single(group=>group.Label=="보내는 순서").Items;
            Assert.Equal(plan.Visible.Select(index=>plan.Scenario.Steps[index]).Where(step=>ScenarioPlan.Sends(step,plan.Mode))
                .SelectMany(step=>new[]{step.Message,step.Signal}).OfType<string>(),sent.Select(item=>item.Text));
            Assert.Contains(sent,item=>item.Text=="STAT"&&item.Mark=="메시지");
            Assert.Contains(question.Warnings,text=>text.Contains("설비가 물리적으로 멈추지 않습니다"));
            Assert.Contains(question.Warnings,text=>text.Contains("설비 주변 안전"));
            // 글로 만든 것에도 창에 보이는 것이 모두 있다.
            Assert.All(question.Groups.SelectMany(group=>group.Items).Select(item=>item.Line).Concat(question.Warnings).Append(question.Heading).Append(question.Danger!),line=>Assert.Contains(line,question.Text));
        });

        [Fact]
        public void Every_bundled_scenario_asks_without_internal_names()
        {
            foreach(string id in new[]{"my-cim","indexer"})With(id,model=>
            {
                foreach(var mode in model.Profile!.Profile.Modes)foreach(var scenario in model.Profile.Profile.ScenariosOf(mode))
                {
                    model.Mode=mode;string text=model.QuestionFor(new ScenarioPlan(model.Profile.Profile,mode,scenario)).Text;
                    Assert.DoesNotContain("fresh",text,StringComparison.OrdinalIgnoreCase);
                    if(scenario.Fresh)Assert.Contains("내부 상태는 초기화하지 않습니다",text);
                }
            });
        }

        [Fact]
        public void Window_shows_everything_and_starts_only_after_the_check()=>With("my-cim",model=>
        {
            model.Scenario=model.Scenarios.First(scenario=>scenario.Id=="T1");
            StartQuestion? asked=null;model.ConnectAll();model.Confirm=(_,_)=>throw new InvalidOperationException("the start window asks");
            model.ConfirmStart=question=>{asked=question;return false;};
            model.StartAsync().GetAwaiter().GetResult();Assert.NotNull(asked);Assert.Null(model.Record);
            Assert.All(asked!.Groups.Single(group=>group.Label=="연결 대상").Items,item=>Assert.Contains("현재 연결됨",item.Detail));
            var dialog=new ConfirmDialog(asked!);var root=(FrameworkElement)dialog.Content;EmulatorShellTests.Arrange(root,620,680);
            string shown=string.Join("\n",Visuals(root).OfType<TextBlock>().Select(block=>block.Text));
            Assert.All(asked!.Warnings.Append(asked.Heading).Append(asked.Danger!),line=>Assert.Contains(line,shown));
            Assert.Contains(Visuals(root).OfType<StatusBadgeWidget>(),badge=>badge.Text=="다른 PC");
            Assert.False(dialog.AcceptButton.IsEnabled);Assert.False(dialog.AcceptButton.IsDefault);Assert.True(dialog.CancelButton.IsDefault&&dialog.CancelButton.IsCancel);
            dialog.ReadCheck.IsChecked=true;Assert.True(dialog.AcceptButton.IsEnabled);dialog.Close();
        });

        private static void With(string profile,Action<BenchViewModel> check)=>PreviewTests.OnSta(()=>
        {
            string folder=TestBcl.TempFolder("start-question-").FullName;
            try
            {
                var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>new RunTests.ConnectedFake(()=>throw new InvalidOperationException("nothing may be sent")),action=>action());
                model.Profile=model.Profiles.First(item=>item.Profile.Id==profile);
                check(model);model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally{Directory.Delete(folder,true);}
        });
    }
}
