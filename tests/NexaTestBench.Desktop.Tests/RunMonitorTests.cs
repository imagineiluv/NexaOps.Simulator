using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class RunMonitorTests
    {
        private static object Snapshot(BenchViewModel model)
        {
            var capture=typeof(BenchViewModel).GetMethod("CaptureRunMonitor",BindingFlags.Public|BindingFlags.Instance);
            Assert.NotNull(capture);
            return Assert.IsAssignableFrom<object>(capture!.Invoke(model,null));
        }
        private static T Value<T>(object snapshot,string name)=>Assert.IsType<T>(snapshot.GetType().GetProperty(name)!.GetValue(snapshot));

        [Fact]
        public void Single_manual_attempt_reports_running_then_success_without_replaying_history()=>PreviewTests.OnSta(()=>
        {
            using var f=new WorkflowGroupTests.Fixture();var model=f.Model;
            model.Confirm=(_,_)=>true;
            var initial=Snapshot(model);
            Assert.False(Value<bool>(initial,"Active"));
            Assert.Equal(0,Value<int>(initial,"Total"));
            model.Scenario=model.Scenarios.First(s=>s.Id=="A1");
            Task run=model.StartAsync();
            RunTests.Wait(()=>model.IsAnswering);
            var during=Snapshot(model);
            Assert.True(Value<bool>(during,"Active"));
            Assert.Equal(1,Value<int>(during,"Total"));
            Assert.Equal(1,Value<int>(during,"Attempted"));
            Assert.Equal(1,Value<int>(during,"Running"));
            Assert.Equal(0,Value<int>(during,"Succeeded"));
            Assert.Equal(0,Value<int>(during,"NotRun"));
            model.Answer(StepResult.Pass);RunTests.Wait(()=>run.IsCompleted);
            var after=Snapshot(model);
            Assert.False(Value<bool>(after,"Active"));
            Assert.Equal(1,Value<int>(after,"Succeeded"));
            Assert.Equal(0,Value<int>(after,"Running"));
            model.ToggleRecord();
            Assert.Equal(1,Value<int>(Snapshot(model),"Succeeded"));
            Assert.Equal(0,f.Opened);
        });

        [Fact]
        public void Repeat_failure_keeps_unattempted_rounds_not_run_and_no_recovery_guess()=>PreviewTests.OnSta(()=>
        {
            using var f=new WorkflowGroupTests.Fixture();var model=f.Model;
            model.Scenario=model.Scenarios.First(s=>s.Id=="A1");
            model.Confirm=(_,_)=>true;int answered=0;
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsAnswering)&&model.IsAnswering)model.Answer(++answered==1?StepResult.Pass:StepResult.Fail);};
            model.RepeatAsync(4).WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            var s=Snapshot(model);
            Assert.Equal(4,Value<int>(s,"Total"));Assert.Equal(2,Value<int>(s,"Attempted"));
            Assert.Equal(1,Value<int>(s,"Succeeded"));Assert.Equal(1,Value<int>(s,"Failed"));Assert.Equal(2,Value<int>(s,"NotRun"));
            Assert.Equal(0,Value<int>(s,"Cancelled"));Assert.False(Value<bool>(s,"Active"));
            Assert.Null(s.GetType().GetProperty("Recovered")!.GetValue(s));Assert.Equal(0,f.Opened);
        });

        [Fact]
        public void Explicit_group_skip_remains_not_run_and_all_skipped_does_not_contact_link()=>PreviewTests.OnSta(()=>
        {
            using var f=new WorkflowGroupTests.Fixture();var model=f.Model;
            model.GroupFilter=model.GroupOptions.Single(g=>g.Name=="Alpha");
            model.SetScenarioSkipped("A2",true);model.Confirm=(_,_)=>true;
            model.PropertyChanged+=(_,e)=>{if(e.PropertyName==nameof(model.IsAnswering)&&model.IsAnswering)model.Answer(StepResult.Pass);};
            model.RunGroupAsync().WaitAsync(TimeSpan.FromSeconds(10)).GetAwaiter().GetResult();
            var s=Snapshot(model);
            Assert.Equal(3,Value<int>(s,"Total"));Assert.Equal(2,Value<int>(s,"Succeeded"));Assert.Equal(1,Value<int>(s,"NotRun"));
            Assert.Equal(1,Value<int>(s,"Skipped"));Assert.Equal(0,f.Opened);
            foreach(var scenario in model.VisibleScenarios)model.SetScenarioSkipped(scenario.Id,true);
            model.RunGroupAsync().GetAwaiter().GetResult();
            s=Snapshot(model);
            Assert.Equal(3,Value<int>(s,"Skipped"));Assert.Equal(3,Value<int>(s,"NotRun"));Assert.Equal(0,Value<int>(s,"Attempted"));
            Assert.Equal(0,Value<int>(s,"Succeeded"));Assert.False(Value<bool>(s,"Active"));
        });

        [Fact]
        public void Operator_cancel_does_not_count_as_failed_or_passed()=>PreviewTests.OnSta(()=>
        {
            using var f=new WorkflowGroupTests.Fixture();var model=f.Model;
            model.Scenario=model.Scenarios.First(s=>s.Id=="A1");model.Confirm=(_,_)=>true;
            Task run=model.StartAsync();RunTests.Wait(()=>model.IsAnswering);
            Task stop=model.StopAndWaitAsync();RunTests.Wait(()=>stop.IsCompleted&&run.IsCompleted);
            var s=Snapshot(model);
            Assert.Equal(1,Value<int>(s,"Cancelled"));Assert.Equal(0,Value<int>(s,"Failed"));Assert.Equal(0,Value<int>(s,"Succeeded"));
            Assert.False(Value<bool>(s,"Active"));Assert.Equal(0,f.Opened);
        });
    }
}