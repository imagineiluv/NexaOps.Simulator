using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal static class Program
    {
        [STAThread]
        private static void Main(string[] args)
        {
            // An installed older WinForms client shares settings, records and physical I/O.
            // Use the exact legacy mutex/event names so only one client can own them.
            using var single=new SingleInstance("NexaScenarioTester");
            if(!single.IsFirst)
            {
                if(args.Length>0)BenchDialogs.Notice(null,"이미 실행 중","이미 테스터가 실행 중입니다. 기존 창에서 프로필을 열어 주세요.",VisualTone.Info);
                single.CallFirst();return;
            }
            var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            using var splash = Nexa.Startup.StartupImage.Show("NexaTestBench");
            string home = TesterFolder.Current;
            string samples = Path.Combine(AppContext.BaseDirectory, "profiles");
            var library = new ProjectLibrary(home);
            string marker = Path.Combine(home, "wpf-running.flag");
            bool previousInterrupted = File.Exists(marker);
            bool marked = false;
            try
            {
                Directory.CreateDirectory(home);
                File.WriteAllText(marker, "");
                marked = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { previousInterrupted = true; }
            MainWindow? active = null;
            var errors = new ErrorLog(Path.Combine(home, "errors"));

            void ShowBench(MainWindow window)
            {
                var project = window.Project;
                var model = window.Model;
                active = window;
                application.MainWindow = window;
                window.Closed += (_, _) =>
                {
                    if (window.Replacement is { } replacement)
                        application.Dispatcher.InvokeAsync(() => ShowBench(replacement));
                    else application.Shutdown();
                };
                splash?.Dispose();
                window.Show();
                if (project == null) return;
                try { library.Register(project, opened: true); }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
                {
                    MessageBox.Show(window, e.Message, "최근 프로젝트에 저장하지 못했습니다");
                }
            }

            application.DispatcherUnhandledException += (_, e) =>
            {
                if (active == null || !active.IsVisible) return;
                active.Model.Stop();
                if (errors.Tell(e.Exception, active.Model.ActiveSignals, ending:false) is string text)
                    MessageBox.Show(active, text, "NexaTestBench", MessageBoxButton.OK, MessageBoxImage.Error);
                e.Handled = true;
            };
            AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            {
                if (active != null) errors.Write(e.ExceptionObject as Exception ?? new InvalidOperationException($"{e.ExceptionObject}"), active.Model.ActiveSignals);
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                if (active != null) errors.Write(e.Exception, active.Model.ActiveSignals);
            };
            single.Listen(() => application.Dispatcher.InvokeAsync(() =>
            {
                if (active != null) active.ComeForward();
                else application.MainWindow?.Activate();
            }));

            application.Startup += (_, _) =>
            {
                if (args.Length > 0)
                {
                    try
                    {
                        if (!Path.GetFileName(args[0]).Equals(BenchProject.Manifest, StringComparison.OrdinalIgnoreCase))
                        {
                            ShowBench(MainWindow.PrepareProject(null, home, samples, args[0]));
                            return;
                        }
                        var project = BenchProject.Open(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
                        library.ValidateRegistration(project);
                        ShowBench(MainWindow.PrepareProject(project, home, samples));
                        return;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
                    {
                        splash?.Dispose();
                        MessageBox.Show(e.Message, "프로젝트를 열지 못했습니다");
                    }
                }
                if (args.Length == 0 && !previousInterrupted)
                {

                    try
                    {
                        if (library.AutoOpen && library.LastOpened() is { } last) { ShowBench(MainWindow.PrepareProject(last, home, samples)); return; }
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
                    {
                        splash?.Dispose();
                        MessageBox.Show(e.Message, "이전 프로젝트를 열지 못했습니다");
                    }

                }
                while (true)
                {
                    var dialog = new ProjectDialog(home, samples);
                    splash?.Dispose();
                    if (dialog.ShowDialog() != true) { application.Shutdown(); return; }
                    try
                    {
                        ShowBench(MainWindow.PrepareProject(dialog.Choice, home, samples));
                        return;
                    }
                    catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
                    {
                        splash?.Dispose();
                        MessageBox.Show(e.Message, "프로젝트를 열지 못했습니다");
                    }
                }
            };
            application.Run();
            if (marked)
            {
                try { File.Delete(marker); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Next start shows the picker. */ }
            }
        }
    }
}
