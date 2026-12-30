using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Traces;

namespace NexaTestBench.Wpf;

internal sealed class LogInput : StackPanel
{
    private string[] _paths=[];
    private readonly TextBlock _path=BenchDialogs.Muted("선택한 로그 없음");
    private readonly TextBox _since=TimeBox("시작","처음부터"),_until=TimeBox("종료","끝까지");
    internal TextBox SinceBox=>_since;
    public LogInput(string title)
    {
        var pick=new DockPanel{LastChildFill=false,Margin=new Thickness(0,0,0,2)};
        var name=BenchDialogs.Heading(title);name.VerticalAlignment=VerticalAlignment.Center;pick.Children.Add(name);
        var files=BenchDialogs.Button("파일",Icons.File);System.Windows.Automation.AutomationProperties.SetName(files,$"{title} 파일 선택");
        files.Click+=(_,_)=>{var dialog=new OpenFileDialog{Multiselect=true,Filter="로그 파일|*.log;*.txt;*.csv;*.json;*.jsonl|모든 파일|*.*"};if(dialog.ShowDialog(Window.GetWindow(this))==true)SetPaths(dialog.FileNames);};
        var folder=BenchDialogs.Button("폴더",Icons.FolderOpen);System.Windows.Automation.AutomationProperties.SetName(folder,$"{title} 폴더 선택");
        folder.Click+=(_,_)=>{var dialog=new OpenFolderDialog();if(dialog.ShowDialog(Window.GetWindow(this))==true)SetPaths([dialog.FolderName]);};
        pick.Children.Add(files);pick.Children.Add(folder);Children.Add(pick);Children.Add(_path);
        var times=new WrapPanel{Margin=new Thickness(3,0,3,8)};
        times.Children.Add(new TextBlock{Text="시작",Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center});times.Children.Add(_since);
        times.Children.Add(new TextBlock{Text="종료",Margin=new Thickness(12,0,6,0),VerticalAlignment=VerticalAlignment.Center});times.Children.Add(_until);Children.Add(times);
    }
    private static TextBox TimeBox(string name,string whenEmpty)
    {
        var box=new TextBox{Width=165,ToolTip="예: 14:00, 2026-12-30 14:00:05"};
        Appearance.SetPlaceholder(box,whenEmpty);System.Windows.Automation.AutomationProperties.SetName(box,$"{name} 시각");
        return box;
    }
    public event Action? Changed;
    internal void SetPaths(string[] paths){_paths=paths;_path.Text=paths.Length==0?"선택한 로그 없음":string.Join("\n",paths);Changed?.Invoke();}
    public TraceSide Value=>new(_paths,_since.Text,_until.Text);
}

internal sealed class TraceCompareWindow : Window
{
    private readonly LogInput _before=new("기준 로그"),_after=new("시험 로그");
    private readonly TextBlock _note=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3),VerticalAlignment=VerticalAlignment.Center};
    private readonly DataGrid _grid=new(){IsReadOnly=true,AutoGenerateColumns=false,EnableRowVirtualization=true};
    private readonly ButtonWidget _compare=BenchDialogs.Button("비교",null,null,ButtonVariant.Primary),_save=BenchDialogs.Button("HTML 저장",Icons.Save);
    private TraceComparison? _result;
    private bool _closed;
    public TraceCompareWindow(Profile profile,TestMode mode,string? candidate=null)
    {
        Title="통신 로그 비교";Width=1000;Height=680;MinWidth=700;MinHeight=420;BenchDialogs.Dress(this);
        _save.IsEnabled=false;_save.DisabledReason="비교 결과 필요";
        var root=new DockPanel{Margin=new Thickness(14)};
        var inputs=new Grid();foreach(var width in new[]{new GridLength(1,GridUnitType.Star),new GridLength(24),new GridLength(1,GridUnitType.Star)})inputs.ColumnDefinitions.Add(new(){Width=width});
        Grid.SetColumn(_after,2);inputs.Children.Add(_before);inputs.Children.Add(_after);
        DockPanel.SetDock(inputs,Dock.Top);root.Children.Add(inputs);
        var bottom=new DockPanel{Margin=new Thickness(0,10,0,0)};
        foreach(var button in new[]{_compare,_save}){DockPanel.SetDock(button,Dock.Right);bottom.Children.Add(button);}
        bottom.Children.Add(_note);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        foreach(var (label,binding,width) in new[]{("판정","Verdict",105.0),("시각","At",160.0),("내용","Text",450.0),("위치","Place",220.0)})
            _grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new System.Windows.Data.Binding(binding),Width=width});
        _grid.Columns[2].Width=new DataGridLength(1,DataGridLengthUnitType.Star);_grid.Columns[2].MinWidth=240;
        root.Children.Add(_grid);Content=root;
        if(candidate is not null)_after.SetPaths([candidate]);
        Closed+=(_,_)=>_closed=true;
        _compare.Click+=async (_,_)=>{
            var before=_before.Value;var after=_after.Value;
            if(before.Places.Count==0||after.Places.Count==0){_note.Text="기준 로그와 시험 로그 모두 필요";return;}
            _compare.IsLoading=true;_compare.IsEnabled=_save.IsEnabled=false;_note.Text="로그 읽는 중";
            var compared=await Task.Run(()=>TraceSide.Compare(profile,mode,before,after,DateTimeOffset.Now,TimeZoneInfo.Local));
            if(_closed)return;
            _compare.IsLoading=false;_compare.IsEnabled=true;_result=compared.Result;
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
