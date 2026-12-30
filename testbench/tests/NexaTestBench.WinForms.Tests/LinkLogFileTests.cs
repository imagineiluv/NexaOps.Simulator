using System.Text;
using NexaFramework.Design.WinForms;
using NexaTestBench.Links;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>날마다 저절로 저장하는 연결 기록.</summary>
public sealed class LinkLogFileTests
{
    private static readonly DateTime Noon = new(2026, 12, 23, 12, 0, 0);

    [Fact]
    public void Lines_are_added_to_a_file_for_each_day()
    {
        var log = new LinkLogFile(Folder());
        log.Add(Entry(Noon, "처음, 줄"), "반송 CIM");
        Assert.Null(log.Flush());
        log.Add(Entry(Noon.AddHours(1), "둘째"), "반송 CIM");
        log.Add(Entry(Noon.AddDays(1), "다음 날"), "반송 CIM");
        Assert.Null(log.Flush());

        string[] files = [.. Directory.GetFiles(log.Folder).Order(StringComparer.Ordinal)];
        Assert.Equal(["연결기록-20261223.csv", "연결기록-20261224.csv"], files.Select(Path.GetFileName));
        Assert.Equal([0xEF, 0xBB, 0xBF], File.ReadAllBytes(files[0])[..3]);
        Assert.Equal(["시각,프로그램,연결,내용", "2026-12-23 12:00:00.000,반송 CIM,설비,\"처음, 줄\"", "2026-12-23 13:00:00.000,반송 CIM,설비,둘째"], File.ReadAllLines(files[0]));
        Assert.Equal(2, File.ReadAllLines(files[1]).Length);
    }

    [Fact]
    public void Lines_wait_while_another_program_holds_the_file()
    {
        var log = new LinkLogFile(Folder());
        log.Add(Entry(Noon, "하나"), "가");
        log.Flush();
        string file = Assert.Single(Directory.GetFiles(log.Folder));
        using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            log.Add(Entry(Noon, "둘"), "가");
            Assert.Contains("적지 못했습니다", log.Flush(), StringComparison.Ordinal);
            // 같은 까닭을 1초마다 다시 알리지 않는다.
            Assert.Null(log.Flush());
        }

        Assert.Null(log.Flush());
        Assert.Equal(3, File.ReadAllLines(file).Length);
    }

    [Fact]
    public void A_day_stops_at_its_limit_and_old_files_of_ours_are_dropped()
    {
        string folder = Folder();
        Directory.CreateDirectory(folder);
        string[] stay = ["연결기록-20261123.csv", "연결기록-메모.csv", "다른파일-20200101.csv"];
        foreach (string name in stay.Append("연결기록-20261122.csv")) File.WriteAllText(Path.Combine(folder, name), "x");
        var log = new LinkLogFile(folder) { MaximumBytes = 10 };
        log.DropOld(Noon);
        Assert.Equal(stay.Order(StringComparer.Ordinal), Directory.GetFiles(folder).Select(Path.GetFileName).Order(StringComparer.Ordinal));

        log.Add(Entry(Noon, "하나"), "가");
        Assert.Null(log.Flush());
        log.Add(Entry(Noon, "둘"), "가");
        Assert.Contains("더 적지 않습니다", log.Flush(), StringComparison.Ordinal);
        Assert.Equal(2, File.ReadAllLines(Path.Combine(folder, "연결기록-20261223.csv")).Length);
    }

    [Fact]
    public void The_window_keeps_the_log_after_it_is_closed()
    {
        string link = LinkFile(), folder = Path.Combine(Path.GetDirectoryName(link)!, "logs");
        string? opened = null;
        OnWindow(window =>
        {
            window.OpenFile = path => opened = path;
            window.ShowTab("link");
            LinkItem item = window.Desk.ItemsOf(window.Plan!.Profile, window.Plan.Mode).First(each => each.Setup.Role != Core.LinkRole.None);
            window.Desk.Note(item, "기록할 일");
            All<ButtonWidget>(window).Single(button => button.Visible && button.Text == "기록 폴더 열기").PerformClick();
            Assert.Contains("기록할 일", Kept(), StringComparison.Ordinal);
            window.Desk.Note(item, "닫기 직전의 일");
            window.Close();
        }, link);
        Assert.Equal(folder, opened);
        Assert.Contains("닫기 직전의 일", Kept(), StringComparison.Ordinal);

        string Kept() => File.ReadAllText(Assert.Single(Directory.GetFiles(folder)), Encoding.UTF8);
    }

    private static string Folder() => Path.Combine(Directory.CreateTempSubdirectory("scenario-log-").FullName, "logs");

    private static LinkLogEntry Entry(DateTime at, string text) => new(at, "id", "설비", text);
}
