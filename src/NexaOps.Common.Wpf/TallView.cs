using System;
using System.Windows;
using System.Windows.Controls;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 낮은 화면에서만 세로로 미는 칸. 높이가 내용의 MinHeight 이상이면 내용이 칸을 꼭 채우고, 모자라면 MinHeight로 그리고 스크롤한다.
    /// <para>그냥 ScrollViewer에 넣으면 높이에 한도가 없어 별표(*) 줄이 접히고 표가 모든 줄을 한꺼번에 그린다.</para>
    /// </summary>
    public sealed class TallView : ScrollViewer
    {
        public TallView()
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled;
            Focusable = false;
        }

        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);
            if (oldContent is FrameworkElement old) old.RequestBringIntoView -= OnBringIntoView;
            if (newContent is FrameworkElement content) content.RequestBringIntoView += OnBringIntoView;
        }

        /// <summary>안쪽 표가 새 줄을 따라 스스로 스크롤해도 바깥은 움직이지 않는다. 사람이 초점을 옮긴 곳만 따라간다.</summary>
        private static void OnBringIntoView(object sender, RequestBringIntoViewEventArgs e)
        {
            if (!(e.OriginalSource is UIElement target && target.IsKeyboardFocusWithin)) e.Handled = true;
        }

        protected override Size MeasureOverride(Size constraint)
        {
            if (Content is FrameworkElement content && !double.IsInfinity(constraint.Height))
                content.Height = Math.Max(content.MinHeight, Math.Max(0, constraint.Height - content.Margin.Top - content.Margin.Bottom));
            return base.MeasureOverride(constraint);
        }
    }
}
