using NexaFramework.Design;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>되돌릴 수 없는 일을 하기 전에 묻는 창. 처음 초점과 Enter, Esc는 모두 취소다.</summary>
internal sealed class QuestionCard : CardWidget, IModalCard, IInitialFocusProvider
{
    private const int CardWidth = 560, Inset = 24, Edge = 24;

    private readonly Body _body = new();
    private readonly ButtonWidget _accept, _cancel;
    private readonly IReadOnlyList<InputField> _choices;

    /// <summary>하지 않고 닫는 단추의 글. 묻는 것이 아니라 보이는 창이면 "닫기"로 적는다.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public string CancelText
    {
        get => _cancel.Text;
        set => _cancel.Text = value;
    }

    /// <summary>하고 나면 잃는 것이 있는 일인지 정한다. 실행하는 단추를 빨갛게 보인다.</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool IsDangerous
    {
        get => _accept.Variant == ButtonVariant.Danger;
        set => _accept.Variant = value ? ButtonVariant.Danger : ButtonVariant.Primary;
    }

    /// <param name="title">묻는 말.</param>
    /// <param name="note">꼭 알아야 할 것. 없으면 null.</param>
    /// <param name="facts">무엇을 하려는지 적은 목록.</param>
    /// <param name="checks">모두 켜야 실행할 수 있는 확인란.</param>
    /// <param name="accept">실행하는 단추의 글. 묻지 않고 알리기만 하면 null.</param>
    /// <param name="choices">고르는 칸.</param>
    public QuestionCard(string title, string? note, IReadOnlyList<PropertyListItem> facts, IReadOnlyList<string> checks, string? accept, params IReadOnlyList<InputField> choices)
    {
        (AccessibleName, AccessibleRole, Padding) = (title, AccessibleRole.Dialog, Padding.Empty);
        (Question, Facts, _choices) = (title, facts, choices);
        Checks = [.. checks.Select(text => new CheckWidget { Text = text, Font = MainWindow.TextFont, AutoSize = true })];
        _accept = MainWindow.Command(accept ?? string.Empty, () => { }, weight: ButtonWeight.Large);
        _cancel = MainWindow.Command(accept is null ? "닫기" : "취소", () => { }, weight: ButtonWeight.Large);
        _accept.Visible = accept is not null;
        if (accept is null) _cancel.Margin = Padding.Empty;
        (_accept.DialogResult, _accept.Variant, _cancel.DialogResult) = (DialogResult.OK, ButtonVariant.Primary, DialogResult.Cancel);
        foreach (CheckWidget check in Checks) check.CheckedChanged += (_, _) => ShowReady();
        _body.Fill(title, note, facts, Checks, _cancel, _accept, choices);
        Controls.Add(_body);
        ShowReady();
    }

    public string Question { get; }
    public IReadOnlyList<PropertyListItem> Facts { get; }
    public IReadOnlyList<CheckWidget> Checks { get; }

    /// <summary>지금 실행할 수 있는지 알려 준다.</summary>
    public bool IsReady => _accept.Enabled;

    public IButtonControl AcceptButton => _cancel;
    public IButtonControl CancelButton => _cancel;
    Control? IInitialFocusProvider.InitialFocus => _cancel;

    /// <summary>창을 덮고 묻는다. 실행하라고 했을 때만 true.</summary>
    public bool Ask(Form owner, WidgetThemeProfile theme, ThemeMode mode)
    {
        theme.Apply(this, mode);
        WidgetPalette palette = theme.Resolve(mode);
        // 고대비에서는 카드와 뒤 화면의 바탕색이 같아 테두리로 나눈다.
        if (palette.IsHighContrast) _body.Paint += (_, e) => ControlPaint.DrawBorder(e.Graphics, _body.ClientRectangle, palette.Border, ButtonBorderStyle.Solid);
        // 카드를 담는 창은 배율에 맞춰 커지지 않는다. 다른 것은 스스로 맞추지만 고르는 칸은 높이를 숫자로 정해 두었다.
        float scale = owner.DeviceDpi / 96F;
        if (scale != 1)
            foreach (InputField choice in _choices) choice.Scale(new SizeF(scale, scale));
        int edge = owner.LogicalToDeviceUnits(Edge);
        Fit(Math.Min(owner.LogicalToDeviceUnits(CardWidth), owner.ClientSize.Width - (edge * 2)), owner.ClientSize.Height - (edge * 2));
        return ModalHostForm.Show(owner, this, palette, ModalBackdrop.Blurred, palette.Scrim.A / 255F) == DialogResult.OK;
    }

    /// <summary>폭에 맞춰 줄을 바꾼 뒤 높이를 정한다. 높이가 모자라면 목록만 스크롤한다.</summary>
    internal void Fit(int width, int room)
    {
        _body.SetBounds(0, 0, width, 0);
        Size = new Size(width, _body.FitHeight(width, room));
        _body.Size = Size;
        _body.PerformLayout();
    }

    private void ShowReady() => _accept.Enabled = Checks.All(check => check.Checked);

    private sealed class Body : DetailPanel
    {
        private readonly StatusTextWidget _title = Heading(), _note = Quiet(MainWindow.TextFont);
        private readonly PropertyListWidget _facts = new() { AccessibleName = "하려는 일" };
        private readonly ScrollViewportWidget _scroll = new() { AllowedScrollBars = ScrollBars.Vertical };
        private readonly FlowLayoutPanel _actions = new() { AutoSize = true, WrapContents = false };

        public Body()
        {
            Padding = new Padding(Inset);
            _facts.AutoSize = true;
            _scroll.Content = _facts;
        }

        public void Fill(string title, string? note, IReadOnlyList<PropertyListItem> facts, IEnumerable<CheckWidget> checks, ButtonWidget cancel, ButtonWidget accept, IReadOnlyList<InputField> choices)
        {
            Add(_title, 8);
            Add(_note, 12);
            Add(_scroll, 16);
            foreach (InputField choice in choices) Add(choice, 8);
            foreach (CheckWidget check in checks) Add(check, 8);
            _actions.Controls.AddRange([cancel, accept]);
            Add(_actions, 0);
            _actions.Anchor = AnchorStyles.Right;
            _actions.Margin = new Padding(0, 16, 0, 0);
            accept.Margin = Padding.Empty;
            Wrap(_title, title);
            Wrap(_note, note ?? string.Empty);
            _note.Visible = note is not null;
            // 이 목록의 높이는 스크롤 칸이 정한다.
            _facts.Items = facts;
            _scroll.Visible = facts.Count > 0;
            EndStack();
        }

        public int FitHeight(int width, int room)
        {
            FitWidth();
            int wanted = _scroll.Visible ? _facts.GetPreferredSize(new Size(width - Padding.Horizontal - _scroll.Margin.Horizontal, 0)).Height : 0;
            _scroll.Height = wanted;
            int whole = GetPreferredSize(new Size(width, 0)).Height;
            if (whole > room) _scroll.Height = Math.Max(LogicalToDeviceUnits(96), wanted - (whole - room));
            return Math.Min(whole, room);
        }
    }
}
