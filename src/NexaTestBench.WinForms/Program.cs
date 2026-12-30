using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

internal static class Program
{
    private const string Title = "NexaTestBench";

    /// <summary>프로필 파일을 적어 실행하면 그 프로필을 열어 시작한다.</summary>
    [STAThread]
    private static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        Application.SetDefaultFont(MainWindow.TextFont);
        // 이름을 바꾸기 전의 버전과 같은 폴더에 저장하므로, 둘이 함께 켜지지 않게 그때의 이름을 쓴다.
        using var single = new SingleInstance("NexaScenarioTester");
        if (!single.IsFirst)
        {
            if (args.Length > 0)
                MessageBox.Show("테스터가 이미 켜져 있어 프로필을 열지 않았습니다. 켜져 있는 창에서 프로필 열기를 누르거나 파일을 끌어다 놓으세요.", Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
            single.CallFirst();
            return;
        }

        string data = TesterFolder.Current;
        var errors = new ErrorLog(Path.Combine(data, "errors"));
        MainWindow? window = null;
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Tell(e.Exception, ending: false);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Tell(e.ExceptionObject as Exception ?? new InvalidOperationException($"{e.ExceptionObject}"), ending: true);
        TaskScheduler.UnobservedTaskException += (_, e) => errors.Write(e.Exception, SignalsOn());

        using (StartupImage.Open())
        window = new MainWindow(Path.Combine(AppContext.BaseDirectory, "profiles"), Path.Combine(data, "links.json"), args.FirstOrDefault())
        {
            Failed = error => errors.Write(error, SignalsOn()),
        };
        single.Listen(() =>
        {
            if (window is { IsHandleCreated: true, IsDisposed: false }) window.BeginInvoke(window.ComeForward);
        });
        Application.Run(window);

        void Tell(Exception error, bool ending)
        {
            // 화면을 건드리지 않고 파일에만 적는다. 다른 스레드에서 난 오류일 수 있다.
            window?.KeepLog();
            if (errors.Tell(error, SignalsOn(), ending) is string text) MessageBox.Show(text, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        // 오류가 난 스레드에서 읽으므로 목록이 바뀌는 중일 수 있다.
        IReadOnlyList<string> SignalsOn()
        {
            try { return window?.SignalsOn ?? []; }
            catch (InvalidOperationException) { return []; }
        }
    }
}
