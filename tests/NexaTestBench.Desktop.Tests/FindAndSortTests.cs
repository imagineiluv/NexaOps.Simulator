using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using Xunit;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>찾기 칸과 표의 정렬, 다시 켰을 때 남는 거르기를 본다. 창은 화면에 띄우지 않는다.</summary>
    public sealed class FindAndSortTests
    {
        [Fact]
        public void Numbers_inside_text_are_compared_by_size()
        {
            var sorted=new[]{"S10","S2","S02-1","S1","S2-10","S2-9","S"}.OrderBy(TableMemory.OrderOf,StringComparer.InvariantCulture).ToArray();
            Assert.Equal(new[]{"S","S1","S2","S02-1","S2-9","S2-10","S10"},sorted);
        }

        [Fact]
        public void A_sorted_table_stays_sorted_when_a_new_result_arrives()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=MainScreenTests.Open(model);
            ((TabControl)window.FindName("Tabs")).SelectedIndex=2;
            MainScreenTests.Run(model,"A1",StepResult.Pass);Show(panel);
            var grid=Tables(panel).Single(table=>table.Name=="ResultList");
            string[] Ids()=>grid.Items.Cast<ResultDisplay>().Select(row=>row.Id).ToArray();
            string[] first=Ids();Assert.True(first.Length>3);

            Click(grid,"번호");Assert.Equal(first.OrderBy(id=>id),Ids());
            Click(grid,"번호");string[] down=Ids();Assert.Equal(first.OrderByDescending(id=>id),down);
            MainScreenTests.Run(model,"A3",StepResult.Fail);Show(panel);
            Assert.Equal(down,Ids());Assert.Equal(System.ComponentModel.ListSortDirection.Descending,Column(grid,"번호").SortDirection);
            Capture(panel,"result-sorted-light");
            // 오래 걸린 것부터 보면 시험하지 않은 줄은 아래에 있다.
            Click(grid,"시간");Click(grid,"시간");Assert.Equal(new[]{"A1","A3"},Ids().Take(2).OrderBy(id=>id));
            Column(grid,"시나리오").Width=333;
            window.Close();

            // 다시 켜도 고른 정렬과 열 너비가 남는다.
            var (again,screen)=MainScreenTests.Open(model);((TabControl)again.FindName("Tabs")).SelectedIndex=2;Show(screen);
            var table=Tables(screen).Single(item=>item.Name=="ResultList");
            Assert.Equal(System.ComponentModel.ListSortDirection.Descending,Column(table,"시간").SortDirection);Assert.Equal(333,Column(table,"시나리오").Width.Value);
            Assert.Equal(new[]{"A1","A3"},table.Items.Cast<ResultDisplay>().Select(row=>row.Id).Take(2).OrderBy(id=>id));
            again.Close();
        });

        [Fact]
        public void The_find_key_goes_to_the_search_box_of_the_screen_in_view()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var (window,_)=MainScreenTests.Open(fixture.Model);
            Assert.Equal("ScenarioSearch",window.SearchNow()?.Name);
            window.ShowLinks();Assert.Equal("LogSearch",window.SearchNow()?.Name);
            window.ShowSimulatorSettings();Assert.Null(window.SearchNow());
            ((TabControl)window.FindName("Tabs")).SelectedIndex=2;Assert.Equal("SessionSearch",window.SearchNow()?.Name);
            window.Close();
        });

        [Fact]
        public void The_chosen_verdict_is_remembered()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;var memory=new WindowPrefs();
            model.ResultFilter=model.ResultFilters.Single(choice=>choice.Filter==ResultFilter.Fail);model.RememberChoices(memory);
            Assert.Equal("Fail",memory.ResultFilter);
            model.ResultFilter=model.ResultFilters[0];model.RestoreChoices(memory);Assert.Equal(ResultFilter.Fail,model.ResultFilter.Filter);
            memory.ResultFilter="없는 이름";model.ResultFilter=model.ResultFilters[0];model.RestoreChoices(memory);Assert.Equal(ResultFilter.All,model.ResultFilter.Filter);
        });

        private static void Show(FrameworkElement panel){MainScreenTests.Layout(panel);RunTests.Settle();MainScreenTests.Layout(panel);}
        private static DataGridColumn Column(DataGrid grid,string header)=>grid.Columns.Single(column=>Equals(column.Header,header));
        private static void Click(DataGrid grid,string header)
        {
            var target=Under(grid).OfType<DataGridColumnHeader>().Single(item=>item.Column==Column(grid,header));
            typeof(ButtonBase).GetMethod("OnClick",BindingFlags.Instance|BindingFlags.NonPublic)!.Invoke(target,null);
            RunTests.Settle();
        }
        private static IEnumerable<DataGrid> Tables(DependencyObject root)=>Under(root).OfType<DataGrid>();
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
