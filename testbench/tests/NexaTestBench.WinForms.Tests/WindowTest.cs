using System.Diagnostics;
using System.Runtime.ExceptionServices;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.WinForms.Tests;

/// <summary>화면 밖에 띄운 창으로 시험할 때 쓰는 도구.</summary>
internal static class WindowTest
{
    public static void OnWindow(Action<MainWindow> test, string? linkFile = null, Func<LinkSetup, ILinkConnection>? open = null) => OnStaThread(() =>
    {
        using var window = new MainWindow(Path.Combine(AppContext.BaseDirectory, "profiles"), linkFile ?? LinkFile(), open: open ?? (_ => new FakeLink()));
        Show(window);
        Explained(window, () => test(window));
    });

    /// <summary>시험이 실패하면 그때의 창 상태를 메시지에 적는다. 가끔만 실패하는 시험의 원인을 찾기 위해서다.</summary>
    public static void Explained(MainWindow window, Action test)
    {
        try
        {
            test();
        }
        catch (Exception error)
        {
            string state = window.IsDisposed ? "닫힌 창" : $"창 {window.Bounds} {window.WindowState} {window.DeviceDpi}dpi, 결과 화면 {window.Results.Bounds} {window.Results.DeviceDpi}dpi, 안내 '{window.NoticeText}'";
            throw new InvalidOperationException($"{error.Message}\n{state}\n모니터 {string.Join(", ", Screen.AllScreens.Select(screen => screen.Bounds))}", error);
        }
    }

    public static void Show(Form window)
    {
        (window.StartPosition, window.Location, window.ShowInTaskbar) = (FormStartPosition.Manual, new Point(-8000, -8000), false);
        window.Show();
        Application.DoEvents();
    }

    public static void OnStaThread(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            // DoEvents가 끝날 때마다 지워지지 않게 직접 넣는다. 실제 창은 메시지를 돌리는 동안 늘 있다.
            WindowsFormsSynchronizationContext.AutoInstall = false;
            SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
            try { test(); }
            catch (Exception error) { failure = error; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) ExceptionDispatchInfo.Throw(failure);
    }

    /// <summary>창이 누른 키를 쓰면 true.</summary>
    /// <param name="repeated">누르고 있어서 되풀이된 키.</param>
    public static bool Press(Form window, Keys key, bool repeated = false)
    {
        var message = new Message { HWnd = window.Handle, Msg = 0x0100, WParam = (nint)key, LParam = repeated ? 1 << 30 : 0 };
        return (bool)typeof(MainWindow).GetMethod("ProcessCmdKey", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(window, [message, key])!;
    }

    public static void PressIn(Control control, Keys key) =>
        typeof(Control).GetMethod("OnKeyDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .Invoke(control, [new KeyEventArgs(key)]);

    public static T Find<T>(Control root) where T : Control => All<T>(root).First();

    public static IEnumerable<T> All<T>(Control root) where T : Control
    {
        var waiting = new Queue<Control>([root]);
        while (waiting.TryDequeue(out Control? control))
        {
            if (control is T found) yield return found;
            foreach (Control child in control.Controls) waiting.Enqueue(child);
        }
    }

    public static string Temporary(string json)
    {
        string path = Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "profile.json");
        File.WriteAllText(path, json);
        return path;
    }

    /// <summary>창의 일을 처리하며 조건이 될 때까지 기다린다.</summary>
    public static void WaitFor(Func<bool> done, string what)
    {
        var watch = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"10초 안에 되지 않았습니다: {what}");
            Application.DoEvents();
            Thread.Sleep(5);
        }
    }

    public static string LinkFile() => Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "links.json");
}

/// <summary>통신하지 않고 시험이 정한 일만 알리는 연결.</summary>
internal sealed class FakeLink : ISignalLink
{
    public event Action<LinkStatus>? StatusChanged;
    public event Action<string>? Noted;
    public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;

    event Action<IReadOnlyList<string>>? ISignalLink.SignalsRead
    {
        add { }
        remove { }
    }

    public bool Closed { get; private set; }

    public void Report(ConnectionState state, string? reason = null)
    {
        StatusChanged?.Invoke(new(state, reason));
        Application.DoEvents();
    }

    public void Note(string text) => Noted?.Invoke(text);

    public void Signal(string name, bool on)
    {
        SignalsChanged?.Invoke(new Dictionary<string, bool> { [name] = on });
        Application.DoEvents();
    }

    public void Start() { }
    public Task SetAsync(string signal, bool on, CancellationToken cancellationToken) => Task.CompletedTask;
    public Task<bool> ReadAsync(string signal, CancellationToken cancellationToken) => Task.FromResult(false);

    public ValueTask DisposeAsync()
    {
        Closed = true;
        return ValueTask.CompletedTask;
    }
}
