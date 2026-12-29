using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 둥근 틀(Border) 안의 내용을 틀의 안쪽 모서리 모양대로 자른다.
    /// ClipToBounds는 네모로만 잘라서, 표의 머리글과 줄이 둥근 모서리의 선을 덮는다.
    /// </summary>
    public static class RoundedClip
    {
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(RoundedClip), new PropertyMetadata(false, OnChanged));

        public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

        private static void OnChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(sender is Border border)) return;
            border.SizeChanged -= OnSizeChanged;
            if ((bool)e.NewValue) border.SizeChanged += OnSizeChanged;
            Update(border);
        }

        private static void OnSizeChanged(object sender, SizeChangedEventArgs e) => Update((Border)sender);

        private static void Update(Border border)
        {
            if (!(border.Child is FrameworkElement child)) return;
            if (!GetIsEnabled(border) || border.ActualWidth <= 0 || border.ActualHeight <= 0)
            {
                child.ClearValue(UIElement.ClipProperty);
                return;
            }

            Thickness line = border.BorderThickness;
            double width = Math.Max(0, border.ActualWidth - line.Left - line.Right);
            double height = Math.Max(0, border.ActualHeight - line.Top - line.Bottom);
            double radius = Math.Max(0, border.CornerRadius.TopLeft - line.Left / 2);
            // 틀의 안쪽 자리를 내용의 좌표로 옮긴다. 안쪽 여백이 있어도 모서리가 맞는다.
            var inner = new Rect(-border.Padding.Left - child.Margin.Left, -border.Padding.Top - child.Margin.Top, width, height);
            var clip = new RectangleGeometry(inner, radius, radius);
            clip.Freeze();
            child.Clip = clip;
        }
    }
}
