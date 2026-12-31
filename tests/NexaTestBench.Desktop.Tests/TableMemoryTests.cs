using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using NexaTestBench.Runs;
using Xunit;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>표마다 열 너비, 순서, 숨김, 정렬이 남는지. 창은 화면에 띄우지 않는다.</summary>
    public sealed class TableMemoryTests
    {
        private static readonly string[] Dialogs={"batch","session","rehearsal","compare","replay","evidence","flow","settings"};

        [Fact]
        public void Every_table_of_a_dialog_keeps_its_columns()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var main=Main(fixture);
            var wanted=new Dictionary<string,double[]>();int number=0;
            foreach(string name in Dialogs)
            {
                var dialog=Open(name,main,fixture);
                var tables=Tables(dialog).ToArray();Assert.NotEmpty(tables);
                foreach(var table in tables)CheckNames(table);
                wanted[name]=tables.Select(_=>201d+number++).ToArray();
                foreach(var (table,width) in tables.Zip(wanted[name],(table,width)=>(table,width)))
                {
                    table.Columns[1].Width=width;
                    TableMemory.Of(table)!.SetHidden(table.Columns[2],true);
                }
                dialog.Close();
            }
            // 이름이 겹치는 표가 있으면 뒤에 닫은 창의 너비가 앞 창에 나온다.
            foreach(string name in Dialogs)
            {
                var again=Open(name,main,fixture);var tables=Tables(again).ToArray();
                Assert.Equal(wanted[name],tables.Select(table=>table.Columns[1].Width.Value));
                Assert.All(tables,table=>Assert.Equal(Visibility.Collapsed,table.Columns[2].Visibility));
                again.Close();
            }
            main.Close();

            // 프로그램을 다시 켜도 남는다.
            var next=Main(fixture);var last=Open("rehearsal",next,fixture);
            Assert.Equal(wanted["rehearsal"],Tables(last).Select(table=>table.Columns[1].Width.Value));
            last.Close();next.Close();
        });

        [Fact]
        public void Every_table_of_the_main_window_keeps_its_columns()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var main=Main(fixture);
            var tables=Tables(main).ToArray();Assert.True(tables.Length>=10,$"{tables.Length}");
            foreach(var table in tables)CheckNames(table);
            for(int i=0;i<tables.Length;i++)tables[i].Columns[1].Width=301+i;
            main.Close();
            var next=Main(fixture);
            Assert.Equal(Enumerable.Range(0,tables.Length).Select(i=>301d+i),Tables(next).Select(table=>table.Columns[1].Width.Value));
            next.Close();
        });

        [Fact]
        public void The_first_order_comes_back_where_it_has_a_meaning()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var main=Main(fixture);
            // 배치 결과는 고른 정렬로 다시 열린다.
            Sort(Open("batch",main,fixture),"결과");
            var batch=Open("batch",main,fixture);Assert.Equal(ListSortDirection.Ascending,Column(Tables(batch).Single(),"결과").SortDirection);batch.Close();

            // 리허설은 단계 순서로 다시 열린다. 열려 있는 동안에는 단계를 옮겨도 정렬이 남는다.
            var rehearsal=(PlanRehearsalWindow)Open("rehearsal",main,fixture);
            Click(rehearsal,"단계명");string[] sorted=Names(rehearsal);
            Assert.NotEqual(rehearsal.Rehearsal.Rows.Select(row=>row.Description),sorted);
            rehearsal.AdvancePlayback();
            Assert.Equal(sorted,Names(rehearsal));Assert.Equal(ListSortDirection.Ascending,Column(rehearsal.RowsGrid,"단계명").SortDirection);
            rehearsal.Close();
            var again=(PlanRehearsalWindow)Open("rehearsal",main,fixture);
            Assert.Equal(again.Rehearsal.Rows.Select(row=>row.Description),Names(again));Assert.All(again.RowsGrid.Columns,column=>Assert.Null(column.SortDirection));
            again.Close();

            // 기록 비교는 새로 NG가 된 시나리오가 위에 오도록 연다.
            Sort(Open("session",main,fixture),"시나리오");
            var session=Open("session",main,fixture);Assert.All(Tables(session).Single().Columns,column=>Assert.Null(column.SortDirection));session.Close();
            main.Close();
        });

        [Fact]
        public void A_dialog_without_the_main_window_works_as_before()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();
            var alone=DialogWidgetTests.Create("batch",fixture.Folder);new WindowInteropHelper(alone).EnsureHandle();
            Assert.Null(TableMemory.Of(Tables(alone).Single()));alone.Close();
        });

        private static MainWindow Main(Fixture fixture){var main=new MainWindow(fixture.Model);new WindowInteropHelper(main).EnsureHandle();return main;}

        private static Window Open(string name,MainWindow main,Fixture fixture)
        {
            var dialog=name=="settings"
                ?new NativeSettingsImportWindow(fixture.Model,fixture.Model.Profile!,fixture.Model.Mode!,new SimulatorWorkspace(SimulatorKind.Plc,new SimulatorProcessRunner()),new SimulatorWorkspace(SimulatorKind.Secs,new SimulatorProcessRunner()))
                :DialogWidgetTests.Create(name,fixture.Folder);
            dialog.Owner=main;new WindowInteropHelper(dialog).EnsureHandle();
            Assert.False(dialog.IsVisible);return dialog;
        }

        /// <summary>열 이름이 겹치거나 구분 글자가 들어 있으면 배치를 되살리지 못한다. 머리글 메뉴도 열 수 있어야 한다.</summary>
        private static void CheckNames(DataGrid table)
        {
            string label=System.Windows.Automation.AutomationProperties.GetName(table);
            var layout=TableMemory.Of(table);Assert.True(layout is not null,$"배치를 기억하지 않는 표: {label} {table.Name}");
            string[] names=table.Columns.Select(column=>((string)column.Header).Split('(')[0].Trim()).ToArray();
            Assert.Equal(names.Distinct(),names);Assert.All(names,name=>Assert.True(name.Length>0&&name.IndexOfAny(new[]{',','='})<0,$"{label}: {name}"));
            Assert.Equal(names,layout!.CreateMenu().Items.OfType<MenuItem>().Where(item=>item.IsCheckable).Select(item=>(string)item.Header));
        }

        private static void Sort(Window dialog,string header){Click(dialog,header);dialog.Close();}
        private static void Click(Window dialog,string header)
        {
            EmulatorShellTests.Arrange((FrameworkElement)dialog.Content,1000,600);
            var target=Under(Tables(dialog).Single()).OfType<DataGridColumnHeader>().Single(item=>Equals(item.Column?.Header,header));
            typeof(ButtonBase).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,null);
            RunTests.Settle();
        }
        private static string[] Names(PlanRehearsalWindow window)=>window.RowsGrid.Items.Cast<object>().Select(row=>(string)row.GetType().GetProperty("Name")!.GetValue(row)!).ToArray();
        private static DataGridColumn Column(DataGrid table,string header)=>table.Columns.Single(column=>Equals(column.Header,header));
        /// <summary>고르지 않은 탭 안의 표까지.</summary>
        private static IEnumerable<DataGrid> Tables(DependencyObject root)=>LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>()
            .SelectMany(child=>child is DataGrid table?new[]{table}:Tables(child));
        private static IEnumerable<DependencyObject> Under(DependencyObject root)
        {
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)
            {
                var child=VisualTreeHelper.GetChild(root,i);yield return child;
                foreach(var below in Under(child))yield return below;
            }
        }
    }
}
