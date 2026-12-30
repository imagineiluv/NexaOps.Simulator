using NexaFramework.Design.WinForms;
using Xunit;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

public sealed class WindowMemoryTests
{
    private static readonly string Bundled = Path.Combine(AppContext.BaseDirectory, "profiles", "indexer.json");

    [Fact]
    public void The_theme_program_and_mode_are_the_same_next_time()
    {
        string file = LinkFile();
        string program = string.Empty, mode = string.Empty;
        OnWindow(window =>
        {
            var programs = Find<SelectWidget>(window);
            programs.SelectedIndex = programs.Items.Count - 1;
            var modes = Find<SegmentedControlWidget>(window);
            modes.SelectedValue = modes.Items[^1].Value;
            All<ButtonWidget>(window).Single(button => button.Text == "다크 테마").PerformClick();
            (program, mode) = (window.Plan!.Profile.Id, window.Plan.Mode.Id);
        }, file);
        OnWindow(window =>
        {
            Assert.Equal((program, mode), (window.Plan!.Profile.Id, window.Plan.Mode.Id));
            Assert.Contains(All<ButtonWidget>(window), button => button.Text == "라이트 테마");
            Assert.Equal(string.Empty, window.NoticeText);
        }, file);
    }

    [Fact]
    public void An_opened_profile_is_opened_again_until_its_file_is_gone()
    {
        (string file, string path) = (LinkFile(), Temporary(File.ReadAllText(Bundled) + "\n"));
        OnWindow(window => Assert.True(window.OpenProfile(path)), file);
        OnWindow(window =>
        {
            Assert.EndsWith("\n", window.Plan!.Profile.Written, StringComparison.Ordinal);
            // 함께 설치된 프로필 대신 쓰므로 알린다.
            Assert.Contains(path, window.NoticeText, StringComparison.Ordinal);
        }, file);
        File.Delete(path);
        OnWindow(window => Assert.StartsWith("지난번에 연 프로필이 없어졌습니다.", window.NoticeText, StringComparison.Ordinal), file);
        OnWindow(window => Assert.Equal(string.Empty, window.NoticeText), file);
    }

    [Fact]
    public void Opening_the_bundled_file_goes_back_to_it()
    {
        (string file, string path) = (LinkFile(), Temporary(File.ReadAllText(Bundled) + "\n"));
        OnWindow(window =>
        {
            Assert.True(window.OpenProfile(path));
            Assert.True(window.OpenProfile(Bundled));
        }, file);
        OnWindow(window => Assert.Equal(string.Empty, window.NoticeText), file);
    }

    [Fact]
    public void A_broken_memory_starts_like_the_first_time()
    {
        string file = LinkFile();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "window.json"), "{ \"Modes\": null, \"Opened\": null, \"Place\": [1] }");
        OnWindow(window => Assert.NotNull(window.Plan), file);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(file)!, "window.json"), "{");
        OnWindow(window => Assert.NotNull(window.Plan), file);
    }

    [Fact]
    public void A_place_off_every_screen_is_not_used()
    {
        Rectangle room = Screen.PrimaryScreen!.WorkingArea;
        Assert.Null(new WindowMemory { Place = [-9000, -9000, 1200, 800] }.VisiblePlace());
        Assert.Null(new WindowMemory { Place = [1, 2, 3] }.VisiblePlace());
        Assert.Equal(new Rectangle(room.X + 10, room.Y + 10, 1200, 800), new WindowMemory { Place = [room.X + 10, room.Y + 10, 1200, 800] }.VisiblePlace());
    }

    [Fact]
    public void A_profile_dropped_on_the_window_opens() => OnWindow(window =>
    {
        string path = Temporary(File.ReadAllText(Bundled) + "\n");
        Assert.Equal(DragDropEffects.Copy, Drop("OnDragEnter", path));
        Drop("OnDragDrop", path);
        Assert.EndsWith("\n", window.Plan!.Profile.Written, StringComparison.Ordinal);
        Assert.Equal(DragDropEffects.None, Drop("OnDragEnter", @"C:\사진.png"));

        DragDropEffects Drop(string method, string file)
        {
            var e = new DragEventArgs(new DataObject(DataFormats.FileDrop, new[] { file }), 0, 0, 0, DragDropEffects.Copy, DragDropEffects.None);
            typeof(MainWindow).GetMethod(method, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(window, [e]);
            return e.Effect;
        }
    });
}
