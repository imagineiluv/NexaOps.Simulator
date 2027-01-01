using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.Desktop.Tests.MainScreenTests;
using static NexaTestBench.Desktop.Tests.WorkflowGroupTests;

namespace NexaTestBench.Desktop.Tests
{
    /// <summary>결과, 연결 화면의 배지와 단추.</summary>
    public sealed class PageWidgetTests
    {
        [Fact]
        public void Result_page_shows_verdicts_as_badges_and_locks_what_needs_a_record()=>PreviewTests.OnSta(()=>
        {
            using var fixture=new Fixture();var model=fixture.Model;
            var (window,panel)=Open(model);Assert.IsType<TabControl>(window.FindName("Tabs")).SelectedIndex=2;Layout(panel);
            var page=Visuals(panel).OfType<ResultPage>().Single();
            T Part<T>(string name) where T:FrameworkElement=>Assert.IsAssignableFrom<T>(page.FindName(name));
            string[] locked=new[]{"CsvButton","PdfButton","ExcelButton","HtmlButton","CompareButton","DeleteSessionButton","SaveSessionButton","ShowRunButton"};
            Assert.All(locked,name=>Assert.False(Part<ButtonWidget>(name).IsEnabled,name));
            Assert.Equal(Visibility.Collapsed,Part<StateBadge>("ResultBadge").Visibility);
            Assert.NotEmpty(Appearance.GetPlaceholder(Part<TextBox>("SessionSearch"))!);

            Run(model,"A1",StepResult.Fail);Run(model,"A3",StepResult.Pass);
            var results=Visuals(page).OfType<DataGrid>().Single(grid=>AutomationProperties.GetName(grid)=="시나리오 결과");
            results.SelectedItem=results.Items.OfType<ResultDisplay>().Single(row=>row.Id=="A1");Layout(panel);
            Assert.Equal(new[] { "CompareButton" },locked.Where(name=>!Part<ButtonWidget>(name).IsEnabled));
            Assert.Equal(("NG",VisualTone.Danger),(Part<StateBadge>("ResultBadge").Text,Part<StateBadge>("ResultBadge").Tone));
            var cells=Visuals(page).OfType<StatusBadgeWidget>().Where(badge=>badge.DataContext is ResultDisplay).ToDictionary(badge=>((ResultDisplay)badge.DataContext).Id);
            Assert.Equal(("NG",VisualTone.Danger),(cells["A1"].Text,cells["A1"].Tone));
            Assert.Equal(("OK",VisualTone.Success),(cells["A3"].Text,cells["A3"].Tone));
            Assert.Equal(("미실행",VisualTone.Neutral),(cells["B1"].Text,cells["B1"].Tone));
            var step=Visuals(page).OfType<StatusBadgeWidget>().Single(badge=>badge.DataContext is ResultStepDisplay);
            Assert.Equal(("NG",VisualTone.Danger),(step.Text,step.Tone));
            Capture(panel,"page-result-light");BenchTheme.Apply(window,true);Layout(panel);Capture(panel,"page-result-dark");

            // 시험하지 않은 시나리오에는 워크플로우에 보일 것이 없다.
            results.SelectedItem=results.Items.OfType<ResultDisplay>().Single(row=>row.Id=="B1");Assert.False(Part<ButtonWidget>("ShowRunButton").IsEnabled);
            model.NewSession();Assert.True(Part<ButtonWidget>("CompareButton").IsEnabled);
            window.Close();
        });

        [Fact]
        public void Link_page_lists_each_link_once_and_an_unread_signal_is_neither_OFF_nor_a_warning()=>PreviewTests.OnSta(()=>
        {
            string folder=TestBcl.TempFolder("link-page-").FullName;
            try
            {
                var fake=new LinkTests.SignalFake();
                var model=new BenchViewModel(Path.Combine(AppContext.BaseDirectory,"profiles"),folder,_=>fake,action=>action()){Confirm=(_,_)=>true};
                Assert.True(model.Open(Path.Combine(AppContext.BaseDirectory,"profiles","indexer.json")));
                model.Mode=model.Modes.First(mode=>LinkSetup.For(model.Profile!.Profile,mode) is var setups&&setups.Any(setup=>setup.Role==LinkRole.None)&&setups.Any(setup=>setup.Link.Signals&&setup.Role!=LinkRole.None));
                var (window,panel)=Open(model);Assert.IsType<TabControl>(window.FindName("Tabs")).SelectedIndex=0;Layout(panel);RunTests.Settle();Layout(panel);
                var page=Visuals(panel).OfType<LinkPage>().Single();
                ((DataGrid)page.FindName("LinkTable")).SelectedItem=model.Links.First(row=>row.Item.Setup.Link.Signals&&row.Item.Setup.Role!=LinkRole.None);Layout(panel);RunTests.Settle();Layout(panel);
                Assert.Equal(model.Links.Count,Visuals(page).OfType<StatusBadgeWidget>().Count(badge=>badge.DataContext is LinkRow));
                Assert.DoesNotContain(Visuals(page),item=>item is ListBoxItem{DataContext:LinkRow});
                Assert.All(model.Links,row=>Assert.Equal(row.State=="필요 없음"?"없음":row.Item.Setup.Address,row.Address));
                Assert.Contains(model.Links,row=>row.Address=="없음");

                (string Text,Brush Back) Pill(string signal)=>Visuals(page).OfType<Border>().Where(border=>border.Name=="SignalPill"&&border.DataContext is SignalValue value&&value.Name==signal)
                    .Select(border=>(((TextBlock)border.Child).Text,border.Background)).Single();
                string[] names=model.Signals.Take(3).Select(signal=>signal.Name).ToArray();
                Assert.All(names,name=>Assert.Equal(("읽지 않음",Colors.Transparent),(Pill(name).Text,((SolidColorBrush)Pill(name).Back).Color)));
                model.Connect(model.Links.First(row=>row.Item.Setup.Link.Signals));fake.Report(names[0],true);Layout(panel);Capture(panel,"page-link-on-light");
                Assert.Equal("ON",Pill(names[0]).Text);Assert.Equal("읽지 않음",Pill(names[1]).Text);
                fake.Report(names[0],false);Layout(panel);
                Assert.Equal("OFF",Pill(names[0]).Text);Assert.NotEqual(Colors.Transparent,((SolidColorBrush)Pill(names[0]).Back).Color);
                fake.Report(names[0],true);BenchTheme.Apply(window,true);Layout(panel);Capture(panel,"page-link-dark");
                window.Close();model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            finally{SynchronizationContext.SetSynchronizationContext(null);Directory.Delete(folder,true);}
        });
    }
}
