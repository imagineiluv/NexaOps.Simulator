using System.Reflection;
using NexaFramework.Design;
using NexaFramework.Design.WinForms;
using Xunit;
using static NexaTestBench.WinForms.Tests.RunWindow;
using static NexaTestBench.WinForms.Tests.WindowTest;

namespace NexaTestBench.WinForms.Tests;

/// <summary>먼저 누를 단추가 가장 크고 또렷한지, 좁은 창에서도 글이 잘리지 않는지 본다.</summary>
public sealed class ButtonTests
{
    private const int Equipment = 1;

    [Fact]
    public void Only_the_next_thing_to_do_is_filled() => RunWindow.On(Equipment, "S05-1", stage =>
    {
        MainWindow window = stage.Window;
        Assert.Equal(["시험 시작"], Filled());
        window.ShowTab("link");
        Drain();
        Assert.Equal(["시나리오 열기"], Filled());
        window.ShowTab("result");
        Drain();
        Assert.Equal(["시나리오 열기"], Filled());

        window.ShowTab("scenario");
        stage.Click("시험 시작");
        stage.Pass(0.3);
        Assert.Empty(Filled());
        stage.Plc.Turn(("ReceiveAble", true));
        stage.Pass(1);
        // 다른 화면에 있는 동안 시험이 끝나도 돌아왔을 때 먼저 할 일만 진하다.
        window.ShowTab("link");
        window.Run!.Stop();
        Drain();
        window.ShowTab("scenario");
        Drain();
        Assert.Equal(["신호 모두 끄기"], Filled());

        string[] Filled() => [.. All<ButtonWidget>(window).Where(button => button.Visible && button.Variant == ButtonVariant.Primary && button.FillMode is null).Select(button => button.Text)];
    });

    [Fact]
    public void Answers_look_alike_and_are_large_enough_to_touch() => RunWindow.On(Equipment, "S02-1", stage =>
    {
        MainWindow window = stage.Window;
        stage.Click("시험 시작");
        stage.Pass(0.3);
        stage.Accept();
        stage.Pass(5);
        foreach (Size size in new[] { new Size(1440, 900), window.MinimumSize })
        {
            window.Size = size;
            Drain();
            ButtonWidget yes = stage.Button("맞음")!, no = stage.Button("다름")!, unsure = stage.Button("확인 못 함")!;
            Assert.InRange(Math.Abs(yes.Width - no.Width), 0, 1);
            Assert.All(new[] { yes, no, unsure }, button => Assert.Equal((44, ButtonVariant.Secondary), (button.Height, button.Variant)));
            Fits(window);
        }

        stage.Click("다름");
        Assert.Equal(ButtonVariant.Primary, stage.Button("NG로 기록")!.Variant);
        ButtonWidget stop = stage.Button("시험 중지")!;
        Assert.Equal((ButtonVariant.Danger, WidgetFillMode.Outline, 44), (stop.Variant, stop.FillMode, stop.Height));
    });

    [Fact]
    public void Text_fits_in_every_button_of_the_smallest_window() => OnWindow(window =>
    {
        window.Size = window.MinimumSize;
        foreach (string tab in new[] { "scenario", "link", "result" })
        {
            window.ShowTab(tab);
            Drain();
            Fits(window);
        }
    });

    [Fact]
    public void Buttons_without_a_border_change_when_the_mouse_is_over_them() => OnWindow(window =>
    {
        foreach (string text in new[] { "프로필 열기", "재생" })
        {
            ButtonWidget button = All<ButtonWidget>(window).Single(item => item.Visible && item.Text == text);
            Color before = Fill(button);
            typeof(Control).GetMethod("OnMouseEnter", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, [EventArgs.Empty]);
            Color after = Fill(button);
            Assert.True(Math.Abs(before.GetBrightness() - after.GetBrightness()) > 0.04, $"{text}: {before} → {after}");
        }

        static Color Fill(ButtonWidget button)
        {
            using var picture = new Bitmap(button.Width, button.Height);
            button.DrawToBitmap(picture, new Rectangle(Point.Empty, button.Size));
            return picture.GetPixel(4, button.Height / 2);
        }
    });

    [Fact]
    public void A_question_about_losing_something_has_a_red_button() => OnStaThread(() =>
    {
        using var card = new QuestionCard("이 시험 기록을 삭제할까요?", null, [], [], "삭제") { IsDangerous = true };
        Assert.Equal(ButtonVariant.Danger, All<ButtonWidget>(card).Single(button => button.Text == "삭제").Variant);
        using var start = new QuestionCard("시작할까요?", null, [], [], "보내고 시작");
        Assert.Equal(ButtonVariant.Primary, All<ButtonWidget>(start).Single(button => button.Text == "보내고 시작").Variant);
    });

    private static void Fits(MainWindow window) =>
        Assert.All(All<ButtonWidget>(window).Where(button => button.Visible), button =>
        {
            int text = TextRenderer.MeasureText(button.Text, button.Font).Width;
            Assert.True(text + 8 <= button.Width, $"{button.Text}: 글 {text}, 단추 {button.Width}");
        });
}
