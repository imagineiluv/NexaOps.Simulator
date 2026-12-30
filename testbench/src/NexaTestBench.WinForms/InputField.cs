using System.ComponentModel;
using System.Runtime.InteropServices;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>이름, 입력 칸, 잘못 적었을 때의 안내를 위에서 아래로 놓는다. 여러 줄 칸은 적은 글이 다 보이게 늘어난다.</summary>
internal sealed class InputField : TableLayoutPanel
{
    private const int CaptionHeight = 20, CaptionGap = 4, InputHeight = 36, LinePadding = 16, LineScroll = 0x00B6, GetRect = 0x00B2, SetRect = 0x00B3;

    private readonly Control _input;
    private readonly int _inputHeight;
    private bool _fitting;
    private readonly StatusTextWidget _error = new() { Tone = VisualTone.Danger, Font = MainWindow.CaptionFont, Margin = Padding.Empty, Visible = false };

    public InputField(string caption, Control input, int inputHeight = InputHeight)
    {
        (_input, _inputHeight) = (input, inputHeight);
        input.AccessibleName = caption;
        input.Margin = Padding.Empty;
        AutoSize = true;
        ColumnCount = 1;
        RowCount = 2;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.Absolute, CaptionHeight + CaptionGap + inputHeight));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(new ContentFieldWidget(caption, input, MainWindow.TextFont, CaptionHeight, CaptionGap), 0, 0);
        Controls.Add(_error, 0, 1);
        if (input is not TextFieldWidget { Multiline: true } text) return;
        text.TextChanged += (_, _) => { Fit(text); TellCaret(text); };
        text.SizeChanged += (_, _) => Fit(text);
        text.HandleCreated += (_, _) => Fit(text);
        text.KeyUp += (_, _) => TellCaret(text);
    }

    /// <summary>여러 줄 칸에서 글을 적는 자리가 바뀌었을 때, 그 줄이 있는 곳을 화면 좌표로 알린다.</summary>
    public event Action<Rectangle>? CaretMoved;

    /// <summary>잘못 적은 까닭. 없으면 빈 글자.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Error
    {
        get => _error.Text;
        set
        {
            if (_error.Text == value) return;
            _error.Text = value;
            _error.Visible = value.Length > 0;
            _input.AccessibleDescription = value;
        }
    }

    /// <summary>값을 바꾸지 못하게 한다. 이름은 그대로 읽을 수 있게 둔다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Locked
    {
        get => !_input.Enabled;
        set => _input.Enabled = !value;
    }

    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public string Value
    {
        get => _input.Text;
        set => _input.Text = value;
    }

    /// <summary>적는 글의 글꼴.</summary>
    public Font InputFont => _input.Font;

    /// <summary>줄이 많으면 칸을 늘린다. 줄은 칸의 너비에 따라 나뉘므로 너비가 바뀌어도 다시 잰다.</summary>
    private void Fit(TextFieldWidget text)
    {
        if (_fitting || !text.IsHandleCreated || text.ClientSize.Width <= LogicalToDeviceUnits(LinePadding)) return;
        _fitting = true;
        try
        {
            int needed = Math.Max(LogicalToDeviceUnits(_inputHeight), (LinesOf(text) * LineHeightOf(text)) + LogicalToDeviceUnits(LinePadding));
            float height = LogicalToDeviceUnits(CaptionHeight + CaptionGap) + needed;
            bool same = RowStyles[0].Height == height;
            RowStyles[0].Height = height;
            if (!same) PerformLayout();
            PadTop(text);
            if (same) return;
            // 적는 동안 밀려 올라간 첫 줄을 다시 보인다. 이제 모든 줄이 칸에 들어간다.
            _ = SendMessage(text.Handle, LineScroll, IntPtr.Zero, -LinesOf(text));
        }
        finally
        {
            _fitting = false;
        }
    }

    /// <summary>첫 줄이 테두리에 붙지 않게 위에도 아래만큼 비운다. 칸의 크기가 바뀌면 Windows가 되돌리므로 그때마다 다시 정한다.</summary>
    private void PadTop(TextFieldWidget text)
    {
        var place = default(Edges);
        _ = SendMessage(text.Handle, GetRect, IntPtr.Zero, ref place);
        int top = LogicalToDeviceUnits(LinePadding) / 2, bottom = text.ClientSize.Height;
        if (place.Top == top && place.Bottom == bottom) return;
        (place.Top, place.Bottom) = (top, bottom);
        _ = SendMessage(text.Handle, SetRect, IntPtr.Zero, ref place);
    }

    private void TellCaret(TextFieldWidget text)
    {
        if (!text.Focused) return;
        int height = LineHeightOf(text), line = text.GetLineFromCharIndex(text.SelectionStart + text.SelectionLength);
        CaretMoved?.Invoke(text.RectangleToScreen(new Rectangle(0, line * height, 1, height + LogicalToDeviceUnits(LinePadding))));
    }

    private static int LinesOf(TextFieldWidget text) => text.GetLineFromCharIndex(text.TextLength) + 1;

    /// <summary>실제로 놓인 줄 사이의 거리. 두 줄이 안 되면 글꼴의 높이로 본다.</summary>
    private static int LineHeightOf(TextFieldWidget text) => LinesOf(text) < 3 ? text.Font.Height
        : text.GetPositionFromCharIndex(text.GetFirstCharIndexFromLine(1)).Y - text.GetPositionFromCharIndex(0).Y;

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wide, IntPtr low);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wide, ref Edges low);

    [StructLayout(LayoutKind.Sequential)]
    private struct Edges
    {
        public int Left, Top, Right, Bottom;
    }
}

