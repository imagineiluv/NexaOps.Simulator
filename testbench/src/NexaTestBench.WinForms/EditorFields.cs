using NexaFramework.Design;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>고른 것의 입력 칸. 짧은 칸은 둘씩, 긴 칸은 하나씩 놓는다.</summary>
/// <remarks>
/// 입력 칸을 새로 만드는 데 하나에 20ms쯤 걸려, 단계를 옮겨 다닐 때마다 모두 만들면 느리다.
/// 한 번 만든 칸은 버리지 않고 숨겨 두었다가, 모양이 같으면 자리와 값, 할 일만 바꿔 다시 쓴다.
/// </remarks>
internal sealed class EditorFields : DetailPanel
{
    private const int Gap = 12, LineHeight = 20, CheckHeight = 30;

    private readonly StatusTextWidget _title = Heading();
    private readonly StatusTextWidget _wrong = new() { Tone = VisualTone.Danger, Font = MainWindow.TextFont, Visible = false };
    private readonly TableLayoutPanel _grid = new() { AutoSize = true, ColumnCount = 2 };
    private readonly List<Slot> _slots = [];
    private readonly Dictionary<string, InputField> _fields = [];
    private readonly Dictionary<string, CheckWidget> _checks = [];
    private readonly Dictionary<string, Func<string?>> _commits = [];
    private readonly Dictionary<string, string> _refused = [];
    private SizeF _scale = new(1, 1);
    private bool _halfOpen, _placing;
    private int _next, _rows;

    public EditorFields()
    {
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        _grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
        Add(_title, 12);
        Add(_wrong, 12);
        Add(_grid, 0);
        EndStack();
    }

    /// <summary>여러 줄 칸에서 글을 적는 자리가 바뀌었을 때, 그 줄이 있는 곳을 화면 좌표로 알린다.</summary>
    public event Action<Rectangle>? CaretMoved;

    internal InputField Field(string key) => _fields[key];

    /// <summary>지금 고치고 있는 칸. 이 창의 다른 곳에 있으면 null.</summary>
    public string? FocusedKey => _fields.FirstOrDefault(item => item.Value.ContainsFocus).Key ?? _checks.FirstOrDefault(item => item.Value.Focused).Key;

    /// <summary>칸을 처음부터 다시 놓기 시작한다. <see cref="End"/>까지는 값이 바뀌어도 알리지 않는다.</summary>
    public void Begin(string title)
    {
        SuspendLayout();
        _grid.SuspendLayout();
        _placing = true;
        _fields.Clear();
        _checks.Clear();
        _commits.Clear();
        _refused.Clear();
        foreach (Slot slot in _slots) slot.Used = false;
        (_next, _rows, _halfOpen) = (0, 0, false);
        Wrap(_title, title);
    }

    public void End()
    {
        foreach (Slot slot in _slots)
        {
            slot.Control.Visible = slot.Used;
            if (!slot.Used && slot.Control is StatusTextWidget note) Unwrap(note);
        }

        _placing = false;
        _grid.ResumeLayout(performLayout: true);
        ResumeLayout(performLayout: true);
    }

    /// <summary>치는 대로 바뀌는 글.</summary>
    public void Typed(string key, string label, string? value, Action<string> change, bool half = false, int lines = 1)
    {
        half = half && FitsHalf(label, value);
        Slot slot = Take($"글|{label}|{lines}|{half}", half, slot =>
        {
            TextFieldWidget text = Box(lines);
            text.TextChanged += (_, _) => { if (!_placing) slot.Change(text.Text); };
            return Written(label, text, lines);
        });
        Fill(slot, key, value);
        slot.Change = change;
    }

    /// <summary>다 적고 칸을 떠날 때 바뀌는 글. 받을 수 없으면 까닭을 보이고 지금 값을 그대로 둔다.</summary>
    /// <param name="apply">글을 받아 적용하고, 받을 수 없으면 까닭을 돌려준다.</param>
    public void Settled(string key, string label, string? value, Func<string, string?> apply, bool half = false, int lines = 1)
    {
        half = half && FitsHalf(label, value);
        Slot slot = Take($"떠날 때|{label}|{lines}|{half}", half, slot =>
        {
            TextFieldWidget text = Box(lines);
            text.AcceptsReturn = lines > 1;
            text.Leave += (_, _) => { if (!_placing) slot.Commit(); };
            text.KeyDown += (_, e) => { if (e.KeyCode == Keys.Enter && lines == 1) slot.Commit(); };
            return Written(label, text, lines);
        });
        InputField field = Fill(slot, key, value);
        string settled = field.Value;
        slot.Commit = () =>
        {
            if (field.Value == settled) return _refused.GetValueOrDefault(key);
            settled = field.Value;
            // 적용하면서 고칠 곳을 이 칸에 보일 수 있으므로, 지난 까닭은 그 전에 지운다.
            _refused.Remove(key);
            field.Error = string.Empty;
            if (apply(settled) is not string refused) return null;
            _refused[key] = field.Error = refused;
            return refused;
        };
        _commits[key] = slot.Commit;
    }

