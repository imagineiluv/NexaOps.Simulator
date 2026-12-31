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
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public partial class LinkPage : UserControl
    {
        public LinkPage() => InitializeComponent();
        private BenchViewModel Model => (BenchViewModel)DataContext;

        /// <summary>통신 종류에 맞는 시뮬레이터 설정의 이름. 그런 설정이 없는 종류면 null.</summary>
        internal Func<string?,string?> SimulatorOf {get;set;}=_=>null;
        internal event Action<string>? SimulatorRequested;
        private void LinkChosen(object sender,SelectionChangedEventArgs e)
        {
            string? name=LinkTable.SelectedItem is LinkRow row?SimulatorOf(row.Item.Setup.Link.Kind):null;
            SimulatorButton.Visibility=name is null?Visibility.Collapsed:Visibility.Visible;
            SimulatorButton.ToolTip=$"{name} 설정 보기. 이 연결의 주소와 상태는 바뀌지 않음";
        }
        private void OpenSimulator(object sender,RoutedEventArgs e) { if(LinkTable.SelectedItem is LinkRow { Item: { Setup: { Link: { Kind: { } kind } } } }) SimulatorRequested?.Invoke(kind); }
        private void Connect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Connect(row); }
        private void Disconnect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Disconnect(row); }
        private void ConnectAll(object sender,RoutedEventArgs e)=>Model.ConnectAll();
        private void DisconnectAll(object sender,RoutedEventArgs e)=>Model.DisconnectAll();
        private void SaveLog(object sender,RoutedEventArgs e)
        {
            var dialog=new SaveFileDialog { Filter="CSV (*.csv)|*.csv",FileName="connection-log.csv" };
            if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
            try { File.WriteAllText(dialog.FileName,"\uFEFF"+CsvText.Build(new string?[]{"시각","연결","내용"},Model.Log.Select(entry=>new[]{entry.At.ToString("O"),entry.Who,entry.Text}))); }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { BenchDialogs.Tell(Window.GetWindow(this),"저장 실패",FileTrouble.Of(ex,"다시 저장",elsewhere:true),VisualTone.Danger); }
        }
        private void Edit(object sender,RoutedEventArgs e)
        {
            if(Model.SelectedLink is not { CanEdit:true } row) return;
            new LinkSettingsDialog(Model,row){Owner=Window.GetWindow(this)}.ShowDialog();
        }
    }
}
