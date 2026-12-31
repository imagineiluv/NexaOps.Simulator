using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class ReplayTests
    {
        private static readonly DateTimeOffset Start = new(2026, 12, 23, 1, 0, 0, TimeSpan.Zero);

        [Fact]
        public void Selected_checkpoint_can_save_new_profile_without_overwriting_source() => PreviewTests.OnSta(() =>
        {
            var folder = TestBcl.TempFolder("wpf-replay-");
            try
            {
                string log = WriteLog(folder.FullName, 10, 20);
                string output = Path.Combine(folder.FullName, "new.json");
                Profile profile = LoadProfile();
                var mode = profile.Modes.First(m => m.Id == "all");
                var window = Create(profile, mode);
                try
                {
                    Assert.False(Get<Button>(window, "MakeButton").IsEnabled);
                    Assert.False(Get<Button>(window, "SaveButton").IsEnabled);
                    Pick(window, log);
                    var grid = Get<DataGrid>(window, "Points");
                    Assert.Equal(3, grid.Items.Count);
                    grid.SelectedIndex = 1;
                    Assert.False(Get<TextBox>(window, "Since").IsEnabled);
                    StartMake(window);
                    Assert.NotNull(Get<object>(window, "Draft"));
                    Assert.True(Get<Button>(window, "SaveButton").IsEnabled);
                    grid.SelectedIndex = 2;
                    Assert.Null(Get<object>(window, "Draft"));
                    Assert.False(Get<Button>(window, "SaveButton").IsEnabled);
                    grid.SelectedIndex = 1;
                    StartMake(window);
                    byte[] original = File.ReadAllBytes(log);
                    Set(window, "PickFile", (Func<string,string?>)(_ => log));
                    StartSave(window);
                    Assert.Contains("이미 있는 파일", Get<string>(window, "NoticeText"));
                    Assert.Equal(original, File.ReadAllBytes(log));
                    Assert.Null(Get<string>(window, "SavedPath"));
                    Set(window, "PickFile", (Func<string,string?>)(_ => output));
                    StartSave(window);
                    Assert.Equal(output, Get<string>(window, "SavedPath"));
                    string state = Get<string>(window, "StatePath");
                    Assert.Equal("checkpoint 10", File.ReadAllText(state));
                    var saved = ProfileFile.Read(File.ReadAllText(output)).Profile!;
                    Assert.Equal(profile.Id, saved.Id);
                    Assert.Equal(Get<string>(window, "ScenarioId"), saved.Scenarios.Last().Id);
                    Assert.DoesNotContain(saved.Scenarios.Last().Id, profile.Scenarios.Select(s => s.Id));

                    var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder.FullName,_=>throw new InvalidOperationException("No live link"),action=>action());
                    model.Profile=model.Profiles.First(source=>source.Profile.Id==profile.Id);
                    model.Mode=model.Modes.First(candidate=>candidate.Id==mode.Id);
                    Assert.True(model.OpenReplay(output,saved.Scenarios.Last().Id,state));
                    Assert.True(model.Scenario!.Replay);
                    Assert.Equal(mode.Id,model.Mode!.Id);
                    Assert.Equal(state,model.ReplayStatePath);
                    model.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                finally { if (Get<string>(window, "SavedPath") is null) window.Close(); }
            }
            finally { folder.Delete(true); }
        });

        [Fact]
        public void Missing_checkpoint_and_invalid_time_cannot_save_a_stale_draft() => PreviewTests.OnSta(() =>
        {
            var folder = TestBcl.TempFolder("wpf-replay-");
            try
            {
                string log = WriteLog(folder.FullName);
                Profile profile = LoadProfile();
                var window = Create(profile, profile.Modes.First(m => m.Id == "all"));
                try
                {
                    Pick(window, log);
                    Assert.Single(Get<DataGrid>(window, "Points").Items.Cast<object>());
                    Assert.Contains("상태 사본", Get<string>(window, "NoticeText"));
                    StartMake(window);
                    Assert.NotNull(Get<object>(window, "Draft"));
                    Get<TextBox>(window, "Since").Text = "invalid";
                    Assert.Null(Get<object>(window, "Draft"));
                    StartMake(window);
                    Assert.False(Get<Button>(window, "SaveButton").IsEnabled);
                    Assert.Null(Get<string>(window, "SavedPath"));
                }
                finally { window.Close(); }
            }
            finally { folder.Delete(true); }
        });

        [Fact]
        public void Cautioned_mode_is_inert_even_if_invoked_directly() => PreviewTests.OnSta(() =>
        {
            Profile profile = LoadProfile();
            var window = Create(profile, profile.Modes.First(m => m.Caution is not null));
            try
            {
                Assert.False(Get<Button>(window, "MakeButton").IsEnabled);
                Assert.False(Get<Button>(window, "SaveButton").IsEnabled);
                Assert.False(Get<Panel>(window, "Log").IsEnabled);
                Assert.Contains("실제 설비", Get<string>(window, "NoticeText"));
            }
            finally { window.Close(); }
        });

        [Fact]
        public void An_empty_table_says_what_to_do_next() => PreviewTests.OnSta(() =>
        {
            Profile profile = LoadProfile();
            var window = Create(profile, profile.Modes.First(mode => mode.Caution is null));
            string folder = Path.Combine(Path.GetTempPath(), "wpf-replay-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            try
            {
                var points = Get<DataGrid>(window, "Points");
                Assert.Equal("로그를 넣으면 시작 시점 표시", TableAppearance.GetEmptyText(points));
                Pick(window, WriteLog(folder));
                Assert.Equal("시작 시점 없음", TableAppearance.GetEmptyText(points));
            }
            finally { window.Close(); Directory.Delete(folder, true); }
        });

        private static Profile LoadProfile() => ProfileFile.Read(File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"profiles","indexer.json"))).Profile!;

        private static Window Create(Profile profile, TestMode mode)
        {
            System.Threading.SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var type = typeof(MainWindow).Assembly.GetType("NexaTestBench.Desktop.ReplayWindow");
            Assert.NotNull(type);
            return Assert.IsAssignableFrom<Window>(Activator.CreateInstance(type, profile, mode));
        }

        private static string WriteLog(string folder, params int[] seconds)
        {
            string log = Path.Combine(folder, "wire-trace.jsonl");
            File.WriteAllLines(log, new[] { (1, "true"), (11, "false"), (21, "true") }.Select(one =>
                $@"{{""kind"":""pio"",""at"":""{Start.AddSeconds(one.Item1):O}"",""owner"":""Equipment"",""signal"":""SendAble"",""rawLevel"":{one.Item2},""level"":{one.Item2}}}"));
            foreach (int second in seconds)
                File.WriteAllText(Path.Combine(folder, $"state-{Start.AddSeconds(second).UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'", CultureInfo.InvariantCulture)}.db"), $"checkpoint {second}");
            return log;
        }

        private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        private static T Get<T>(Window window, string property) => (T)window.GetType().GetProperty(property, Flags)!.GetValue(window)!;
        private static void Set(Window window, string property, object value) => window.GetType().GetProperty(property, Flags)!.SetValue(window, value);

        private static void Pick(Window window, string log)
        {
            var input = Get<Panel>(window, "Log");
            input.GetType().GetMethod("SetPaths", Flags)!.Invoke(input, new object?[] { new[] { log } });
            Wait(window);
        }
        private static void StartMake(Window window)
        {
            Get<Button>(window, "MakeButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(window);
        }
        private static void StartSave(Window window)
        {
            Get<Button>(window, "SaveButton").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Wait(window);
        }
        private static void Wait(Window window)
        {
            if (!Get<bool>(window, "Busy")) return;
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            var deadline = DateTime.UtcNow.AddSeconds(15);
            timer.Tick += (_, _) => { if (!Get<bool>(window, "Busy") || DateTime.UtcNow >= deadline) frame.Continue = false; };
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            Assert.False(Get<bool>(window, "Busy"));
        }
    }
}
