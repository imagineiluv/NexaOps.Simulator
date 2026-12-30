using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaTestBench.Runs;

namespace NexaTestBench.Wpf;

public partial class ResultPage : UserControl
{
    public ResultPage()=>InitializeComponent();
    private BenchViewModel Model=>(BenchViewModel)DataContext;
    private Window Owner=>Window.GetWindow(this);
    private void NewSession(object sender,RoutedEventArgs e)=>Model.NewSession();
    private void SaveMetadata(object sender,RoutedEventArgs e)=>Model.SaveMetadata();
    private void Delete(object sender,RoutedEventArgs e)=>Model.DeleteSession();
    private void Import(object sender,RoutedEventArgs e)
    {
        var dialog=new OpenFileDialog{Filter="시험 기록 (*.json)|*.json"};
        if(dialog.ShowDialog(Owner)==true)Model.ImportResult(dialog.FileName);
    }
    private void Csv(object sender,RoutedEventArgs e)=>Save(Model.ResultCsv(),"CSV (*.csv)|*.csv","results.csv");
    private void Html(object sender,RoutedEventArgs e)=>Save(Model.ResultHtml(),"HTML (*.html)|*.html","results.html");
    private void Save(string text,string filter,string name)
    {
        if(string.IsNullOrEmpty(text))return;
        var dialog=new SaveFileDialog{Filter=filter,FileName=name};
        if(dialog.ShowDialog(Owner)!=true)return;
        try{File.WriteAllText(dialog.FileName,text);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){MessageBox.Show(Owner,ex.Message,"저장 실패");}
    }
    private void Chart(object sender,RoutedEventArgs e)
    {
        if(Model.ShowResultChart()&&Owner is MainWindow window)window.SelectScenario();
    }
    private void Compare(object sender,RoutedEventArgs e)
    {
        if(Model.SelectedSession is null)return;
        var panel=new DockPanel{Margin=new Thickness(15)};
        var picker=new ComboBox {ItemsSource=Model.Sessions.Where(session=>session!=Model.SelectedSession),DisplayMemberPath="FullName"};
        DockPanel.SetDock(picker,Dock.Top);panel.Children.Add(picker);
        var result=new TextBox{IsReadOnly=true,TextWrapping=TextWrapping.Wrap,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
        panel.Children.Add(result);
        picker.SelectionChanged+=(_,_)=>{
            if(picker.SelectedItem is RunSession other && Model.CompareSession(other) is { } comparison)
                result.Text=comparison.Text+"\n"+string.Join("\n",comparison.Differences)+"\n"+string.Join("\n",comparison.Changes.Select(change=>$"{change.Id} {change.Name} · {SessionComparison.NameOf(change.Kind)} · {ResultTable.NameOf(change.Before)} → {ResultTable.NameOf(change.Now)}\n{string.Join("\n",change.Notes)}"));
        };
        var window=new Window{Title="기록 비교",Width=720,Height=480,Owner=Owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,Content=panel};
        picker.SelectedIndex=0;window.ShowDialog();
    }
    private void TraceCompare(object sender,RoutedEventArgs e)
    {
        if(Model.Profile is not { } profile || Model.Mode is not { } mode)return;
        new TraceCompareWindow(profile.Profile,mode,Model.SelectedWirePath){Owner=Owner}.ShowDialog();
    }
}
