using System.ComponentModel;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;

namespace NexaTestBench.WinForms;

/// <summary>글에 맞춘 크기를 화면 배율마다 다시 재는 단추. 창이 배율에 맞춰 커질 때 이미 커진 크기를 한 번 더 키우지 않는다.</summary>
internal sealed class CommandButton : ButtonWidget
{
    private readonly string? _longest;
    private readonly ButtonWeight _weight;

    /// <param name="longest">누를 때 글이 바뀌어도 폭이 그대로이게, 들어갈 가장 긴 글. null이면 지금 글에 맞춘다.</param>
    public CommandButton(string text, string? longest, Font font, ButtonWeight weight)
    {
        (_longest, _weight, Text) = (longest, weight, text);
        AutoSize = false;
        Font = font;
        Variant = ButtonVariant.Secondary;
        if (weight is ButtonWeight.Quiet) FillMode = WidgetFillMode.Flat;
        if (weight is ButtonWeight.Soft) FillMode = WidgetFillMode.Subtle;
        // 위젯이 정한 최소 폭을 쓰면 짧은 글의 단추가 모두 같은 폭이 된다. 비워 두면 위젯이 다시 정하므로 가장 작은 값을 적는다.
        MinimumSize = new Size(1, 1);
        Fit();
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        // 글꼴과 무게를 정하기 전에 불리는 때는 생성자가 맞춘다.
        if (_longest is null && !AutoSize) Fit();
    }

    // 바탕이나 테두리가 없는 단추는 위젯이 정한 색으로는 마우스를 올려도 달라지지 않는다.
    protected override Color GetHoverFill(Color resting) => IsPlain ? WidgetPalette.Composite(resting, ForeColor, 0.08F) : base.GetHoverFill(resting);

    protected override Color PressedFill(Color resting) => IsPlain ? WidgetPalette.Composite(resting, ForeColor, 0.16F) : base.PressedFill(resting);

    // 굵은 선을 안쪽에 맞춰 그리면 배율이 큰 화면에서 테두리가 비뚤어진다.
    protected override System.Drawing.Drawing2D.PenAlignment SurfaceBorderAlignment => System.Drawing.Drawing2D.PenAlignment.Center;

    // 고대비에서는 채우는 방식을 무시하고 모든 단추에 테두리를 그린다.
    private bool IsPlain => FillMode is not null && !SystemInformation.HighContrast;

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified)
    {
        base.ScaleControl(factor, specified);
        Fit();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        Fit();
    }

    private void Fit()
    {
        (int least, int room, int height) = _weight switch
        {
            ButtonWeight.Quiet => (0, 12, 36),
            ButtonWeight.Soft => (60, 20, 36),
            ButtonWeight.Large => (120, 36, 44),
            _ => (80, 28, 36),
        };
        Size = new Size(Math.Max(LogicalToDeviceUnits(least), TextRenderer.MeasureText(_longest ?? Text, Font).Width + LogicalToDeviceUnits(room)), LogicalToDeviceUnits(height));
    }
}

/// <summary>단추의 크기와 또렷함. 화면에서 먼저 눌러야 할수록 크고 또렷하다.</summary>
internal enum ButtonWeight
{
    /// <summary>창의 맨 위에 메뉴처럼 놓는 일. 글만 있고 마우스를 올리면 바탕이 생긴다.</summary>
    Quiet,

    /// <summary>목록이나 차트를 다루는 작은 일. 옅은 바탕만 있다.</summary>
    Soft,

    /// <summary>내용을 바꾸거나 다른 화면으로 가는 일.</summary>
    Normal,

    /// <summary>창의 아래쪽과 묻는 창에서 하는 일, 시험하는 동안 눌러야 하는 일.</summary>
    Large,
}

/// <summary>나눈 두 칸의 최소 폭을 화면 배율에 맞추는 칸막이. 창을 만드는 동안처럼 잠깐 좁아져도 멈추지 않는다.</summary>
internal class ScaledSplitter : SplitterWidget
{
    private const int Smallest = 25;
    private int _least1 = Smallest, _least2 = Smallest;

    /// <summary>첫 칸의 최소 폭. 100% 배율에서의 값이다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LeastPanel1 { get => _least1; set { _least1 = value; FitLeast(); } }

    /// <summary>둘째 칸의 최소 폭. 100% 배율에서의 값이다.</summary>
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public int LeastPanel2 { get => _least2; set { _least2 = value; FitLeast(); } }

    protected override void OnSizeChanged(EventArgs e) => KeepRatio(() =>
    {
        FitLeast();
        base.OnSizeChanged(e);
    });

    protected override void OnLayout(LayoutEventArgs e) => KeepRatio(() => base.OnLayout(e));

    protected override void ScaleControl(SizeF factor, BoundsSpecified specified) => KeepRatio(() => base.ScaleControl(factor, specified));

    /// <summary>크기를 맞추다 칸막이가 밀린 것을 사람이 옮긴 것으로 기억하지 않는다.</summary>
    private void KeepRatio(Action change)
    {
        double ratio = SplitRatio;
        change();
        SplitRatio = ratio;
    }

    private void FitLeast()
    {
        int first = LogicalToDeviceUnits(_least1), second = LogicalToDeviceUnits(_least2);
        // 두 최소 폭이 함께 들어가지 않으면 칸막이를 놓을 자리가 없어 오류가 난다.
        if (first + second + SplitterWidth > (Orientation == Orientation.Vertical ? Width : Height)) (first, second) = (Smallest, Smallest);
        if ((first, second) == (Panel1MinSize, Panel2MinSize)) return;
        KeepRatio(() =>
        {
            (Panel1MinSize, Panel2MinSize) = (Smallest, Smallest);
            (Panel1MinSize, Panel2MinSize) = (first, second);
        });
    }
}
