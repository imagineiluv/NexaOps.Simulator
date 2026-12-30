using System.IO;
using System.Windows;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        // The WinForms and WPF clients share settings, records and physical I/O.
        // Use the exact legacy mutex/event names so only one client can own them.
        using var single=new SingleInstance("NexaScenarioTester");
        if(!single.IsFirst)
        {
            if(args.Length>0)MessageBox.Show("이미 테스터가 실행 중입니다. 기존 창에서 프로필을 열어 주세요.","NexaTestBench");
            single.CallFirst();return;
        }
        var application = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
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

        void ShowBench(BenchProject? project, string? input = null)
        {
            var model = new BenchViewModel(project?.Profiles ?? samples, project?.Data ?? home);
            var window = new MainWindow(model);
            if (project != null) window.Title += "  ·  " + project.Name;
            active = window;
            application.MainWindow = window;
            window.Closed += (_, _) =>
            {
                if (window.NextProject is { } selection)
                    application.Dispatcher.InvokeAsync(() => ShowBench(selection.Choice));
                else application.Shutdown();
            };
            if (input != null) model.OpenDropped(input);
            window.Show();
            if (project == null) return;
            try { library.Register(project, opened: true); }
            catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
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
                if (!Path.GetFileName(args[0]).Equals(BenchProject.Manifest, StringComparison.OrdinalIgnoreCase))
                {
                    ShowBench(null, args[0]);
                    return;
                }
                try
                {
                    var project = BenchProject.Open(Path.GetDirectoryName(Path.GetFullPath(args[0]))!);
                    library.Register(project);
                    ShowBench(project);
                    return;
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    MessageBox.Show(e.Message, "프로젝트를 열지 못했습니다");
                }
            }
            if (args.Length == 0 && !previousInterrupted)
            {
                BenchProject? latest = null;
                try
                {
                    if (library.AutoOpen && library.LastOpened() is { } last) latest = library.Resolve(last);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException)
                {
                    MessageBox.Show(e.Message, "이전 프로젝트를 열지 못했습니다");
                }
                if (latest != null) { ShowBench(latest); return; }
            }
            var dialog = new ProjectDialog(home, samples);
            if (dialog.ShowDialog() == true) ShowBench(dialog.Choice);
            else application.Shutdown();
        };
        application.Run();
        if (marked)
        {
            try { File.Delete(marker); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* Next start shows the picker. */ }
        }
    }
}