    /// <summary>하나를 고른다. 지금 값이 고를 것에 없으면 지우지 않고 함께 보인다.</summary>
    public void Choice(string key, string label, IReadOnlyList<(string Value, string Text)> options, string? value, Action<string> change, bool half = false)
    {
        string now = value ?? string.Empty;
        half = half && FitsHalf(label);
        List<(string Value, string Text)> all = [.. options];
        if (all.All(option => option.Value != now)) all.Add((now, now.Length == 0 ? "고르세요" : $"{now} (없는 이름)"));
        Slot slot = Take($"고르기|{label}|{half}", half, slot =>
        {
            var select = new SelectWidget { MouseWheelBehavior = MouseWheelBehavior.Never };
            select.SelectedIndexChanged += (_, _) => { if (!_placing && select.SelectedIndex >= 0) slot.Change(slot.Values[select.SelectedIndex]); };
            slot.Select = select;
            return new InputField(label, select);
        });
        string[] texts = [.. all.Select(option => option.Text)];
        if (!slot.Select!.Items.Cast<object>().Select(item => item.ToString()).SequenceEqual(texts))
        {
            slot.Select.Items.Clear();
            slot.Select.Items.AddRange(texts);
        }

        slot.Values = [.. all.Select(option => option.Value)];
        slot.Select.SelectedIndex = Array.IndexOf(slot.Values, now);
        slot.Change = change;
        _fields[key] = (InputField)slot.Control;
    }

    public void Check(string key, string text, bool value, Action<bool> change)
    {
        Slot slot = Take($"켜기|{text}", half: false, slot =>
        {
            var made = new CheckWidget { Text = text, Font = MainWindow.TextFont, AutoSize = true };
            made.CheckedChanged += (_, _) => { if (!_placing) slot.Turn(string.Empty, made.Checked); };
            return made;
        });
        var check = (CheckWidget)slot.Control;
        check.Checked = value;
        slot.Turn = (_, on) => change(on);
        _checks[key] = check;
    }

