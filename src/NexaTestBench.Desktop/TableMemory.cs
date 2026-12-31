using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using NexaOps.Common.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>표의 정렬과 열 너비, 순서, 숨김을 기억한다. 줄이 새로 들어와도 정렬이 풀리지 않는다.</summary>
    internal static class TableMemory
    {
        private static readonly DependencyProperty LayoutProperty=DependencyProperty.RegisterAttached("Layout",typeof(GridLayout),typeof(TableMemory));
        // 표는 줄 목록이 바뀌면 정렬을 버린다. 목록이 바뀔 때마다 고른 정렬을 다시 건다.
        private static readonly DependencyProperty SourceProperty=DependencyProperty.RegisterAttached("Source",typeof(object),typeof(TableMemory),
            new PropertyMetadata(null,(grid,change)=>{if(change.NewValue is not null)(grid.GetValue(LayoutProperty) as GridLayout)?.ApplySort();}));

        /// <param name="keepsSort">다음에 켤 때도 같은 정렬인지. 줄이 계속 들어오는 표는 끈다.</param>
        internal static GridLayout Keep(DataGrid grid,string name,LayoutStore store,bool keepsSort=true)
        {
            var layout=new GridLayout(grid,name,store,keepsSort);
            grid.SetValue(LayoutProperty,layout);
            BindingOperations.SetBinding(grid,SourceProperty,new Binding(nameof(DataGrid.ItemsSource)){RelativeSource=RelativeSource.Self});
            return layout;
        }

        /// <summary>글자 안의 수를 크기로 견주는 정렬 값. S2가 S10보다 앞에 온다.</summary>
        internal static string OrderOf(string text)=>Regex.Replace(text,"[0-9]+",number=>number.Value.PadLeft(10,'0'));
    }
}
