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
