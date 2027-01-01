using System;
using System.Reflection;
using System.IO;
using System.Linq;
using NexaEmulator.Configuration;
using System.Windows;
using System.Windows.Threading;
using NexaFramework.Design.Wpf;

// 파일 속성의 "파일 설명". 작업 관리자, 작업 표시줄 메뉴, 방화벽 물음이 이 이름을 보인다.
[assembly: AssemblyTitle("NexaEmulator")]

namespace NexaEmulator.Desktop
{
    public partial class App : Application
    {
        /// <summary>Null means the existing positional/no-argument runtime launch. Any option-style invocation
        /// must be the explicit offline editor command; malformed options never fall back to remembered settings.</summary>
        internal static string? OfflineSettingsPath(string[] args)
        {
            if (!args.Any(arg => arg.StartsWith("-", StringComparison.Ordinal))) return null;
            if (args.Length != 2 || args[0] != "--edit-only")
                throw new ArgumentException("Usage: NexaEmulator.exe --edit-only <absolute emulator.yaml>");
            string path = args[1];
            // Path.IsPathRooted alone also accepts Windows drive-relative paths and UNC shares.
            if (path.Length < 3 || !char.IsLetter(path[0]) || path[1] != ':' || (path[2] != '\\' && path[2] != '/'))
                throw new ArgumentException("The offline editor requires an absolute local drive YAML file.");
            try { path = Path.GetFullPath(path); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            { throw new ArgumentException("Invalid offline settings path.", ex); }
            if (!EmulatorSettings.IsSettingsFile(path) || !File.Exists(path))
                throw new ArgumentException("The offline settings YAML file must exist.");
            return path;
        }

        internal static Window CreateInitialWindow(string[] args)
        {
            var path = OfflineSettingsPath(args);
            // Never construct MainWindow in offline mode: it automatically opens the host, logs,
            // remembered profile and startup workflows when loaded.
            return path is null ? (Window)new MainWindow() : new SettingsWindow(path, offline: true);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            try
            {
                using var splash = Nexa.Startup.StartupImage.Show("NexaEmulator");
                MainWindow = CreateInitialWindow(e.Args);
                if (MainWindow is SettingsWindow) ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWindow.Show();
            }
            catch (Exception ex)
            {
                // There is no StartupUri fallback. Invalid offline arguments cannot start runtime.
                MessageBox.Show(ex.Message, "NexaEmulator startup", MessageBoxButton.OK, MessageBoxImage.Error);
                Shutdown(1);
            }
        }

        /// <summary>화면 처리 중 예외로 프로그램이 꺼지지 않게 알리고 계속한다(장치는 계속 돈다).</summary>
        private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            e.Handled = true;
            if (MainWindow is { IsVisible: true })
            {
                try
                {
                    new WindowDialogs().Ask(Questions.Crash(e.Exception));
                    return;
                }
                catch (Exception)
                {
                    // 테마나 창이 잘못되어 난 예외면 우리 창도 뜨지 않는다. 아래의 Windows 창으로 알린다.
                }
            }

            MessageBox.Show(e.Exception.ToString(), "처리하지 못한 오류", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
