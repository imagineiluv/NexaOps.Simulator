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
using NexaOps.Common.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    public partial class ResultPage : UserControl
    {
        public ResultPage()=>InitializeComponent();
        private void RevealSelection(object sender,SelectionChangedEventArgs e)
        {
            if(sender is not DataGrid grid || !ReferenceEquals(e.OriginalSource,grid) || grid.SelectedItem is not { } selected)return;
            _=grid.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,new Action(()=>
            {
                if(grid.IsLoaded && ReferenceEquals(grid.SelectedItem,selected))grid.ScrollIntoView(selected);
            }));
        }
        internal IEnumerable<GridLayout> Remember(LayoutStore store)=>new[]{TableMemory.Keep(ResultList,"Results",store),TableMemory.Keep(StepList,"ResultSteps",store),TableMemory.Keep(TimeList,"ResultTimes",store)};
        internal TextBox Search=>SessionSearch;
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
        private void Excel(object sender,RoutedEventArgs e)=>ExportReport(false);
        private void Pdf(object sender,RoutedEventArgs e)=>ExportReport(true);
        private async void ExportReport(bool pdf)
        {
            string extension=pdf?"pdf":"xlsx";
            string format=pdf?"PDF":"Excel";
            if (Model.SelectedSession is not { } session || Model.ResultFileName(extension) is not { } name) return;
            var dialog = new SaveFileDialog { Filter=$"{format} (*.{extension})|*.{extension}",FileName=name,DefaultExt="."+extension,OverwritePrompt=true };
            if (dialog.ShowDialog(Owner)!=true) return;
            var choice = pdf ? MessageBoxResult.No : MessageBox.Show(Owner,"단계 설명, 기대값, 실제값과 비고에 민감한 정보가 있을 수 있습니다. 원문을 포함하시겠습니까?\n아니요를 선택하면 해당 항목과 시나리오 이름을 가립니다. ID는 유지됩니다.",
                "Excel 시험 보고서",MessageBoxButton.YesNoCancel,MessageBoxImage.Question,MessageBoxResult.No);
            if (choice is not (MessageBoxResult.Yes or MessageBoxResult.No)) return;
            var temp=dialog.FileName+"."+Guid.NewGuid().ToString("N")+".tmp";
            try
            {
                var evidence=EvidenceReport.Capture(session,Model.ResultFilter.Filter,includeDetails:!pdf);
                var destination=dialog.FileName;
                bool replace=File.Exists(destination);
                ExcelButton.IsEnabled=PdfButton.IsEnabled=false;
                await Task.Run(() =>
                {
                    using (var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write))
                    {
                        if (pdf) EvidencePdf.Write(stream,evidence);
                        else EvidenceWorkbook.Write(stream,evidence,choice==MessageBoxResult.Yes);
                    }
                    if (replace) File.Replace(temp,destination,null);
                    else File.Move(temp,destination);
                });
            }
            catch (Exception error) { MessageBox.Show(Owner,error.Message,format+" 저장 실패"); }
            finally
            {
                ExcelButton.SetBinding(IsEnabledProperty,nameof(BenchViewModel.HasSession));
                PdfButton.SetBinding(IsEnabledProperty,nameof(BenchViewModel.HasSession));
                try { File.Delete(temp); }
                catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException)
                { MessageBox.Show(Owner,cleanup.Message,"임시 파일 정리 실패"); }
            }
        }
        private void Csv(object sender,RoutedEventArgs e)=>Save(Model.ResultCsv(),"CSV (*.csv)|*.csv","csv");
        private void Html(object sender,RoutedEventArgs e)=>Save(Model.ResultHtml(),"HTML (*.html)|*.html","html");
        private void Save(string text,string filter,string extension)
        {
            if(string.IsNullOrEmpty(text)||Model.ResultFileName(extension) is not { } name)return;
            BenchDialogs.SaveText(Owner,filter,name,text);
        }
        private void Chart(object sender,RoutedEventArgs e)
        {
            if(Model.ShowResultChart()&&Owner is MainWindow window)window.SelectScenario();
        }
        private void Compare(object sender,RoutedEventArgs e)
        {
            if(Model.SelectedSession is null)return;
            new SessionCompareWindow(Model.Sessions.Where(session=>session!=Model.SelectedSession),Model.CompareSession){Owner=Owner}.ShowDialog();
        }
        private void TraceCompare(object sender,RoutedEventArgs e)
        {
            if(Model.Profile is not { } profile || Model.Mode is not { } mode)return;
            new TraceCompareWindow(profile.Profile,mode,Model.SelectedWirePath){Owner=Owner}.ShowDialog();
        }
    }
}
