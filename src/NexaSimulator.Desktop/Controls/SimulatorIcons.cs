using System;
using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaSimulator.Desktop.Controls
{
    /// <summary>라이브러리의 <see cref="Icons"/>에 없는 그림. 같은 24칸 바탕에 선으로만 그린다.</summary>
    public static class SimulatorIcons
    {
        public static Geometry Branch { get; } = Parse("M4,12 H10 L15,6 H20 M10,12 L15,18 H20 M17,3 L20,6 L17,9 M17,15 L20,18 L17,21");
        public static Geometry Call { get; } = Parse("M13,4 H20 V11 M20,4 L11,13 M17,14 V20 H4 V7 H10");
        public static Geometry Checklist { get; } = Parse("M4,6 L5.5,7.5 L8.5,4.5 M12,6 H20 M4,12 L5.5,13.5 L8.5,10.5 M12,12 H20 M4,18 L5.5,19.5 L8.5,16.5 M12,18 H20");
        public static Geometry Clock { get; } = Parse("M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M12,7.5 V12 L15,14");
        public static Geometry Export { get; } = Parse("M12,4 V15 M7,10.5 L12,15.5 L17,10.5 M4,20 H20");
        public static Geometry Fit { get; } = Parse("M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15");
        public static Geometry Help { get; } = Parse("M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M9.5,9.5 A2.5,2.5 0 1 1 12,12.2 V13.5 M12,16.3 V16.4");
        public static Geometry Layout { get; } = Parse("M4,4 H10 V10 H4 Z M14,14 H20 V20 H14 Z M10,7 H17 V14");
        public static Geometry Link { get; } = Parse("M10,14 L14,10 M9,11 L6,14 A3.5,3.5 0 0 0 10,18 L13,15 M11,9 L14,6 A3.5,3.5 0 0 1 18,10 L15,13");
        public static Geometry List { get; } = Parse("M4,6 H4.1 M8,6 H20 M4,12 H4.1 M8,12 H20 M4,18 H4.1 M8,18 H20");
        public static Geometry Moon { get; } = Parse("M19.5,14.5 A8,8 0 1 1 9.5,4.5 A6.5,6.5 0 0 0 19.5,14.5 Z");
        public static Geometry Received { get; } = Parse("M12,4 V19 M6,13 L12,19.5 L18,13");
        public static Geometry Redo { get; } = Parse("M20,9 H9 A5,5 0 0 0 9,19 H14 M16,5 L20,9 L16,13");
        public static Geometry Repeat { get; } = Parse("M4,11 V7 H20 M17,4 L20,7 L17,10 M20,13 V17 H4 M7,14 L4,17 L7,20");
        public static Geometry Send { get; } = Parse("M4,4.5 L20.5,12 L4,19.5 L6.5,12 Z M6.5,12 H13");
        public static Geometry Sent { get; } = Parse("M12,20 V5 M6,11 L12,4.5 L18,11");
        public static Geometry Shuffle { get; } = Parse("M4,7 H8 L15,17 H20 M4,17 H8 L10,14.2 M13,9.8 L15,7 H20 M17,4 L20,7 L17,10 M17,14 L20,17 L17,20");
        public static Geometry Side { get; } = Parse("M4,5 H20 V19 H4 Z M10,5 V19");
        public static Geometry Stop { get; } = Parse("M6,6 H18 V18 H6 Z");
        public static Geometry Sun { get; } = Parse("M12,8 A4,4 0 1 1 11.99,8 Z M12,2.5 V4.5 M12,19.5 V21.5 M2.5,12 H4.5 M19.5,12 H21.5 M5.3,5.3 L6.7,6.7 M17.3,17.3 L18.7,18.7 M18.7,5.3 L17.3,6.7 M6.7,17.3 L5.3,18.7");
        public static Geometry Undo { get; } = Parse("M4,9 H15 A5,5 0 0 1 15,19 H10 M8,5 L4,9 L8,13");
        public static Geometry ZoomIn { get; } = Parse("M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20,20 M7.5,10.5 H13.5 M10.5,7.5 V13.5");
        public static Geometry ZoomOut { get; } = Parse("M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20,20 M7.5,10.5 H13.5");

        /// <summary>표의 행이 아이콘 글꼴의 글자로 들고 있는 표시를 선 그림으로 바꾼다. 모르는 글자는 빈 원이다.</summary>
        public static IValueConverter FromGlyph { get; } = new OneWay(value => Of(value as string ?? string.Empty));

        /// <summary>표의 행이 글로 들고 있는 색 이름(success, warning, danger, accent)을 라이브러리의 상태 색으로 바꾼다.</summary>
        public static IValueConverter ToTone { get; } = new OneWay(value => ToneOf(value as string));

        public static Geometry Of(string glyph) => glyph switch
        {
            "\uE71A" => Stop,
            "\uE71B" => Link,
            "\uE71C" => Branch,
            "\uE711" => Icons.Danger,
            "\uE73E" => Icons.Success,
            "\uE74A" => Sent,
            "\uE74B" => Received,
            "\uE768" => Icons.Play,
            "\uE7BA" => Icons.Warning,
            "\uE823" => Clock,
            "\uE8EE" => Repeat,
            _ => Icons.Neutral,
        };

        public static VisualTone ToneOf(string? name) => name switch
        {
            "success" => VisualTone.Success,
            "warning" => VisualTone.Warning,
            "danger" => VisualTone.Danger,
            "accent" => VisualTone.Info,
            _ => VisualTone.Neutral,
        };

        private static Geometry Parse(string data)
        {
            var shape = Geometry.Parse(data);
            shape.Freeze();
            return shape;
        }

        private sealed class OneWay : IValueConverter
        {
            private readonly Func<object?, object> _convert;

            public OneWay(Func<object?, object> convert) => _convert = convert;

            public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => _convert(value);

            public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
        }
    }
}
