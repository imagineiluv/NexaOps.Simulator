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
        [Fact]
        public void Private_memory_delta_uses_actual_first_observation_not_a_leak_claim()
        {
            var start=new RunMonitorResources(1024*1024*10,0,0,10,2);
            var later=new RunMonitorResources(1024*1024*12,0,0,12,3);
            Assert.Contains("+2.0",later.PrivateDeltaFrom(start));
            Assert.Contains("-2.0",start.PrivateDeltaFrom(later));
        }
        [Fact]
        public void Repeat_eta_is_unavailable_when_a_fresh_replay_or_other_approval_is_required()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new WorkflowGroupTests.Fixture();
            var plan=fixture.Model.Plan!;
            var replay=new Scenario{Id="replay",Name="Replay",Replay=true,Steps=plan.Scenario.Steps};
            var replayPlan=new ScenarioPlan(plan.Profile,plan.Mode,replay);
            Assert.True(BenchViewModel.RequiresStartConfirmation(replayPlan,true));
            Assert.False(BenchViewModel.CanEstimateRepeat(replayPlan));
            var fresh=new Scenario{Id="fresh",Name="Fresh",Fresh=true,Steps=plan.Scenario.Steps};
            var freshPlan=new ScenarioPlan(plan.Profile,plan.Mode,fresh);
            Assert.True(BenchViewModel.RequiresStartConfirmation(freshPlan,true));
            Assert.False(BenchViewModel.CanEstimateRepeat(freshPlan));
        });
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
            CaptureMonitor(model,"active");
            model.Answer(StepResult.Pass);RunTests.Wait(()=>run.IsCompleted);
            CaptureMonitor(model,"completed");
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

        private static void CaptureMonitor(BenchViewModel model,string name)
        {
            if(Environment.GetEnvironmentVariable("NEXA_RUN_MONITOR_CAPTURE") is not {Length:>0} folder)return;
            System.IO.Directory.CreateDirectory(folder);
            var monitor=new RunMonitorWindow(model,false);
            try
            {
                var content=(System.Windows.FrameworkElement)monitor.Content;
                foreach(var dark in new[]{false,true})
                {
                    monitor.SetDark(dark);
                    foreach(var size in new[]{(980,660),(720,520)})
                    {
                        EmulatorShellTests.Arrange(content,size.Item1,size.Item2);
                        var bmp=new System.Windows.Media.Imaging.RenderTargetBitmap(size.Item1,size.Item2,96,96,System.Windows.Media.PixelFormats.Pbgra32);
                        bmp.Render(content);
                        var encoder=new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                        using var file=System.IO.File.Create(System.IO.Path.Combine(folder,$"{name}-{(dark?"dark":"light")}-{size.Item1}x{size.Item2}.png"));
                        encoder.Save(file);Assert.True(file.Length>1000);
                    }
                }
            }
            finally{monitor.Close();}
        }
        private sealed class Clock:TimeProvider
        {
            private long _ticks;
            public override long TimestampFrequency=>1000;
            public override long GetTimestamp()=>_ticks;
            internal void Advance(int seconds)=>_ticks+=seconds*1000;
        }

        private static RunRecord CompleteRecord(RunVerdict verdict)
        {
            var profile=ProfileFile.Read(WorkflowGroupTests.Grouped).Profile!;
            var plan=new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0]);
            var record=new RunRecord(plan,DateTimeOffset.UtcNow,Array.Empty<string>());
            record.Add(new StepRecord(0,verdict==RunVerdict.Pass?StepResult.Pass:verdict==RunVerdict.Fail?StepResult.Fail:StepResult.Stopped,1));
            record.Close(Array.Empty<string>(),Array.Empty<string>());return record;
        }

        [Fact]
        public void Monotonic_repeat_estimate_requires_samples_and_excludes_failed_evidence()
        {
            var clock=new Clock();var track=new RunMonitorTracker(clock);
            track.Begin(RunMonitorKind.Repeat,"repeat",100,0,true);
            Assert.Null(track.Snapshot().Remaining);
            for(int i=0;i<3;i++)
            {track.StartAttempt("A1");clock.Advance(4);track.CompleteAttempt(CompleteRecord(RunVerdict.Pass),true,false,false);}
            var s=track.Snapshot();
            Assert.Equal(TimeSpan.FromSeconds(12),s.Elapsed);Assert.Equal(TimeSpan.FromSeconds(388),s.Remaining);
            track.StartAttempt("A1");clock.Advance(1);
            Assert.Equal(TimeSpan.FromSeconds(387),track.Snapshot().Remaining);
            track.CompleteAttempt(CompleteRecord(RunVerdict.Pass),false,false,false);
            s=track.Snapshot();Assert.Equal(3,s.Succeeded);Assert.Equal(1,s.Unconfirmed);Assert.Equal(1,s.EvidenceIssues);Assert.Null(s.Remaining);
            track.End();clock.Advance(100);Assert.Equal(TimeSpan.FromSeconds(13),track.Snapshot().Elapsed);
        }

        [Fact]
        public void Large_monitor_retains_only_twenty_recent_attempts_without_losing_counts()
        {
            var clock=new Clock();var track=new RunMonitorTracker(clock);
            track.Begin(RunMonitorKind.Batch,"large",2000,2,false);
            var pass=CompleteRecord(RunVerdict.Pass);
            for(int i=0;i<1998;i++){track.StartAttempt("case "+i);clock.Advance(1);track.CompleteAttempt(pass,true,false,false);}
            track.End();var s=track.Snapshot();
            Assert.Equal(1998,s.Succeeded);Assert.Equal(2,s.NotRun);Assert.Equal(20,s.Recent.Count);Assert.Equal(1978,s.OlderAttempts);
            Assert.Equal(1998,s.Recent[0].Number);Assert.Null(s.Remaining);Assert.Null(s.Recovered);
            track.Begin(RunMonitorKind.Single,"connection lost",1,0,false);track.StartAttempt("A1");track.CompleteAttempt(CompleteRecord(RunVerdict.Stopped),true,false,false);track.End();
            Assert.Equal(1,track.Snapshot().Interrupted);Assert.Equal(0,track.Snapshot().Cancelled);
        }

        [Fact]
        public void Live_rows_reuse_unmodified_objects_and_match_full_projection_at_large_scale()
        {
            var root=System.Text.Json.Nodes.JsonNode.Parse(WorkflowGroupTests.Grouped)!.AsObject();
            var scenario=root["scenarios"]!.AsArray()[0]!.DeepClone().AsObject();
            var steps=new System.Text.Json.Nodes.JsonArray();
            for(int i=0;i<10000;i++)steps.Add(new System.Text.Json.Nodes.JsonObject{["t"]=i,["at"]="eqp",["label"]="Check "+i,["text"]="Check",["ask"]="OK?"});
            scenario["steps"]=steps;root["scenarios"]=new System.Text.Json.Nodes.JsonArray(scenario);
            var read=ProfileFile.Read(root.ToJsonString());
            Assert.NotNull(read.Profile);var profile=read.Profile!;
            var plan=new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[0]);var initial=BenchViewModel.BuildRows(plan);
            var record=new RunRecord(plan,DateTimeOffset.UtcNow,Array.Empty<string>());
            record.Add(new StepRecord(1500,StepResult.Pass,1501){Why="observed",Checks=new[]{new ValueCheck("Value","1","1",ValueState.Same)}});
            var projected=LiveRunRows.Update(plan,record,initial);
            Assert.Equal(10000,projected.Count);Assert.Same(initial[0],projected[0]);Assert.Same(initial[1501],projected[1501]);
            Assert.NotSame(initial[1500],projected[1500]);Assert.Equal(BenchViewModel.BuildRows(plan,record),projected);
            Assert.Same(projected,LiveRunRows.Update(plan,record,projected));
            Assert.Equal(initial,LiveRunRows.Update(plan,null,projected));
        }

        [Fact]
        public void Monitor_window_is_read_only_and_layouts_without_opening_transport()=>PreviewTests.OnSta(()=>
        {
            using var f=new WorkflowGroupTests.Fixture();var model=f.Model;
            var type=typeof(BenchViewModel).Assembly.GetType("NexaTestBench.Desktop.RunMonitorWindow");
            Assert.NotNull(type);
            var window=Assert.IsAssignableFrom<System.Windows.Window>(Activator.CreateInstance(type!,new object[]{model,false}));
            var root=Assert.IsAssignableFrom<System.Windows.FrameworkElement>(window.Content);
            EmulatorShellTests.Arrange(root,840,600);
            Assert.Contains(EmulatorShellTests.Descendants(root).OfType<System.Windows.Controls.TextBlock>(),element=>element.Text.Contains("미확인"));
            Assert.Single(EmulatorShellTests.Descendants(root).OfType<NexaFramework.Design.Wpf.ButtonWidget>());
            Assert.NotNull(Assert.IsType<System.Windows.Controls.Border>(root).Background);
            Assert.All(EmulatorShellTests.Descendants(root).OfType<System.Windows.Controls.DataGrid>().SelectMany(grid=>grid.Columns),column=>Assert.True(column.MinWidth>=48));
            Assert.Equal(0,f.Opened);Assert.False(model.IsRunning);
            var monitor=Assert.IsType<RunMonitorWindow>(window);
            Assert.False(monitor.IsSampling);
            window.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.FrameworkElement.LoadedEvent));
            Assert.True(monitor.IsSampling);
            monitor.SetDark(true);EmulatorShellTests.Arrange(root,720,520);
            window.Close();Assert.False(monitor.IsSampling);
        });
    }
}