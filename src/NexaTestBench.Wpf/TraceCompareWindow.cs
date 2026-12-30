using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaTestBench.Core;
using NexaTestBench.Traces;

namespace NexaTestBench.Wpf;

internal sealed class LogInput : StackPanel
{
    private string[] _paths=[];
    private readonly TextBlock _path=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(4)};
    private readonly TextBox _since=new(){Width=180},_until=new(){Width=180};
    public LogInput(string title)
    {
        Children.Add(new TextBlock{Text=title,FontWeight=FontWeights.Bold,Margin=new Thickness(4)});
        var pick=new WrapPanel();
        var files=new Button{Content="로그 파일 선택",Margin=new Thickness(3)};
        files.Click+=(_,_)=>{var dialog=new OpenFileDialog{Multiselect=true,Filter="로그 파일|*.log;*.txt;*.csv;*.json;*.jsonl|모든 파일|*.*"};if(dialog.ShowDialog(Window.GetWindow(this))==true)SetPaths(dialog.FileNames);};
        var folder=new Button{Content="폴더 선택",Margin=new Thickness(3)};
        folder.Click+=(_,_)=>{var dialog=new OpenFolderDialog();if(dialog.ShowDialog(Window.GetWindow(this))==true)SetPaths([dialog.FolderName]);};
        pick.Children.Add(files);pick.Children.Add(folder);Children.Add(pick);Children.Add(_path);
        var times=new WrapPanel{Margin=new Thickness(4)};
        times.Children.Add(new TextBlock{Text="시작",VerticalAlignment=VerticalAlignment.Center});times.Children.Add(_since);
        times.Children.Add(new TextBlock{Text="종료",Margin=new Thickness(8,0,0,0),VerticalAlignment=VerticalAlignment.Center});times.Children.Add(_until);Children.Add(times);
    }
    public event Action? Changed;
    internal void SetPaths(string[] paths){_paths=paths;_path.Text=string.Join("\n",paths);Changed?.Invoke();}
    public TraceSide Value=>new(_paths,_since.Text,_until.Text);
}

internal sealed class TraceCompareWindow : Window
{
    private readonly LogInput _before=new("기준 로그"),_after=new("시험 로그");
    private readonly TextBlock _note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(6)};
    private readonly DataGrid _grid=new(){IsReadOnly=true,AutoGenerateColumns=false,EnableRowVirtualization=true};
    private readonly Button _compare=new(){Content="비교",Margin=new Thickness(4)},_save=new(){Content="HTML 저장",Margin=new Thickness(4),IsEnabled=false};
    private TraceComparison? _result;
    private bool _closed;
    public TraceCompareWindow(Profile profile,TestMode mode,string? candidate=null)
    {
        Title="통신 로그 비교";Width=1000;Height=680;WindowStartupLocation=WindowStartupLocation.CenterOwner;FontSize=14;
        var root=new DockPanel{Margin=new Thickness(10)};
        var inputs=new Grid();inputs.ColumnDefinitions.Add(new());inputs.ColumnDefinitions.Add(new());Grid.SetColumn(_after,1);inputs.Children.Add(_before);inputs.Children.Add(_after);
        DockPanel.SetDock(inputs,Dock.Top);root.Children.Add(inputs);
        var bottom=new WrapPanel();
        bottom.Children.Add(_compare);bottom.Children.Add(_save);bottom.Children.Add(_note);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        foreach(var (label,binding,width) in new[]{("판정","Verdict",105.0),("시각","At",160.0),("내용","Text",450.0),("위치","Place",220.0)})
            _grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new System.Windows.Data.Binding(binding),Width=width});
        root.Children.Add(_grid);Content=root;
        if(candidate is not null)_after.SetPaths([candidate]);
        Closed+=(_,_)=>_closed=true;
        _compare.Click+=async (_,_)=>{
            var before=_before.Value;var after=_after.Value;
            if(before.Places.Count==0||after.Places.Count==0){_note.Text="두 로그를 선택하세요.";return;}
            _compare.IsEnabled=_save.IsEnabled=false;_note.Text="로그 읽는 중";
            var compared=await Task.Run(()=>TraceSide.Compare(profile,mode,before,after,DateTimeOffset.Now,TimeZoneInfo.Local));
            if(_closed)return;
            _compare.IsEnabled=true;_result=compared.Result;
            if(_result is null){_note.Text=compared.Problem;_grid.ItemsSource=null;return;}
            _grid.ItemsSource=TraceReport.Table(_result,TimeZoneInfo.Local).ToArray();
            _note.Text=TraceReport.Summary(_result)+" "+TraceReport.NotCompared(_result);_save.IsEnabled=true;
        };
        _save.Click+=(_,_)=>{
            if(_result is null)return;
            var dialog=new SaveFileDialog{Filter="HTML (*.html)|*.html",FileName="trace-comparison.html"};
            if(dialog.ShowDialog(this)==true)
                try{File.WriteAllText(dialog.FileName,TraceReport.Html(_result,profile.Name,TimeZoneInfo.Local,DateTimeOffset.Now));}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException){_note.Text=error.Message;}
        };
    }
}
