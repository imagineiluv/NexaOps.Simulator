using System;
using System.Globalization;
using System.Windows;

namespace NexaOps.Common.Wpf
{
    /// <summary>
    /// 창의 크기와 최대화를 기억한다. <c>이름=너비x높이</c>, 최대화한 채 닫았으면 뒤에 <c> max</c>가 붙는다.
    /// 자리는 기억하지 않는다. 떼어 낸 모니터의 자리에 열려 보이지 않는 일이 없게, 늘 화면 가운데에 연다.
    /// </summary>
    public static class WindowPlace
    {
        private const double MaxSize = 20000;

        /// <summary>
        /// 기억한 크기를 되살린다. 창을 띄우기 전, <see cref="ScreenFit"/>을 거는 줄 뒤에 부른다.
        /// 모니터보다 크면 ScreenFit이 줄이고, 최대화는 그 뒤에 한다(원래 크기로 돌릴 때도 화면 안에 있게).
        /// </summary>
        public static void Restore(Window window, LayoutStore store, string name)
        {
            if (window is null) throw new ArgumentNullException(nameof(window));
            if (store is null) throw new ArgumentNullException(nameof(store));
            if (!TryParse(store[name], out var size, out var maximized)) return;
            window.Width = Math.Max(window.MinWidth, size.Width);
            window.Height = Math.Max(window.MinHeight, size.Height);
            if (maximized) window.SourceInitialized += (s, e) => window.WindowState = WindowState.Maximized;
        }

        /// <summary>지금 크기를 적는다. 최대화하거나 최소화한 창은 원래 크기를 적는다. 한 번도 띄우지 않은 창은 적지 않는다.</summary>
        public static void Save(Window window, LayoutStore store, string name)
        {
            if (window is null) throw new ArgumentNullException(nameof(window));
            if (store is null) throw new ArgumentNullException(nameof(store));
            var size = window.WindowState == WindowState.Normal ? new Size(window.ActualWidth, window.ActualHeight) : window.RestoreBounds.Size;
            if (size.IsEmpty || !(size.Width > 0) || !(size.Height > 0)) return;
            store[name] = Math.Round(size.Width).ToString(CultureInfo.InvariantCulture) + "x" + Math.Round(size.Height).ToString(CultureInfo.InvariantCulture) +
                          (window.WindowState == WindowState.Maximized ? " max" : string.Empty);
        }

        internal static bool TryParse(string? text, out Size size, out bool maximized)
        {
            size = default;
            maximized = false;
            var words = (text ?? string.Empty).Split(' ');
            var sides = words[0].Split('x');
            if (sides.Length != 2 || !TrySide(sides[0], out var width) || !TrySide(sides[1], out var height)) return false;
            size = new Size(width, height);
            maximized = words.Length > 1 && words[1] == "max";
            return true;
        }

        private static bool TrySide(string text, out double side) =>
            double.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out side) && side > 0 && side <= MaxSize;
    }
}
