using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;

namespace NexaTestBench.Wpf;

/// <summary>One-way display of the current mode's explicit batch exclusions.</summary>
public sealed class ScenarioSkippedConverter:IMultiValueConverter
{
    public object Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
        =>values.Length==2&&values[0] is string id&&values[1] is IEnumerable<string> skipped&&skipped.Contains(id,StringComparer.Ordinal);
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)
        =>targetTypes.Select(_=>Binding.DoNothing).ToArray();
}

/// <summary>시나리오 카드에 붙일 마지막 판정. 시험한 적이 없으면 없다.</summary>
public sealed class ScenarioMarkConverter:IMultiValueConverter
{
    public object? Convert(object[] values,Type targetType,object parameter,CultureInfo culture)
        =>values.Length==2&&values[0] is string id&&values[1] is IReadOnlyDictionary<string,StateMark> marks?marks.GetValueOrDefault(id):null;
    public object[] ConvertBack(object value,Type[] targetTypes,object parameter,CultureInfo culture)
        =>targetTypes.Select(_=>Binding.DoNothing).ToArray();
}

public partial class MainWindow
{
    private void ToggleBatchSkip(object sender,RoutedEventArgs e)
    {
        if(sender is not SkipToggle skip||skip.Tag is not string id)return;
        if(!Model.SetScenarioSkipped(id,skip.IsChecked==true))
            BindingOperations.GetMultiBindingExpression(skip,SkipToggle.IsCheckedProperty)?.UpdateTarget();
    }
    private void ClearBatchSkips(object sender,RoutedEventArgs e)=>Model.ClearScenarioSkips();
    private async void GroupBatchRun(object sender,RoutedEventArgs e)
    {
        StopPreview();await Model.RunGroupAsync();
    }
    private void ShowBatchSummary(object sender,RoutedEventArgs e)
    {
        if(Model.LastBatch is not { } summary)return;
        var window=new Window
        {
            Title="최근 배치 결과 (SKIP과 실행 기록 구분)",Width=790,Height=480,Owner=this,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Content=new TextBox{Text=summary.Detail,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,AcceptsReturn=true,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Padding=new Thickness(14)}
        };
        window.ShowDialog();
    }
}
