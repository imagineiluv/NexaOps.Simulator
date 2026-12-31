using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;

namespace NexaTestBench.Desktop
{
    /// <summary>위젯 라이브러리의 Icons에 없는 그림. 같은 24칸 바탕에 선으로만 그린다. 에뮬레이터에 있는 그림은 같은 모양을 쓴다.</summary>
    internal static class BenchIcons
    {
        public static Geometry Branch { get; } = Parse("M4,12 H10 L15,6 H20 M10,12 L15,18 H20 M17,3 L20,6 L17,9 M17,15 L20,18 L17,21");
        public static Geometry Braces { get; } = Parse("M9,4 C6.5,4 8,11 4.5,12 C8,13 6.5,20 9,20 M15,4 C17.5,4 16,11 19.5,12 C16,13 17.5,20 15,20");
        public static Geometry Breakpoint { get; } = Parse("M12,6 A6,6 0 1 1 11.99,6 Z");
        public static Geometry BreakpointsOff { get; } = Parse("M12,6 A6,6 0 1 1 11.99,6 Z M4.5,19.5 L19.5,4.5");
        public static Geometry Checklist { get; } = Parse("M4,6 L5.5,7.5 L8.5,4.5 M12,6 H20 M4,12 L5.5,13.5 L8.5,10.5 M12,12 H20 M4,18 L5.5,19.5 L8.5,16.5 M12,18 H20");
        public static Geometry Compare { get; } = Parse("M4,8 H19 M15,4 L19,8 L15,12 M20,16 H5 M9,12 L5,16 L9,20");
        public static Geometry Down { get; } = Parse("M12,5 V19 M6,13 L12,19 L18,13");
        public static Geometry First { get; } = Parse("M4.5,5 V19 M12.5,6 L7.5,12 L12.5,18 M19.5,6 L14.5,12 L19.5,18");
        public static Geometry Fit { get; } = Parse("M4,9 V4 H9 M15,4 H20 V9 M20,15 V20 H15 M9,20 H4 V15");
        public static Geometry Help { get; } = Parse("M12,3.5 A8.5,8.5 0 1 1 11.99,3.5 Z M9.5,9.5 A2.5,2.5 0 1 1 12,12.2 V13.5 M12,16.3 V16.4");
        public static Geometry Layout { get; } = Parse("M4,4 H10 V10 H4 Z M14,14 H20 V20 H14 Z M10,7 H17 V14");
        public static Geometry Link { get; } = Parse("M9.5,14.5 L14.5,9.5 M11,7.5 L13.5,5 A3.9,3.9 0 0 1 19,10.5 L16.5,13 M13,16.5 L10.5,19 A3.9,3.9 0 0 1 5,13.5 L7.5,11");
        public static Geometry Moon { get; } = Parse("M19.5,14.5 A8,8 0 1 1 9.5,4.5 A6.5,6.5 0 0 0 19.5,14.5 Z");
        public static Geometry More { get; } = Parse("M5,11.3 A0.7,0.7 0 1 1 4.99,11.3 Z M12,11.3 A0.7,0.7 0 1 1 11.99,11.3 Z M19,11.3 A0.7,0.7 0 1 1 18.99,11.3 Z");
        public static Geometry Next { get; } = Parse("M6,5 L15,12 L6,19 Z M18.5,5 V19");
        public static Geometry Pause { get; } = Parse("M8,5 V19 M16,5 V19");
        public static Geometry Power { get; } = Parse("M12,3.5 V11 M7,6.5 A7.5,7.5 0 1 0 17,6.5");
        public static Geometry Previous { get; } = Parse("M18,5 L9,12 L18,19 Z M5.5,5 V19");
        public static Geometry Redo { get; } = Parse("M15,5.5 L19.5,10 L15,14.5 M19.5,10 H9.5 A4.5,4.5 0 0 0 9.5,19 H13.5");
        public static Geometry Stop { get; } = Parse("M6,6 H18 V18 H6 Z");
        public static Geometry Sun { get; } = Parse("M12,8 A4,4 0 1 1 11.99,8 Z M12,2.5 V4.5 M12,19.5 V21.5 M2.5,12 H4.5 M19.5,12 H21.5 M5.3,5.3 L6.7,6.7 M17.3,17.3 L18.7,18.7 M18.7,5.3 L17.3,6.7 M6.7,17.3 L5.3,18.7");
        public static Geometry Undo { get; } = Parse("M9,5.5 L4.5,10 L9,14.5 M4.5,10 H14.5 A4.5,4.5 0 0 1 14.5,19 H10.5");
        public static Geometry Unlink { get; } = Parse("M11,7.5 L13.5,5 A3.9,3.9 0 0 1 19,10.5 L16.5,13 M13,16.5 L10.5,19 A3.9,3.9 0 0 1 5,13.5 L7.5,11 M4.5,4.5 L19.5,19.5");
        public static Geometry Up { get; } = Parse("M12,19 V5 M6,11 L12,5 L18,11");
        public static Geometry ZoomIn { get; } = Parse("M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20,20 M7.5,10.5 H13.5 M10.5,7.5 V13.5");
        public static Geometry ZoomOut { get; } = Parse("M10.5,4 A6.5,6.5 0 1 1 10.49,4 Z M15.5,15.5 L20,20 M7.5,10.5 H13.5");

        private static Geometry Parse(string data)
        {
            var shape = Geometry.Parse(data);
            shape.Freeze();
            return shape;
        }
    }
}