    /// <summary>여럿을 고른다. 이미 적힌 것의 순서는 그대로 두고 새로 켠 것은 뒤에 붙인다.</summary>
    public void Checks(string key, string label, IReadOnlyList<(string Value, string Text)> options, IReadOnlyList<string> on, Action<IReadOnlyList<string>> change)
    {
        // 지금 적힌 이름이 고를 것에 없으면 보여야 끌 수 있다.
        List<(string Value, string Text)> all = [.. options, .. on.Where(value => options.All(option => option.Value != value)).Select(value => (value, $"{value} (없는 이름)"))];
        Slot slot = Take($"여럿|{label}|{string.Join('|', all)}", half: false, slot =>
        {
            var board = new TableLayoutPanel { ColumnCount = 2, RowCount = Math.Max(1, (all.Count + 1) / 2) };
            board.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            board.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int row = 0; row < board.RowCount; row++) board.RowStyles.Add(new RowStyle(SizeType.Percent, 100F / board.RowCount));
            foreach ((string value, string text) in all)
            {
                var check = new CheckWidget { Text = text, Font = MainWindow.TextFont, Dock = DockStyle.Fill, Margin = Padding.Empty, AutoEllipsis = true, Tag = value };
                check.CheckedChanged += (_, _) => { if (!_placing) slot.Turn(value, check.Checked); };
                board.Controls.Add(check);
            }

            slot.Board = board;
            return new InputField(label, board, board.RowCount * CheckHeight);
        });
        foreach (CheckWidget check in slot.Board!.Controls) check.Checked = on.Contains((string)check.Tag!);
        List<string> now = [.. on];
        slot.Turn = (value, isOn) =>
        {
            now.Remove(value);
            if (isOn) now.Add(value);
            change([.. now]);
        };
        _fields[key] = (InputField)slot.Control;
    }

    public void Note(string text) => Wrap((StatusTextWidget)Take("안내", half: false, _ => Quiet(MainWindow.TextFont)).Control, text);

    /// <summary>칸마다 고칠 것을 보인다. 놓인 칸이 없는 것은 맨 위에 모아 보인다.</summary>
    public void ShowErrors(IReadOnlyList<(string? Key, string Text)> errors)
    {
        foreach ((string key, InputField field) in _fields)
            field.Error = _refused.GetValueOrDefault(key) ?? errors.FirstOrDefault(error => error.Key == key).Text ?? string.Empty;
        string[] rest = [.. errors.Where(error => error.Key is null || !_fields.ContainsKey(error.Key)).Select(error => error.Text).Distinct()];
        _wrong.Visible = rest.Length > 0;
        Wrap(_wrong, string.Join('\n', rest));
    }

    /// <summary>적다 만 칸을 모두 적용한다. 받을 수 없는 칸이 있으면 그 칸으로 가고 false.</summary>
    public bool CommitAll()
    {
        foreach ((string key, Func<string?> commit) in _commits.ToArray())
            if (commit() is not null)
            {
                GoTo(key);
                return false;
            }

        return true;
    }

    public void GoTo(string? key)
    {
        if (key is not null && FocusedKey == key) return;
        if (key is not null && _checks.TryGetValue(key, out CheckWidget? check)) check.Focus();
        else if (key is null || !_fields.TryGetValue(key, out InputField? field)) SelectNextControl(null, forward: true, tabStopOnly: true, nested: true, wrap: false);
        else field.SelectNextControl(null, forward: true, tabStopOnly: true, nested: true, wrap: false);
    }

    /// <summary>한 줄에 하나씩 적은 목록. 빈 줄은 세지 않는다.</summary>
    internal static IReadOnlyList<string> Split(string text) => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static TextFieldWidget Box(int lines) => new() { Multiline = lines > 1, AcceptsReturn = false, WordWrap = true };

    /// <summary>글을 적는 칸. 여러 줄이면 적어도 <paramref name="lines"/>줄이 보인다.</summary>
    private InputField Written(string label, TextFieldWidget text, int lines)
    {
        var field = new InputField(label, text, lines == 1 ? 36 : (lines * LineHeight) + 16);
        field.CaretMoved += place => CaretMoved?.Invoke(place);
        return field;
    }

    private InputField Fill(Slot slot, string key, string? value)
    {
        var field = (InputField)slot.Control;
        if (field.Value != (value ?? string.Empty)) field.Value = value ?? string.Empty;
        return _fields[key] = field;
    }

    /// <summary>이름과 적힌 값이 반쪽 칸에 다 들어가는지 본다. 넘치면 한 줄을 모두 쓴다.</summary>
    /// <remarks>참여자나 시험 방식처럼 프로필에 적은 이름이 붙으면 얼마나 길지 미리 알 수 없다. 적는 도중에는 칸을 옮기지 않는다.</remarks>
    private bool FitsHalf(string label, string? value = null)
    {
        using Graphics screen = Graphics.FromHwnd(IntPtr.Zero);
        int room = (_grid.Width / 2) - LogicalToDeviceUnits(Gap);
        // 테마가 정하는 입력 글꼴은 먼저 놓은 칸에서 안다.
        Font input = _slots.Where(slot => slot.Shape.StartsWith("글|", StringComparison.Ordinal)).Select(slot => ((InputField)slot.Control).InputFont).FirstOrDefault() ?? MainWindow.TextFont;
        return WidthOf(label, MainWindow.TextFont) <= room && (string.IsNullOrEmpty(value) || WidthOf(value, input) <= room - LogicalToDeviceUnits(Gap * 2));

        int WidthOf(string text, Font font) => LogicalToDeviceUnits((int)Math.Ceiling(TextRenderer.MeasureText(text, font).Width * 96 / screen.DpiX));
    }

    /// <summary>다음 자리에 칸을 놓는다. 쓰지 않는 칸 가운데 모양이 같은 것이 있으면 그것을 쓴다.</summary>
    private Slot Take(string shape, bool half, Func<Slot, Control> make)
    {
        bool second = half && _halfOpen;
        if (!second) _rows++;
        _halfOpen = half && !second;
        while (_grid.RowStyles.Count < _rows) _grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _grid.RowCount = _grid.RowStyles.Count;

        Slot? slot = _slots.Find(each => !each.Used && each.Shape == shape);
        if (slot is null)
        {
            slot = new Slot(shape);
            slot.Control = make(slot);
            slot.Control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            // 창이 배율에 맞춰 커진 뒤에 만든 칸은 저절로 커지지 않는다.
            if (_scale != new SizeF(1, 1)) slot.Control.Scale(_scale);
            _slots.Add(slot);
            _grid.Controls.Add(slot.Control);
            _grid.SetColumnSpan(slot.Control, half ? 1 : 2);
        }

        slot.Used = true;
        int gap = (int)Math.Round(Gap * _scale.Width);
        slot.Control.Margin = new Padding(0, 0, half && !second ? gap : 0, gap);
        slot.Control.TabIndex = _next++;
        _grid.SetCellPosition(slot.Control, new TableLayoutPanelCellPosition(second ? 1 : 0, _rows - 1));
        return slot;
    }

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, specified);
        _scale = new SizeF(_scale.Width * factor.Width, _scale.Height * factor.Height);
    }

    /// <summary>놓은 칸 하나와 지금 할 일. 칸을 다시 쓸 때 할 일만 바꾼다.</summary>
    private sealed class Slot(string shape)
    {
        public string Shape { get; } = shape;
        public bool Used { get; set; }
        public Control Control { get; set; } = null!;
        public SelectWidget? Select { get; set; }
        public TableLayoutPanel? Board { get; set; }
        public string[] Values { get; set; } = [];
        public Action<string> Change { get; set; } = _ => { };
        public Action<string, bool> Turn { get; set; } = (_, _) => { };
        public Func<string?> Commit { get; set; } = () => null;
    }
}
