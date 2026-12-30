using NexaFramework.Design;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>오른쪽 설명 칸. 위젯을 위에서 아래로 쌓고 폭에 맞춰 줄을 바꾼다.</summary>
internal abstract class DetailPanel : TableLayoutPanel, IThemedControl
{
    private readonly Dictionary<StatusTextWidget, string> _wrapped = [];
    private readonly Dictionary<OperatorStateBannerWidget, (string Title, string Text)> _banners = [];
    private WidgetPalette? _palette;
    private int _fitted;
    private int? _asked;

    protected DetailPanel()
    {
        AutoSize = true;
        ColumnCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        Padding = new Padding(16);
    }

    /// <summary>글의 줄을 맞출 폭. 바깥 칸이 다른 폭의 높이를 물을 때는 그 폭이다.</summary>
    protected int InnerWidth => _asked ?? (ClientSize.Width - Padding.Horizontal);

    private static readonly Font BannerFont = new("맑은 고딕", WidgetTypography.PointsForPixels(14), FontStyle.Bold);

    protected static StatusTextWidget Heading(string text = "") => new() { Text = text, Font = MainWindow.StrongFont };

    protected static StatusTextWidget Quiet(Font font) => new() { Tone = VisualTone.Neutral, Font = font };

    /// <summary>눈에 띄어야 하는 일을 적는 상자. <see cref="ShowBanner"/>로 글을 넣는다.</summary>
    protected OperatorStateBannerWidget Banner(VisualTone tone)
    {
        var banner = new OperatorStateBannerWidget { Tone = tone, Visible = false };
        banner.StateLabel.Font = BannerFont;
        banner.ReasonLabel.Font = MainWindow.TextFont;
        // 테마를 나눠 줄 때 상자 안쪽까지 바탕색으로 칠해지므로, 마지막 글자까지 칠한 뒤에 상자의 색으로 되돌린다.
        banner.ReasonLabel.BackColorChanged += (_, _) =>
        {
            if (_palette is null || banner.ReasonLabel.BackColor == banner.BackColor) return;
            banner.ApplyPalette(_palette);
            banner.StateLabel.BackColor = banner.ReasonLabel.BackColor = banner.BackColor;
        };
        return banner;
    }

    public void ApplyPalette(WidgetPalette palette)
    {
        _palette = palette;
        (BackColor, ForeColor) = (palette.Surface, palette.Text);
    }

    /// <summary>상자에 글을 넣는다. <paramref name="text"/>가 null이면 감춘다.</summary>
    protected void ShowBanner(OperatorStateBannerWidget banner, string title, string? text)
    {
        banner.Visible = text is not null;
        if (text is null) return;
        _banners[banner] = (title, text);
        FitBanner(banner);
    }

    protected void Add(Control control, int below)
    {
        control.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        // 글자만 있는 위젯은 안쪽에 여백이 있어, 나머지를 그만큼 들여 왼쪽 끝을 맞춘다.
        control.Margin = new Padding(control is StatusTextWidget ? 0 : 3, 0, 0, below);
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(control, 0, RowCount++);
    }

    /// <summary>남는 높이를 맨 아래에 둔다. 위젯을 모두 쌓은 뒤에 부른다.</summary>
    protected void EndStack()
    {
        RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        RowCount++;
    }

    /// <summary>폭이 모자라면 낱말 사이에서 줄을 바꿔 보인다.</summary>
    protected void Wrap(StatusTextWidget label, string text)
    {
        _wrapped[label] = text;
        if (InnerWidth > 0) label.Text = KeepAllText.WrapForLabel(text, label, InnerWidth);
    }

    /// <summary>치울 글의 줄은 더 바꾸지 않는다.</summary>
    protected void Unwrap(StatusTextWidget label) => _wrapped.Remove(label);

    protected virtual void FitWidth()
    {
        _fitted = InnerWidth;
        if (InnerWidth <= 0) return;
        foreach ((StatusTextWidget label, string text) in _wrapped) label.Text = KeepAllText.WrapForLabel(text, label, InnerWidth);
        foreach (OperatorStateBannerWidget banner in _banners.Keys) FitBanner(banner);
    }

    /// <remarks>바깥 칸은 폭을 바꾸기 전에 그 폭에서의 높이를 묻는다. 줄을 먼저 맞추지 않으면 앞 폭의 높이를 답해, 창을 줄였을 때 맨 아래의 단추가 잘린다.</remarks>
    public override Size GetPreferredSize(Size proposedSize)
    {
        int inner = proposedSize.Width - Padding.Horizontal;
        // 1과 아주 큰 폭은 가장 좁거나 넓을 때를 재는 것이라 줄을 맞추지 않는다.
        if (proposedSize.Width is > 1 and < short.MaxValue && inner > 0 && inner != _fitted)
        {
            SuspendLayout();
            _asked = inner;
            FitWidth();
            _asked = null;
            ResumeLayout(performLayout: false);
        }

        return base.GetPreferredSize(proposedSize);
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        FitWidth();
    }

    /// <summary>상자 안의 글도 낱말 사이에서 줄을 바꾼다.</summary>
    private void FitBanner(OperatorStateBannerWidget banner)
    {
        if (InnerWidth <= 0) return;
        (string title, string text) = _banners[banner];
        banner.Width = InnerWidth - banner.Margin.Horizontal;
        // 왼쪽 띠와 그 옆의 빈칸을 뺀 폭이다.
        banner.SetState(title, KeepAllText.WrapForLabel(text, banner.ReasonLabel, banner.Width - banner.Padding.Horizontal - LogicalToDeviceUnits(16)));
        banner.Height = banner.PreferredHeight;
    }

    protected override void OnClientSizeChanged(EventArgs e)
    {
        base.OnClientSizeChanged(e);
        FitWidth();
    }
}
