using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.WinForms;

/// <summary>테마, 프로그램, 시험 방식, 연 프로필, 창 자리를 기억하고, 끌어다 놓은 프로필과 시험 기록을 연다.</summary>
internal sealed partial class MainWindow
{
    private readonly WindowMemory _memory;
    private readonly string _profileFolder;

    /// <summary>지난번에 연 프로필을 다시 연다. 사람이 알아야 할 것을 돌려준다.</summary>
    private List<string> Reopen()
    {
        var told = new List<string>();
        foreach ((string id, string path) in _memory.Opened.ToArray())
        {
            if (!File.Exists(path))
            {
                _memory.Opened.Remove(id);
                _memory.Save();
                told.Add($"지난번에 연 프로필이 없어졌습니다. {path}");
                continue;
            }

            ProfileReadResult result = ProfileFile.Open(path);
            if (result.Profile is not Profile profile)
            {
                told.Add($"지난번에 연 프로필을 열지 못했습니다. {path}\n{result.Problems.FirstOrDefault()}");
                continue;
            }

            // 함께 설치된 프로필 대신 쓰는 것은 모르고 지나치면 안 된다.
            if (_profiles.FirstOrDefault(item => item.Id == profile.Id) is Profile bundled && bundled.Written != profile.Written)
                told.Add($"{Korean.Josa(profile.Name, "은", "는")} 지난번에 연 프로필을 씁니다. {path}");
            Keep(profile);
        }

        return told;
    }

    private void RememberOpened(Profile profile, string path)
    {
        string full = Path.GetFullPath(path);
        if (string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(_profileFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) _memory.Opened.Remove(profile.Id);
        else _memory.Opened[profile.Id] = full;
        RememberChoice();
    }

    private void RememberChoice()
    {
        TestMode mode = CurrentMode(out Profile profile);
        (_memory.Program, _memory.Modes[profile.Id]) = (profile.Id, mode.Id);
        _memory.Save();
    }

    private void RememberPlace()
    {
        Rectangle place = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (!WindowMemory.IsVisible(place)) return;
        (_memory.Place, _memory.Maximized) = ([place.X, place.Y, place.Width, place.Height], WindowState == FormWindowState.Maximized);
        _memory.Save();
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        // 배율이 크고 화면이 작으면 최소 크기도 화면보다 클 수 있다. 창이 화면 밖으로 나가지 않게 한다.
        Size screen = Screen.FromControl(this).WorkingArea.Size;
        if (WindowMemory.IsVisible(Bounds)) MinimumSize = new Size(Math.Min(MinimumSize.Width, screen.Width), Math.Min(MinimumSize.Height, screen.Height));
        if (_memory.VisiblePlace() is Rectangle place)
        {
            Bounds = place;
            if (_memory.Maximized) WindowState = FormWindowState.Maximized;
            return;
        }

        // 처음 크기보다 작은 모니터에서도 아래쪽 단추가 보이게 한다.
        Rectangle room = Screen.FromControl(this).WorkingArea;
        if (WindowMemory.IsVisible(Bounds) && (Width > room.Width || Height > room.Height))
            Bounds = new Rectangle(room.Location, new Size(Math.Min(Width, room.Width), Math.Min(Height, room.Height)));
    }

    protected override void OnDragEnter(DragEventArgs e)
    {
        base.OnDragEnter(e);
        e.Effect = _open.Enabled && FilesIn(e.Data).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
    }

    protected override void OnDragDrop(DragEventArgs e)
    {
        base.OnDragDrop(e);
        if (!_open.Enabled) return;
        // 하나라도 열지 못하면 그 까닭이 다음 파일에 지워지지 않게 멈춘다.
        foreach (string path in FilesIn(e.Data)) if (!OpenDropped(path)) return;
    }

    internal bool OpenDropped(string path) => RunBook.RecordIn(path) is null ? OpenProfile(path) : ImportRecord(path);

    private static string[] FilesIn(IDataObject? data) =>
        data?.GetData(DataFormats.FileDrop) is string[] paths ? [.. paths.Where(path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))] : [];
}
