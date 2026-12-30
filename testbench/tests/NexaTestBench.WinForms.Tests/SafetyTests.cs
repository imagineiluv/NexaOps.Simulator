using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>두 번 실행했을 때와 예상하지 못한 오류가 났을 때.</summary>
public sealed class SafetyTests
{
    [Fact]
    public void Only_the_first_tester_stays_and_a_later_one_calls_it()
    {
        string name = $"NexaTestBench-{Guid.NewGuid():N}";
        using var called = new ManualResetEventSlim();
        using (var first = new SingleInstance(name))
        {
            Assert.True(first.IsFirst);
            first.Listen(called.Set);
            using var second = new SingleInstance(name);
            Assert.False(second.IsFirst);
            second.CallFirst();
            Assert.True(called.Wait(TimeSpan.FromSeconds(10)));
        }

        using var next = new SingleInstance(name);
        Assert.True(next.IsFirst);
    }

    [Fact]
    public void A_called_window_comes_back_as_it_was_before_it_was_minimized() => OnWindow(window =>
    {
        window.WindowState = FormWindowState.Maximized;
        window.WindowState = FormWindowState.Minimized;
        window.ComeForward();
        Assert.Equal(FormWindowState.Maximized, window.WindowState);
    });

    [Fact]
    public void An_unexpected_error_is_kept_once_and_names_the_signals_left_on()
    {
        string folder = Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "errors");
        var log = new ErrorLog(folder);
        Exception error = Thrown();
        string text = log.Tell(error, ["B10", "B11"], ending: false)!;
        Assert.Contains("B10, B11", text, StringComparison.Ordinal);
        string file = Assert.Single(Directory.GetFiles(folder));
        Assert.Contains(file, text, StringComparison.Ordinal);
        string kept = File.ReadAllText(file);
        Assert.Contains(TesterVersion.Current, kept, StringComparison.Ordinal);
        Assert.Contains("B10, B11", kept, StringComparison.Ordinal);
        Assert.Contains(nameof(Thrown), kept, StringComparison.Ordinal);

        Assert.Null(log.Tell(error, [], ending: false));
        Assert.Single(Directory.GetFiles(folder));
        // 꺼지는 오류는 앞에서 본 것이라도 알린다.
        Assert.Contains("설비에서 직접", log.Tell(error, ["B10"], ending: true)!, StringComparison.Ordinal);
    }

    [Fact]
    public void An_error_that_cannot_be_written_is_still_told()
    {
        string file = Path.Combine(Directory.CreateTempSubdirectory("nexatestbench-").FullName, "errors");
        File.WriteAllText(file, string.Empty);
        Assert.Contains("파일로 남기지 못했습니다", new ErrorLog(file).Tell(Thrown(), [], ending: false)!, StringComparison.Ordinal);
    }

    [Fact]
    public void The_window_shows_the_version() => OnWindow(window => Assert.EndsWith(TesterVersion.Current, window.Text, StringComparison.Ordinal));

    private static Exception Thrown()
    {
        try { throw new InvalidOperationException("시험용 오류"); }
        catch (InvalidOperationException error) { return error; }
    }
}
