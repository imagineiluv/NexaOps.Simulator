using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using Xunit;
using static NexaTestBench.Wpf.Tests.MainScreenTests;
using static NexaTestBench.Wpf.Tests.WorkflowGroupTests;

namespace NexaTestBench.Wpf.Tests;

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
        string[] locked=["CsvButton","HtmlButton","CompareButton","DeleteSessionButton","SaveSessionButton","ShowRunButton"];
        Assert.All(locked,name=>Assert.False(Part<ButtonWidget>(name).IsEnabled,name));
        Assert.Equal(Visibility.Collapsed,Part<StateBadge>("ResultBadge").Visibility);
        Assert.NotEmpty(Appearance.GetPlaceholder(Part<TextBox>("SessionSearch"))!);

        Run(model,"A1",StepResult.Fail);Run(model,"A3",StepResult.Pass);
        var results=Visuals(page).OfType<DataGrid>().Single(grid=>AutomationProperties.GetName(grid)=="시나리오 결과");
        results.SelectedItem=results.Items.OfType<ResultDisplay>().Single(row=>row.Id=="A1");Layout(panel);
        Assert.Equal(["CompareButton"],locked.Where(name=>!Part<ButtonWidget>(name).IsEnabled));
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
}
