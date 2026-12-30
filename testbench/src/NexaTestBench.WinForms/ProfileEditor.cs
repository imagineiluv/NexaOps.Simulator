using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>프로필을 고치는 창. 고칠 곳이 남으면 저장하지 않고 초안으로만 남긴다.</summary>
internal sealed partial class ProfileEditor : Form
{
    private const string NewSlot = "_new.json", SampleName = "sample-minimal.json";

    private readonly string _draftFolder, _bundledFolder;
    private readonly Profile _opened;
    private readonly string? _openedPath;
    private readonly Func<string, bool> _isTaken;
    private readonly ThemeController _theme;
    private readonly System.Windows.Forms.Timer _keep = new() { Interval = 1000 };

    private readonly StatusTextWidget _name = new() { Font = MainWindow.StrongFont, AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly StatusTextWidget _wrong = new() { AutoSize = false, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly NoticeLabelWidget _notice = new() { Dock = DockStyle.Top, Dismissible = true, Visible = false, AccessibleName = "안내" };
    private readonly PickList _nav = new("고칠 것") { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly PickList _items = new("목록") { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly EditorFields _fields = new();
    private readonly ScrollViewportWidget _scroll = new() { Dock = DockStyle.Fill, AllowedScrollBars = ScrollBars.Vertical };
    private readonly ScaledSplitter _right = new() { Size = new Size(960, 640), Dock = DockStyle.Fill, SplitterWidth = 3, LeastPanel1 = 420, LeastPanel2 = 360, SplitRatio = 0.48 };
    private readonly ButtonWidget _undo, _redo, _discard, _next, _add, _copy, _up, _down, _remove;

    private ProfileDraft _draft;
    private ProfileDraft _origin;
    private string _originId;
    private string? _path;
    private string _slot;
    private IReadOnlyList<DraftProblem> _problems = [];
    private int _problem;

    /// <param name="profile">고칠 프로필.</param>
    /// <param name="path">저장할 파일. 함께 설치된 프로필이라서 사본으로 저장해야 하면 null.</param>
    /// <param name="draftFolder">초안을 둘 폴더.</param>
    /// <param name="bundledFolder">함께 설치된 프로필의 폴더. 여기에는 저장하지 않는다.</param>
    /// <param name="isTaken">열려 있는 프로필이 이미 쓰는 id인지 알려 준다.</param>
    public ProfileEditor(Profile profile, string? path, string draftFolder, string bundledFolder, Func<string, bool> isTaken, ThemeMode mode)
    {
        (_opened, _openedPath, _draftFolder, _bundledFolder, _isTaken) = (profile, path, draftFolder, bundledFolder, isTaken);
        (_originId, _path, _slot) = (profile.Id, path, $"p-{Uri.EscapeDataString(profile.Id)}.json");
        _origin = ProfileDraft.Read(profile.Written)!;
        _draft = ProfileDraft.Read(profile.Written)!;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        (Text, Icon) = ("프로필 편집", MainWindow.AppIcon);
        Font = MainWindow.TextFont;
        ClientSize = new Size(1240, 780);
        MinimumSize = new Size(1100, 640);
        StartPosition = FormStartPosition.CenterParent;
        (ShowInTaskbar, MinimizeBox, KeyPreview) = (false, false, true);

        _undo = MainWindow.Command("되돌리기", () => Step(_draft.Undo), weight: ButtonWeight.Quiet);
        _redo = MainWindow.Command("다시 하기", () => Step(_draft.Redo), weight: ButtonWeight.Quiet);
        _discard = MainWindow.Command("초안 버리기", Discard, weight: ButtonWeight.Quiet);
        _next = MainWindow.Command("고칠 곳으로 가기", GoToProblem, weight: ButtonWeight.Large);
        _add = MainWindow.Command("추가", AddItem);
        _copy = MainWindow.Command("복제", CopyItem, weight: ButtonWeight.Soft);
        _up = MainWindow.Command("위로", () => MoveItem(-1), weight: ButtonWeight.Soft);
        _down = MainWindow.Command("아래로", () => MoveItem(1), weight: ButtonWeight.Soft);
        _remove = MainWindow.Command("삭제", RemoveItem, weight: ButtonWeight.Soft);
        ButtonWidget save = MainWindow.Command("저장", () => Save(elsewhere: false), weight: ButtonWeight.Large);
        save.Variant = ButtonVariant.Primary;
        Ask = card => card.Ask(this, _theme!.Profile, _theme.Mode);
        ChoosePath = ChooseFile;

        // 창이 좁아도 다섯 단추가 모두 보이게 폭을 똑같이 나눈다. 삭제는 잘못 누르지 않게 떼어 놓는다.
        ButtonWidget[] acts = [_add, _copy, _up, _down, _remove];
        var tools = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = acts.Length + 1, RowCount = 1, Margin = new Padding(12, 12, 8, 8) };
        tools.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        foreach (ButtonWidget act in acts)
        {
            if (act == _remove) tools.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 20));
            tools.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F / acts.Length));
            (act.Anchor, act.Margin) = (AnchorStyles.Left | AnchorStyles.Right, new Padding(0, 0, 4, 0));
            tools.Controls.Add(act, tools.ColumnStyles.Count - 1, 0);
        }

