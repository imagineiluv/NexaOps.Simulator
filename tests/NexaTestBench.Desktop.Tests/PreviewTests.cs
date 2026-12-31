using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class PreviewTests
    {
        [Fact]
        public void A_native_window_and_view_model_can_be_created_on_sta() => OnSta(() =>
        {
            var assembly = Assembly.Load("NexaTestBench");
            var window = assembly.GetType("NexaTestBench.Desktop.MainWindow");
            Assert.True(window is not null && typeof(Window).IsAssignableFrom(window));
            Assert.NotNull(assembly.GetType("NexaTestBench.Desktop.BenchViewModel"));
        });

        [Fact]
        public void Every_bundled_mode_and_scenario_uses_the_real_plan() => OnSta(() =>
        {
            string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var model = new BenchViewModel(Path.Combine(AppContext.BaseDirectory, "profiles"),folder,_=>throw new InvalidOperationException("preview must never connect"),action=>action());
                Assert.Equal("indexer", model.Profile?.Profile.Id);
                Assert.Equal(5, model.Profiles.Count);
                var client = Assert.Single(model.Profiles, item => item.Profile.Id == "client-plc-tc-demo");
                model.Profile = client;
                Assert.Equal("client", model.Mode?.Id);
                Assert.Contains(model.Scenarios, scenario => scenario.Id == "H01");
                var extended = Assert.Single(model.Profiles, item => item.Profile.Id == "client-plc-tc-extended-demo");
                model.Profile = extended;
                Assert.Equal("client", model.Mode?.Id);
                Assert.Contains(model.Scenarios, scenario => scenario.Id == "H07");
                Assert.Contains(model.Scenarios, scenario => scenario.Id == "H15");
                model.Profile = model.Profiles[0];
                var window = new MainWindow(model);
                Assert.IsType<MainWindow>(window);
                foreach (var profile in model.Profiles)
                {
                    model.Profile = profile;
                    foreach (var mode in model.Modes)
                    {
                        model.Mode = mode;
                        foreach (var scenario in model.Scenarios)
                        {
                            model.Scenario = scenario;
                            var plan = new ScenarioPlan(profile.Profile,mode,scenario);
                            Assert.Equal(plan.Visible,model.Rows.Select(row=>row.Index));
                            Assert.Equal(plan.Visible.Select(plan.KindOf),model.Rows.Select(row=>row.Kind));
                            model.Move(int.MaxValue/2);
                            if (model.Rows.Count>0) Assert.Equal(model.Rows.Count,model.SelectedRow!.Number);
                            model.Move(-int.MaxValue/2);
                            if (model.Rows.Count>0) Assert.Equal(1,model.SelectedRow!.Number);
                        }
                    }
                }
                model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                window.Close();
            }
            finally { Directory.Delete(folder,true); }
        });
        internal static void OnSta(Action action)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
            var t = new Thread(() =>
            {
                try { action(); }
                catch (Exception e) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e); }
                // 닫지 않은 디스패처는 시험이 모두 끝난 뒤 한꺼번에 정리되어 30초 넘게 걸린다.
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            Assert.True(t.Join(TimeSpan.FromSeconds(30)), "STA test timed out");
            failure?.Throw();
        }
    }
}
