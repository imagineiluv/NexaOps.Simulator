using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>200% 배율(960×540)처럼 작은 화면: 옆 칸 접기(SideFold)와 세로 스크롤(TallView).</summary>
    [Collection(WpfCollection.Name)]
    public class SmallScreenTests
    {
        private readonly WpfThread _wpf;

        public SmallScreenTests(WpfThread wpf) => _wpf = wpf;

        private static (ColumnDefinition Side, ColumnDefinition Body, ButtonWidget Button, SideFold Fold) Columns(Action? changed = null)
        {
            var side = new ColumnDefinition { Width = new GridLength(264), MinWidth = 220, MaxWidth = 440 };
            var body = new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = 664 };
            var grid = new Grid();
            grid.ColumnDefinitions.Add(side);
            grid.ColumnDefinitions.Add(body);
            var button = new ButtonWidget();
            return (side, body, button, new SideFold(side, button, changed ?? (() => { })));
        }

        private static void Press(ButtonWidget button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

        [Fact]
        public void The_side_column_folds_in_a_narrow_window_and_comes_back() => _wpf.Run(() =>
        {
            var changes = 0;
            var (side, body, button, fold) = Columns(() => changes++);
            fold.Resize(1500);
            Assert.False(fold.IsFolded);
            Assert.Equal("옆 칸 접기", AutomationProperties.GetName(button));

            fold.Resize(944);
            Assert.True(fold.IsFolded);
            Assert.Equal(0, body.MinWidth);
            Assert.Equal("옆 칸 펴기", AutomationProperties.GetName(button));
            Assert.Equal(264, side.Width.Value); // 기억하는 너비는 그대로다.

            fold.Resize(1500);
            Assert.False(fold.IsFolded);
            Assert.Equal(664, body.MinWidth);
            Assert.Equal(2, changes);
        });

        [Fact]
        public void What_the_user_chose_stays_until_the_window_crosses_the_limit() => _wpf.Run(() =>
        {
            var (_, body, button, fold) = Columns();
            fold.Resize(944);
            Press(button);
            Assert.False(fold.IsFolded);
            Assert.Equal(0, body.MinWidth); // 펴 놓아도 본문의 오른쪽이 창 밖으로 나가지 않는다.
            fold.Resize(900);
            Assert.False(fold.IsFolded);

            fold.Resize(1500);
            Press(button);
            Assert.True(fold.IsFolded);
            fold.Resize(1400);
            Assert.True(fold.IsFolded);
            fold.Resize(944);
            fold.Resize(1500);
            Assert.False(fold.IsFolded);
        });

        [Fact]
        public void A_wider_side_list_folds_earlier() => _wpf.Run(() =>
        {
            var (side, _, _, fold) = Columns();
            fold.Resize(1050);
            Assert.False(fold.IsFolded);
            fold.SetSideMinWidth(424);
            Assert.True(fold.IsFolded);
            fold.SetSideMinWidth(220);
            Assert.False(fold.IsFolded);
            Assert.Equal(1050 - 664, side.MaxWidth);
        });

        [Fact]
        public void A_low_view_scrolls_and_a_high_view_is_filled() => _wpf.Run(() =>
        {
            var list = new ListBox { ItemsSource = Enumerable.Range(0, 500).ToList() };
            var content = new Grid { MinHeight = 300, Margin = new Thickness(0, 10, 0, 10) };
            content.Children.Add(list);
            var view = new TallView { Content = content };
            var window = new Window { Content = view, Width = 300, Height = 600, WindowStyle = WindowStyle.None, Left = -8000, Top = -8000, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            try
            {
                WpfThread.Settle();
                Assert.Equal(0, view.ScrollableHeight);
                Assert.Equal(view.ActualHeight - 20, content.ActualHeight);

                window.Height = 200;
                WpfThread.Settle();
                Assert.Equal(300, content.ActualHeight);
                Assert.True(view.ScrollableHeight > 0);

                // 안쪽 목록이 새 줄로 스스로 내려가도 바깥은 그대로다.
                list.ScrollIntoView(499);
                WpfThread.Settle();
                Assert.Equal(0, view.VerticalOffset);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
