using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaEmulator.Desktop;
using NexaTestBench.Core;
using NexaTestBench.Traces;

namespace NexaTestBench.Desktop
{
    internal sealed class LogInput : StackPanel
    {
        private const string Empty="파일이나 폴더를 고르거나 여기에 끌어 놓기";
        private string[] _paths=Array.Empty<string>();
        private readonly TextBlock _path=BenchDialogs.Muted(Empty);
        private readonly TextBox _since=TimeBox("시작","처음부터"),_until=TimeBox("종료","끝까지");
        internal TextBox SinceBox=>_since;
        public LogInput(string title)
        {
            var pick=new DockPanel{LastChildFill=false,Margin=new Thickness(0,0,0,2)};
            var name=BenchDialogs.Heading(title);name.VerticalAlignment=VerticalAlignment.Center;pick.Children.Add(name);
            var files=BenchDialogs.Button("파일",Icons.File);System.Windows.Automation.AutomationProperties.SetName(files,$"{title} 파일 선택");
            files.Click+=(_,_)=>{var dialog=new OpenFileDialog{Multiselect=true,Filter="로그 파일|*.log;*.txt;*.csv;*.json;*.jsonl|모든 파일|*.*"};if(dialog.ShowDialog(Window.GetWindow(this))==true)SetPaths(dialog.FileNames);};
            var folder=BenchDialogs.Button("폴더",Icons.FolderOpen);System.Windows.Automation.AutomationProperties.SetName(folder,$"{title} 폴더 선택");
            folder.Click+=(_,_)=>{if(FolderPicker.Pick(Window.GetWindow(this)!,$"{title} 폴더 선택",null) is string picked)SetPaths(new[] { picked });};
            pick.Children.Add(files);pick.Children.Add(folder);Children.Add(pick);Children.Add(_path);
            var times=new WrapPanel{Margin=new Thickness(3,0,3,8)};
            // 이름과 칸을 묶어 두어, 좁은 창에서 줄이 바뀌어도 떨어지지 않는다.
            foreach(var (text,box) in new[]{("시작",_since),("종료",_until)})
            {
                var pair=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,12,4)};
                pair.Children.Add(new TextBlock{Text=text,Margin=new Thickness(0,0,6,0),VerticalAlignment=VerticalAlignment.Center});pair.Children.Add(box);times.Children.Add(pair);
            }
            Children.Add(times);
            // 투명한 바탕이 있어야 글자 사이의 빈자리에서도 끌어 놓기를 받는다. 시각 칸이 먼저 거절하지 않게 미리 받는다.
            AllowDrop=true;Background=System.Windows.Media.Brushes.Transparent;
            PreviewDragEnter+=Over;PreviewDragOver+=Over;
            PreviewDragLeave+=(_,_)=>Background=System.Windows.Media.Brushes.Transparent;
            PreviewDrop+=(_,e)=>
            {
                Background=System.Windows.Media.Brushes.Transparent;
                if(!TakeDrop(e.Data))return;
                e.Handled=true;
            };
        }

        private void Over(object sender,DragEventArgs e)
        {
            if(!e.Data.GetDataPresent(DataFormats.FileDrop))return;
            e.Effects=DragDropEffects.Copy;e.Handled=true;SetResourceReference(BackgroundProperty,"Nx.AccentSoft");
        }

        /// <summary>끌어 놓은 파일과 폴더를 고른 것으로 한다. 파일이 아니면 받지 않는다.</summary>
        internal bool TakeDrop(IDataObject data)
        {
            if(data.GetData(DataFormats.FileDrop) is not string[] { Length:>0 } paths)return false;
            SetPaths(paths);return true;
        }
        private static TextBox TimeBox(string name,string whenEmpty)
        {
            var box=new TextBox{Width=165,ToolTip="예: 14:00, 2026-12-30 14:00:05"};
            Appearance.SetPlaceholder(box,whenEmpty);System.Windows.Automation.AutomationProperties.SetName(box,$"{name} 시각");
            return box;
        }
        public event Action? Changed;
        internal void SetPaths(string[] paths){_paths=paths;_path.Text=paths.Length==0?Empty:string.Join("\n",paths);Changed?.Invoke();}
        public TraceSide Value=>new(_paths,_since.Text,_until.Text);
    }

    /// <summary>비교 표의 한 줄. 판정은 색 있는 배지로 보인다.</summary>
    internal sealed record CompareRow(TraceVerdict Verdict,string At,string Text,string Place)
    {
        public string VerdictText=>TraceText.NameOf(Verdict);
        public VisualTone Tone=>ToneOf(Verdict);
        public static VisualTone ToneOf(TraceVerdict verdict)=>verdict switch
        {
            TraceVerdict.Different=>VisualTone.Danger,TraceVerdict.Unknown or TraceVerdict.Caution=>VisualTone.Warning,TraceVerdict.Same=>VisualTone.Success,_=>VisualTone.Neutral,
        };
    }

    internal sealed class TraceCompareWindow : Window
    {
        private sealed record Choice(TraceVerdict? Verdict,string Text){public override string ToString()=>Text;}

        private readonly ComboBox _show=new(){MinWidth=160};
        private readonly DockPanel _filter=new(){Margin=new Thickness(0,0,0,6),Visibility=Visibility.Collapsed,LastChildFill=false};
        private readonly StatusBadgeWidget _verdict=new(){Visibility=Visibility.Collapsed,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(3,0,8,0)};
        private CompareRow[] _rows=Array.Empty<CompareRow>();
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
            foreach(var button in new[]{_compare,_save,BenchDialogs.HelpButton(this)}){DockPanel.SetDock(button,Dock.Right);bottom.Children.Add(button);}
            bottom.Children.Add(_verdict);bottom.Children.Add(_note);DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            _filter.Children.Add(new TextBlock{Text="판정",Margin=new Thickness(3,0,0,0),VerticalAlignment=VerticalAlignment.Center});_filter.Children.Add(_show);
            System.Windows.Automation.AutomationProperties.SetName(_show,"보일 판정");
            _show.SelectionChanged+=(_,_)=>_grid.ItemsSource=_show.SelectedItem is Choice { Verdict:{ } only }?_rows.Where(row=>row.Verdict==only).ToArray():_rows;
            DockPanel.SetDock(_filter,Dock.Top);root.Children.Add(_filter);
            _grid.Columns.Add(new TableStatusColumn{Header="판정",Binding=new System.Windows.Data.Binding(nameof(CompareRow.VerdictText)),ToneBinding=new System.Windows.Data.Binding(nameof(CompareRow.Tone)),Width=115});
            foreach(var (label,binding,width) in new[]{("시각","At",160.0),("내용","Text",450.0),("위치","Place",220.0)})
                _grid.Columns.Add(new DataGridTextColumn{Header=label,Binding=new System.Windows.Data.Binding(binding),Width=width});
            _grid.Columns[2].Width=new DataGridLength(1,DataGridLengthUnitType.Star);_grid.Columns[2].MinWidth=240;
            TableMemory.Follow(this,_grid,"TraceCompare",keepsSort:false);
            root.Children.Add(_grid);Content=root;
            if(candidate is not null)_after.SetPaths(new[] { candidate });
            Closed+=(_,_)=>_closed=true;
            _compare.Click+=async (_,_)=>{
                var before=_before.Value;var after=_after.Value;
                if(before.Places.Count==0||after.Places.Count==0){_note.Text="기준 로그와 시험 로그 모두 필요";return;}
                _compare.IsLoading=true;_compare.IsEnabled=_save.IsEnabled=false;_note.Text="로그 읽는 중";_verdict.Visibility=Visibility.Collapsed;
                var compared=await Task.Run(()=>TraceSide.Compare(profile,mode,before,after,DateTimeOffset.Now,TimeZoneInfo.Local));
                if(_closed)return;
                _compare.IsLoading=false;_compare.IsEnabled=true;_result=compared.Result;
                Present((_result is null?Array.Empty<CompareRow>():TraceReport.Table(_result,TimeZoneInfo.Local).Select(line=>new CompareRow(line.Verdict,line.At,line.Text,line.Place))).ToArray());
                if(_result is null){_note.Text=compared.Problem;return;}
                _verdict.Text=TraceText.NameOf(_result.Verdict);_verdict.Tone=CompareRow.ToneOf(_result.Verdict);_verdict.Visibility=Visibility.Visible;
                // 전체 판정은 배지에 있으므로 요약에서는 앞의 판정 이름을 뺀다.
                _note.Text=TraceReport.Summary(_result)[(_verdict.Text.Length+2)..]+" "+TraceReport.NotCompared(_result);_save.IsEnabled=true;
            };
            _save.Click+=(_,_)=>{
                if(_result is null)return;
                var dialog=new SaveFileDialog{Filter="HTML (*.html)|*.html",FileName="trace-comparison.html"};
                if(dialog.ShowDialog(this)==true)
                    try{File.WriteAllText(dialog.FileName,TraceReport.Html(_result,profile.Name,TimeZoneInfo.Local,DateTimeOffset.Now));}
                    catch(Exception error) when(error is IOException or UnauthorizedAccessException){_note.Text="저장 실패: "+FileTrouble.Of(error,"다시 저장",elsewhere:true);}
            };
        }

        internal LogInput Before=>_before;
        internal LogInput After=>_after;
        internal ButtonWidget CompareButton=>_compare;
        internal ComboBox ShownVerdict=>_show;
        internal DataGrid Table=>_grid;

        /// <summary>표를 채우고, 나온 판정만 심한 것부터 고를 수 있게 한다.</summary>
        private void Present(CompareRow[] rows)
        {
            _rows=rows;
            _show.ItemsSource=new[]{new Choice(null,$"모두 {rows.Length:N0}건")}.Concat(rows.GroupBy(row=>row.Verdict).OrderByDescending(group=>group.Key)
                .Select(group=>new Choice(group.Key,$"{TraceText.NameOf(group.Key)} {group.Count():N0}건"))).ToArray();
            _show.SelectedIndex=0;_grid.ItemsSource=rows;
            _filter.Visibility=rows.Length>0?Visibility.Visible:Visibility.Collapsed;
        }
    }
}
