using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NexaFramework.Design.Wpf;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 캔버스 위에 떠 있는 도구 줄. 놓인 칸이 좁아 다 들어가지 않으면 글을 감추고 아이콘만 남긴다.
    /// 감춘 이름은 풍선 도움말과 화면 읽기 프로그램이 알린다.
    /// </summary>
    public static class CompactToolbar
    {
        /// <summary>같은 줄에 도구 줄 말고 남길 너비. 옆에 제목이 있으면 그만큼 늘린다.</summary>
        public static readonly DependencyProperty RoomProperty = DependencyProperty.RegisterAttached(
            "Room", typeof(double), typeof(CompactToolbar), new PropertyMetadata(24d));

        public static double GetRoom(DependencyObject element) => (double)element.GetValue(RoomProperty);

        public static void SetRoom(DependencyObject element, double value) => element.SetValue(RoomProperty, value);

        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled", typeof(bool), typeof(CompactToolbar), new PropertyMetadata(false, OnIsEnabledChanged));

        private static readonly DependencyProperty WatchProperty = DependencyProperty.RegisterAttached(
            "Watch", typeof(Watch), typeof(CompactToolbar), new PropertyMetadata(null));

        public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

        private static void OnIsEnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(sender is FrameworkElement bar) || !(bool)e.NewValue || bar.GetValue(WatchProperty) != null) return;
            var watch = new Watch(bar);
            bar.SetValue(WatchProperty, watch);
        }

        private sealed class Watch
        {
            private readonly FrameworkElement _bar;
            private readonly List<KeyValuePair<ButtonWidget, object>> _labels = new List<KeyValuePair<ButtonWidget, object>>();
            private FrameworkElement? _area;
            private double _full;

            public Watch(FrameworkElement bar)
            {
                _bar = bar;
                bar.Loaded += OnLoaded;
            }

            private void OnLoaded(object sender, RoutedEventArgs e)
            {
                if (_area != null) return;
                _area = _bar.Parent as FrameworkElement;
                if (_area is null) return;
                foreach (var button in Buttons(_bar).Where(b => b.Icon != null && b.Content is string))
                {
                    _labels.Add(new KeyValuePair<ButtonWidget, object>(button, button.Content));
                    if (AutomationProperties.GetName(button).Length == 0) AutomationProperties.SetName(button, (string)button.Content);
                }
                _bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                _full = _bar.DesiredSize.Width;
                _bar.InvalidateMeasure();
                _area.SizeChanged += (s, args) => Fit();
                Fit();
            }

            private void Fit()
            {
                var compact = _area!.ActualWidth > 0 && _area.ActualWidth < _full + GetRoom(_bar);
                foreach (var label in _labels) label.Key.Content = compact ? null : label.Value;
            }

            private static IEnumerable<ButtonWidget> Buttons(DependencyObject parent) =>
                LogicalTreeHelper.GetChildren(parent).OfType<DependencyObject>()
                    .SelectMany(child => child is ButtonWidget button ? new[] { button } : Buttons(child));
        }
    }
}