        var center = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2 };
        center.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        center.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
        center.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        center.Controls.Add(tools, 0, 0);
        center.Controls.Add(_items, 0, 1);
        _scroll.Content = _fields;
        // 칸이 글만큼 늘어나 스스로 스크롤하지 않으므로, 적는 줄이 가려지면 화면을 옮긴다.
        _fields.CaretMoved += place =>
        {
            Rectangle room = _scroll.RectangleToScreen(_scroll.ViewportBounds);
            int move = place.Top < room.Top ? place.Top - room.Top : Math.Max(0, place.Bottom - room.Bottom);
            if (move != 0) _scroll.ScrollOffset = new Point(_scroll.ScrollOffset.X, _scroll.ScrollOffset.Y + move);
        };
        _right.Panel1.Controls.Add(center);
        _right.Panel2.Controls.Add(_scroll);
        var body = new ScaledSplitter { Size = new Size(1240, 660), Dock = DockStyle.Fill, SplitterWidth = 3, LeastPanel1 = 240, SplitRatio = 0.27 };
        body.Panel1.Controls.Add(_nav);
        body.Panel2.Controls.Add(_right);

        Controls.Add(body);
        Controls.Add(_notice);
        Controls.Add(MainWindow.Band(DockStyle.Top, 56, ChromeEdge.Bottom, stretched: 0, _name, _undo, _redo, _discard,
            MainWindow.Command("새로 만들기", StartNew, weight: ButtonWeight.Quiet), MainWindow.Command("다른 이름으로 저장", () => Save(elsewhere: true), weight: ButtonWeight.Quiet)));
        Controls.Add(MainWindow.Band(DockStyle.Bottom, MainWindow.FootHeight, ChromeEdge.Top, stretched: 0, _wrong, _next, MainWindow.Command("닫기", Close, weight: ButtonWeight.Large), save));
        _name.Anchor = _wrong.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        ResumeLayout(performLayout: true);

        _theme = new ThemeController(this, mode) { Profile = WidgetThemeProfiles.IndustrialPrecision };
        _nav.Picked += row => Pick(row, -1);
        _items.Picked += row => Pick(_page, row);
        _keep.Tick += (_, _) => KeepDraft();
        Continue();
        Pick(0, -1);
    }

    /// <summary>마지막으로 저장한 파일. 저장하지 않았으면 null.</summary>
    public string? SavedPath { get; private set; }

    /// <summary>저장하지 않은 내용을 초안으로 남겼는지 알려 준다.</summary>
    public bool LeftDraft { get; private set; }

    /// <summary>한 번도 저장하지 않은 새 프로필을 고치고 있는지 알려 준다.</summary>
    public bool IsNew => _slot == NewSlot;

    internal ProfileDraft Draft => _draft;
    internal EditorFields Fields => _fields;
    internal PickList Nav => _nav;
    internal PickList Items => _items;
    internal string NoticeText => _notice.Text;
    internal string ProblemText => _wrong.Text;

    /// <summary>묻는 창과 파일을 고르는 창. 시험에서는 바꿔 답한다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<QuestionCard, bool> Ask { get; set; }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    internal Func<string, string?> ChoosePath { get; set; }

    /// <summary>저장했으면 true.</summary>
    internal bool Save(bool elsewhere)
    {
        if (!_fields.CommitAll()) return false;
        ShowState();
        if (_problems.Count > 0)
        {
            _problem = 0;
            GoToProblem();
            Tell($"고칠 곳이 {_problems.Count}개 남아 저장하지 않았습니다. 지금까지 고친 것은 초안으로 남습니다.", VisualTone.Warning);
            return false;
        }

        // id를 바꾸면 다른 프로필이다. 있던 파일을 덮어쓰지 않는다.
        string id = ProfileDraft.TextOf(_draft.Root, "id")!;
        string? path = elsewhere || id != _originId ? null : _path;
        if (path is null)
        {
            path = ChoosePath($"{id}.scenario.json");
            if (path is null) return false;
            if (string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)), Path.GetFullPath(_bundledFolder).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
            {
                Tell("함께 설치된 프로필의 폴더에는 저장할 수 없습니다. 프로그램을 새로 설치하면 지워집니다. 다른 폴더를 고르세요.", VisualTone.Warning);
                return false;
            }
        }
        else if (IsChangedOutside(path))
        {
            using var card = new QuestionCard("그 사이에 바뀐 파일을 덮어쓸까요?", "편집을 시작한 뒤에 다른 곳에서 이 파일을 고쳤습니다. 덮어쓰면 지금 파일은 이름 끝에 .bak을 붙여 남깁니다.", [new PropertyListItem("파일", path)], [], "덮어쓰기");
            if (!Ask(card)) return false;
        }

        if (ProfileFile.Save(path, _draft.Written) is string failed)
        {
            Tell($"저장하지 못했습니다. {failed}", VisualTone.Danger);
            return false;
        }

        Forget();
        _draft.MarkSaved();
        _origin = ProfileDraft.Read(_draft.Written)!;
        (_originId, _path, SavedPath, _slot) = (id, path, path, $"p-{Uri.EscapeDataString(id)}.json");
        ShowState();
        Tell($"{Path.GetFileName(path)}에 저장했습니다. 창을 닫으면 이 프로필을 엽니다.", VisualTone.Success);
        return true;
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        switch (keyData)
        {
            case Keys.Control | Keys.S: Save(elsewhere: false); return true;
            case Keys.Control | Keys.Z: Step(_draft.Undo); return true;
            case Keys.Control | Keys.Y: Step(_draft.Redo); return true;
            default: return base.ProcessCmdKey(ref msg, keyData);
        }
    }

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        Rectangle room = Screen.FromControl(this).WorkingArea;
        if (!WindowMemory.IsVisible(Bounds)) return;
        MinimumSize = new Size(Math.Min(MinimumSize.Width, room.Width), Math.Min(MinimumSize.Height, room.Height));
        if (Width > room.Width || Height > room.Height) Bounds = new Rectangle(room.Location, new Size(Math.Min(Width, room.Width), Math.Min(Height, room.Height)));
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // 적다 만 칸을 받을 수 없으면 그 칸의 글은 버리고 나머지를 남긴다.
        _fields.CommitAll();
        KeepDraft();
        LeftDraft = _draft.IsChanged;
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _keep.Dispose();
            _theme?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>지난번에 저장하지 않은 초안이 있으면 이어서 고친다.</summary>
    private void Continue()
    {
        string path = Path.Combine(_draftFolder, _slot);
        if (ReadDraft(path) is not ProfileDraft left) return;
        left.CompareWith(_origin);
        if (!left.IsChanged) return;
        _draft = left;
        Tell($"{File.GetLastWriteTime(path).ToString("M월 d일 H시 m분", CultureInfo.InvariantCulture)}까지 고치던 초안을 이어서 엽니다. 처음부터 하려면 초안 버리기를 누르세요.", VisualTone.Info);
    }

    private static ProfileDraft? ReadDraft(string path)
    {
        try
        {
            return File.Exists(path) ? ProfileDraft.Read(File.ReadAllText(path)) : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>저장하지 않은 내용을 초안으로 적는다. 저장한 것과 같으면 초안을 지운다.</summary>
    internal void KeepDraft()
    {
        _keep.Stop();
        if (!_draft.IsChanged)
        {
            Forget();
            return;
        }

        try
        {
            Directory.CreateDirectory(_draftFolder);
            string path = Path.Combine(_draftFolder, _slot);
            File.WriteAllText(path + ".new", _draft.Written);
            File.Move(path + ".new", path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Tell($"초안을 남기지 못했습니다. 닫기 전에 저장하세요. {error.Message}", VisualTone.Danger);
        }
    }

    private void Forget()
    {
        _keep.Stop();
        string path = Path.Combine(_draftFolder, _slot);
        if (!File.Exists(path)) return;
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // 다른 프로그램이 열어 두었다. 저장한 것과 같으면 다음에 이어서 열지 않는다.
        }
    }

    private void Discard()
    {
        if (IsNew)
        {
            using var card = new QuestionCard("새 프로필을 버릴까요?", "저장하지 않은 새 프로필을 지우고 처음에 고치던 프로필로 돌아갑니다. 되돌릴 수 없습니다.", [], [], "버리기") { IsDangerous = true };
            if (!Ask(card)) return;
            Forget();
            (_originId, _path, _slot) = (_opened.Id, _openedPath, $"p-{Uri.EscapeDataString(_opened.Id)}.json");
            _origin = ProfileDraft.Read(_opened.Written)!;
            _draft = ProfileDraft.Read(_opened.Written)!;
            Tell("새 프로필을 버렸습니다.", VisualTone.Info);
            Continue();
            (_page, _item) = (0, -1);
            Reload();
            return;
        }

        _draft.Replace(_origin);
        Tell("고친 것을 모두 버렸습니다. 되돌리기를 누르면 살릴 수 있습니다.", VisualTone.Info);
        Reload();
    }

    /// <summary>예제나 지금 프로필의 사본에서 새 프로필을 시작한다.</summary>
    internal void StartNew()
    {
        if (!_fields.CommitAll()) return;
        KeepDraft();
        ProfileDraft? left = ReadDraft(Path.Combine(_draftFolder, NewSlot));
        var starts = new List<(string Text, Func<ProfileDraft> Open)>
        {
            ("가장 짧은 예제에서 시작", () => ProfileDraft.Read(Sample())!),
            ($"{ProfileDraft.TextOf(_draft.Root, "name")}의 사본에서 시작", () => ProfileDraft.Read(_draft.Written)!),
        };
        if (left is not null && !IsNew) starts.Insert(0, ("저장하지 않은 새 프로필을 이어서", () => left));
        var from = new SelectWidget { MouseWheelBehavior = MouseWheelBehavior.Never };
        from.Items.AddRange([.. starts.Select(start => start.Text)]);
        from.SelectedIndex = 0;
        string? note = left is null ? null : "저장하지 않은 새 프로필이 하나 있습니다. 다른 것에서 시작하면 그 초안은 지워집니다.";
        using (var card = new QuestionCard("새 프로필을 무엇에서 시작할까요?", note, [], [], "시작", new InputField("시작할 것", from)))
            if (!Ask(card)) return;

        ProfileDraft fresh = starts[from.SelectedIndex].Open();
        bool continued = ReferenceEquals(fresh, left);
        (_origin, _draft, _path, _slot) = (ProfileDraft.Read(fresh.Written)!, fresh, null, NewSlot);
        if (!continued)
        {
            string stem = ProfileDraft.TextOf(fresh.Root, "id") ?? "profile", id = stem;
            for (int number = 2; _isTaken(id); number++) id = $"{stem}-{number}";
            fresh.Root["id"] = id;
            fresh.Root["name"] = "새 프로필";
        }

        // 저장하기 전까지는 어떤 파일도 가리키지 않고, 아무것도 고치지 않아도 초안으로 남는다.
        _originId = string.Empty;
        _draft.CompareWith(ProfileDraft.Read("{}")!);
        Tell("새 프로필입니다. 저장할 때 파일을 고릅니다.", VisualTone.Info);
        KeepDraft();
        (_page, _item) = (0, -1);
        Reload();
    }

    private static string Sample()
    {
        using Stream stream = typeof(ProfileEditor).Assembly.GetManifestResourceStream(SampleName)!;
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private bool IsChangedOutside(string path)
    {
        try
        {
            return File.Exists(path) && !(JsonNode.Parse(File.ReadAllText(path)) is JsonObject now && JsonNode.DeepEquals(now, _origin.Root));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return true;
        }
    }

    private string? ChooseFile(string name)
    {
        using var dialog = new SaveFileDialog { Title = "프로필 저장", Filter = MainWindow.FileFilter, FileName = name };
        return dialog.ShowDialog(this) == DialogResult.OK ? dialog.FileName : null;
    }

    private void Step(Func<bool> move)
    {
        if (_fields.CommitAll() && move()) Reload();
    }

    private void Tell(string text, VisualTone tone)
    {
        _notice.Report(text, tone);
        _notice.Height = _notice.Font.Height + LogicalToDeviceUnits(16);
    }
}