/// <summary>이름을 위나 왼쪽에 둘 수 있는 입력 칸. 창이 낮으면 왼쪽에 두어 한 줄을 아낀다.</summary>
internal sealed class CaptionedInput : TableLayoutPanel
{
    private const int InputHeight = 36;

    private readonly StatusTextWidget _caption;
    private readonly Control _input;

    public CaptionedInput(string caption, Control input)
    {
        _input = input;
        _caption = new StatusTextWidget { Text = caption, Font = MainWindow.TextFont, Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 0, 4) };
        input.AccessibleName = caption;
        (input.Margin, input.Dock) = (Padding.Empty, DockStyle.Fill);
        (AutoSize, Dock, ColumnCount, RowCount) = (true, DockStyle.Fill, 2, 2);
        ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        // 입력 칸이 스스로 정하는 높이는 글자 높이뿐이라 줄의 높이를 정해 둔다.
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        RowStyles.Add(new RowStyle(SizeType.Absolute, InputHeight));
        Controls.Add(_caption, 0, 0);
        Controls.Add(input, 0, 1);
        SetColumnSpan(_caption, 2);
        SetColumnSpan(input, 2);
    }

    /// <summary>이름을 칸의 왼쪽에 둔다. 적는 중에 바꿔도 초점과 글은 그대로다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public bool Beside
    {
        get => GetRow(_input) == 0;
        set
        {
            if (value == Beside) return;
            SuspendLayout();
            SetColumnSpan(_caption, value ? 1 : 2);
            SetColumnSpan(_input, value ? 1 : 2);
            SetCellPosition(_input, value ? new TableLayoutPanelCellPosition(1, 0) : new TableLayoutPanelCellPosition(0, 1));
            (RowStyles[0].SizeType, RowStyles[1].SizeType) = value ? (SizeType.Absolute, SizeType.AutoSize) : (SizeType.AutoSize, SizeType.Absolute);
            RowStyles[value ? 0 : 1].Height = LogicalToDeviceUnits(InputHeight);
            _caption.Margin = value ? new Padding(0, 0, LogicalToDeviceUnits(4), 0) : new Padding(0, 0, 0, LogicalToDeviceUnits(4));
            ResumeLayout();
        }
    }
}

/// <summary>제목 줄에 놓는 탭. 바탕을 제목 줄에 맞춘다.</summary>
internal sealed class HeaderTabs : TabStripWidget
{
    /// <summary>제목 줄에 이미 선이 있으므로, 탭 너비만큼만 겹쳐 보이는 탭의 밑선은 그리지 않는다.</summary>
    protected override void PaintRule(Graphics graphics, int baseline, int ruleWidth)
    {
    }

    public override void ApplyPalette(WidgetPalette palette)
    {
        base.ApplyPalette(palette);
        BackColor = palette.Surface;
    }
}
