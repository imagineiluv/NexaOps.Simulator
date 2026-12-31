using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    /// <summary>비교 표의 한 줄. 판정과 바뀐 내용을 색으로도 가른다.</summary>
    internal sealed record SessionChangeRow(ScenarioChange Change)
    {
        public string Scenario=>$"{Change.Id} {Change.Name}";
        public string KindText=>SessionComparison.NameOf(Change.Kind);
        public VisualTone KindTone=>Change.Kind switch
        {
            ChangeKind.NewFail or ChangeKind.StillFail=>VisualTone.Danger,ChangeKind.Fixed=>VisualTone.Success,
            ChangeKind.Changed or ChangeKind.Slower or ChangeKind.NotRun=>VisualTone.Warning,_=>VisualTone.Neutral,
        };
        public string BeforeText=>ResultTable.NameOf(Change.Before);
        public VisualTone BeforeTone=>StateMark.ToneOf(Change.Before);
        public string NowText=>ResultTable.NameOf(Change.Now);
        public VisualTone NowTone=>StateMark.ToneOf(Change.Now);
        public string Notes=>string.Join("\n",Change.Notes);
    }

    /// <summary>시험 기록 두 개의 비교. 먼저 볼 시나리오가 위에 온다.</summary>
    internal sealed class SessionCompareWindow:Window
    {
        private readonly Func<RunSession,SessionComparison?> _compare;
        private readonly TextBlock _between=BenchDialogs.Heading(""),_summary=BenchDialogs.Muted(""),_differences=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,8)};
        internal ComboBox Other{get;}
        internal DataGrid Table{get;}
        internal string Differences=>_differences.Text;
        internal ButtonWidget CsvButton{get;}
        internal ButtonWidget ReportButton{get;}
        internal TextBlock Saved{get;}=BenchDialogs.Muted("");
        private SessionComparison? _shown;

        internal SessionCompareWindow(IEnumerable<RunSession> others,Func<RunSession,SessionComparison?> compare)
        {
            _compare=compare;
            Title="기록 비교";Width=900;Height=520;MinWidth=640;MinHeight=360;
            BenchDialogs.Dress(this);
            Other=new ComboBox{ItemsSource=others.ToArray(),DisplayMemberPath=nameof(RunSession.FullName)};
            AutomationProperties.SetName(Other,"비교할 기록");
            var choice=new FormFieldWidget{Label="비교할 기록",Content=Other,Margin=new Thickness(0,0,0,12)};
            _differences.SetResourceReference(TextBlock.ForegroundProperty,ThemeKeys.WarningText);
            var wrap=new Style(typeof(TextBlock));wrap.Setters.Add(new Setter(TextBlock.TextWrappingProperty,TextWrapping.Wrap));wrap.Setters.Add(new Setter(VerticalAlignmentProperty,VerticalAlignment.Center));
            TableStatusColumn Badge(string header,string text,string tone,double width)=>new(){Header=header,Binding=new Binding(text),ToneBinding=new Binding(tone),Width=width};
            Table=new DataGrid{AutoGenerateColumns=false,IsReadOnly=true};AutomationProperties.SetName(Table,"시나리오별 비교");
            Table.Columns.Add(new DataGridTextColumn{Header="시나리오",Binding=new Binding(nameof(SessionChangeRow.Scenario)),ElementStyle=wrap,Width=new DataGridLength(3,DataGridLengthUnitType.Star),MinWidth=150});
            Table.Columns.Add(Badge("변화",nameof(SessionChangeRow.KindText),nameof(SessionChangeRow.KindTone),120));
            Table.Columns.Add(Badge("앞 기록",nameof(SessionChangeRow.BeforeText),nameof(SessionChangeRow.BeforeTone),105));
            Table.Columns.Add(Badge("뒤 기록",nameof(SessionChangeRow.NowText),nameof(SessionChangeRow.NowTone),105));
            Table.Columns.Add(new DataGridTextColumn{Header="참고",Binding=new Binding(nameof(SessionChangeRow.Notes)),ElementStyle=wrap,Width=new DataGridLength(4,DataGridLengthUnitType.Star),MinWidth=150});
            // 먼저 볼 시나리오가 위에 오는 순서로 연다. 정렬은 창을 닫으면 잊는다.
            TableMemory.Follow(this,Table,"SessionCompare",keepsSort:false);
            var root=new DockPanel{Margin=new Thickness(18)};
            var close=BenchDialogs.Button("닫기",null,Close);close.IsCancel=true;
            CsvButton=BenchDialogs.Button("CSV",Icons.Save,()=>Save("CSV (*.csv)|*.csv","csv",compared=>CsvText.Build(ComparisonReport.CsvHeaders,ComparisonReport.CsvRows(compared))));
            AutomationProperties.SetName(CsvButton,"비교를 CSV로 저장");
            ReportButton=BenchDialogs.Button("HTML 보고서",Icons.File,()=>Save("HTML (*.html)|*.html","html",ComparisonReport.Html));
            var bottom=new DockPanel();var footer=BenchDialogs.Footer(BenchDialogs.HelpButton(this),CsvButton,ReportButton,close);DockPanel.SetDock(footer,Dock.Right);bottom.Children.Add(footer);
            Saved.VerticalAlignment=VerticalAlignment.Center;Saved.Margin=new Thickness(3,10,12,0);Saved.TextWrapping=TextWrapping.NoWrap;Saved.TextTrimming=TextTrimming.CharacterEllipsis;bottom.Children.Add(Saved);
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            foreach(UIElement part in new UIElement[]{choice,_between,_summary,_differences}){DockPanel.SetDock(part,Dock.Top);root.Children.Add(part);}
            root.Children.Add(Table);Content=root;
            Other.SelectionChanged+=(_,_)=>Fill();
            Other.SelectedIndex=0;
        }

        private void Fill()
        {
            if(Other.SelectedItem is not RunSession other||_compare(other) is not { } result)return;
            _shown=result;Saved.Text="";
            _between.Text=$"{result.Before.Name} → {result.Now.Name}";
            _summary.Text=result.Text;
            _differences.Text=string.Join("\n",result.Differences);_differences.Visibility=result.Differences.Count>0?Visibility.Visible:Visibility.Collapsed;
            Table.ItemsSource=result.Changes.Select(change=>new SessionChangeRow(change)).ToArray();
        }

        private void Save(string filter,string extension,Func<SessionComparison,string> build)
        {
            if(_shown is not { } compared||BenchDialogs.SaveText(this,filter,ComparisonReport.FileNameOf(compared,extension),build(compared)) is not { } path)return;
            Saved.Text=$"저장 완료: {Path.GetFileName(path)}";Saved.ToolTip=path;
        }
    }
}
