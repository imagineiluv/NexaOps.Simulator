using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class PlanRehearsalTests
    {
        private static ScenarioPlan Plan()
        {
            var profile=ProfileFile.Open(Path.Combine(AppContext.BaseDirectory,"profiles","sample-minimal.json")).Profile!;
            return new ScenarioPlan(profile,profile.Modes[0],profile.Scenarios[1]);
        }
        [Fact]
        public void Continue_stops_at_breakpoint_then_resumes_without_repeating_it()
        {
            var plan=Plan();var rehearsal=new PlanRehearsal(plan);
            Assert.Null(rehearsal.Current);
            Assert.True(rehearsal.ToggleBreakpoint(plan.Visible[1]));
            Assert.False(rehearsal.ToggleBreakpoint(-1));
            Assert.True(rehearsal.Continue());
            Assert.True(rehearsal.Tick());Assert.Equal(plan.Visible[0],rehearsal.Current!.Index);
            Assert.True(rehearsal.Tick());Assert.Equal(plan.Visible[1],rehearsal.Current!.Index);
            Assert.Equal(RehearsalState.Breakpoint,rehearsal.State);
            Assert.False(rehearsal.Tick());Assert.Equal(plan.Visible[1],rehearsal.Current!.Index);
            Assert.True(rehearsal.Continue());Assert.True(rehearsal.Tick());
            Assert.Equal(plan.Visible[2],rehearsal.Current!.Index);
            Assert.True(rehearsal.Tick());Assert.Equal(RehearsalState.End,rehearsal.State);
            Assert.False(rehearsal.Continue());Assert.False(rehearsal.Tick());
            Assert.All(rehearsal.Rows,row=>{Assert.Null(row.ActualStep);Assert.Empty(row.Verdict);});
        }

        [Fact]
        public void Single_step_reverse_pause_and_reset_are_local_preview_only()
        {
            var plan=Plan();var rehearsal=new PlanRehearsal(plan);
            Assert.True(rehearsal.Step());Assert.Equal(0,rehearsal.Position);
            Assert.True(rehearsal.ToggleBreakpoint(plan.Visible[1]));Assert.True(rehearsal.Step());
            Assert.Equal(RehearsalState.Breakpoint,rehearsal.State);
            Assert.True(rehearsal.Previous());Assert.Equal(0,rehearsal.Position);
            Assert.True(rehearsal.Continue());rehearsal.Pause();
            Assert.False(rehearsal.Tick());
            rehearsal.Reset();Assert.Null(rehearsal.Current);Assert.True(rehearsal.HasBreakpoint(plan.Visible[1]));
            Assert.Equal(RehearsalState.Ready,rehearsal.State);
            rehearsal.ClearBreakpoints();Assert.False(rehearsal.HasBreakpoint(plan.Visible[1]));
        }

        [Fact]
        public void Native_window_keyboard_commands_step_and_stop_at_marked_row_without_runner()=>PreviewTests.OnSta(()=>
        {
            var window=new PlanRehearsalWindow(Plan());
            var rehearsal=window.Rehearsal;
            Assert.Contains("오프라인",window.Title,StringComparison.Ordinal);
            var commands=window.InputBindings.OfType<KeyBinding>().ToArray();
            void Key(Key key)=>commands.Single(binding=>binding.Key==key&&binding.Modifiers==ModifierKeys.None).Command.Execute(null);
            Key(System.Windows.Input.Key.F10);Assert.Equal(0,rehearsal.Position);
            window.RowsGrid.SelectedIndex=1;Key(System.Windows.Input.Key.F9);Assert.True(rehearsal.HasBreakpoint(rehearsal.Rows[1].Index));
            Key(System.Windows.Input.Key.F5);Assert.Equal(RehearsalState.Playing,rehearsal.State);
            window.AdvancePlayback();Assert.Equal(RehearsalState.Breakpoint,rehearsal.State);Assert.Equal(1,rehearsal.Position);
            Assert.All(rehearsal.Rows,row=>Assert.Null(row.ActualStep));
                    var capture=Environment.GetEnvironmentVariable("NEXA_TESTBENCH_WPF_CAPTURE_DIR");
            if(!string.IsNullOrWhiteSpace(capture))
            {
                Directory.CreateDirectory(capture);
                var view=(FrameworkElement)window.Content;
                view.Measure(new Size(1040,640));view.Arrange(new Rect(0,0,1040,640));view.UpdateLayout();
                var bitmap=new RenderTargetBitmap(1040,640,96,96,PixelFormats.Pbgra32);bitmap.Render(view);
                var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file=File.Create(Path.Combine(capture,"offline-rehearsal-96dpi.png"));encoder.Save(file);Assert.True(file.Length>1000);
            }
            window.Close();
        });

        [Fact]
        public void Rehearsal_only_steps_through_the_modes_visible_plan()
        {
            var profile=ProfileFile.Open(Path.Combine(AppContext.BaseDirectory,"profiles","indexer.json")).Profile!;
            var plan=profile.Modes.SelectMany(mode=>profile.ScenariosOf(mode).Select(scenario=>new ScenarioPlan(profile,mode,scenario)))
                .First(candidate=>candidate.Visible.Count<candidate.Scenario.Steps.Count);
            var rehearsal=new PlanRehearsal(plan);
            int hidden=Enumerable.Range(0,plan.Scenario.Steps.Count).Except(plan.Visible).First();
            Assert.False(rehearsal.ToggleBreakpoint(hidden));
            var visited=new List<int>();
            while(rehearsal.Step())visited.Add(rehearsal.Current!.Index);
            Assert.Equal(plan.Visible,visited);
        }}
}
