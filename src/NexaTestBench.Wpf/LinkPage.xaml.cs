using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.Wpf;

public partial class LinkPage : UserControl
{
    public LinkPage() => InitializeComponent();
    private BenchViewModel Model => (BenchViewModel)DataContext;
    private void Connect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Connect(row); }
    private void Disconnect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Disconnect(row); }
    private void ConnectAll(object sender,RoutedEventArgs e)=>Model.ConnectAll();
    private void DisconnectAll(object sender,RoutedEventArgs e)=>Model.DisconnectAll();
    private void SaveLog(object sender,RoutedEventArgs e)
    {
        var dialog=new SaveFileDialog { Filter="CSV (*.csv)|*.csv",FileName="connection-log.csv" };
        if(dialog.ShowDialog(Window.GetWindow(this))!=true) return;
        try { File.WriteAllText(dialog.FileName,"\uFEFF"+CsvText.Build(["시각","연결","내용"],Model.Log.Select(entry=>new[]{entry.At.ToString("O"),entry.Who,entry.Text}))); }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) { BenchDialogs.Tell(Window.GetWindow(this),"저장 실패",ex.Message,VisualTone.Danger); }
    }
    private void Edit(object sender,RoutedEventArgs e)
    {
        if(Model.SelectedLink is not { CanEdit:true } row) return;
        new LinkSettingsDialog(Model,row){Owner=Window.GetWindow(this)}.ShowDialog();
    }
}
