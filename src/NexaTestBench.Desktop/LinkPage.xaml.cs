using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NexaOps.Common.Wpf;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NexaTestBench.Links;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    public partial class LinkPage : UserControl
    {
        internal Action<string> WriteClipboard {get;set;}=Clipboard.SetText;
        public LinkPage()
        {
            InitializeComponent();
            LogList.ClipboardCopyMode=DataGridClipboardCopyMode.IncludeHeader;
            LogList.SelectionMode=DataGridSelectionMode.Extended;
            LogList.SelectionUnit=DataGridSelectionUnit.FullRow;
            // Preserve the displayed log rows, full ISO timestamp and unmodified content.
            var menu=new ContextMenu();
            var selection=new MenuItem{Header="선택 로그 복사 (Ctrl+C)"};selection.Click+=(_,_)=>CopyLog(false);
            var all=new MenuItem{Header="표시된 로그 전체 복사"};all.Click+=(_,_)=>CopyLog(true);
            menu.Items.Add(selection);menu.Items.Add(all);LogList.ContextMenu=menu;
            LogList.CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,(_,e)=>{CopyLog(false);e.Handled=true;},
                (_,e)=>{e.CanExecute=LogList.SelectedItems.Count>0;e.Handled=true;}));
            LogList.PreviewKeyDown+=(_,e)=>{if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.C){CopyLog(false);e.Handled=true;}};
        }
        private void CopyLog(bool all)
        {
            var visible=LogList.Items.OfType<LinkLogEntry>();
            var rows=(all?visible:visible.Where(row=>LogList.SelectedItems.Contains(row))).ToArray();
            if(rows.Length==0)return;
            string text=string.Join(Environment.NewLine,new[]{"시간\t연결\t내용"}.Concat(rows.Select(row=>$"{row.At:O}\t{row.Who}\t{row.Text}")));
            try{WriteClipboard(text);}
            catch(System.Runtime.InteropServices.ExternalException){BenchDialogs.ClipboardBusy(Window.GetWindow(this));}
        }
        internal IEnumerable<GridLayout> Remember(LayoutStore store) => new[] { TableMemory.Keep(LinkTable,"Links",store,keepsSort:false), TableMemory.Keep(LogList,"LinkLog",store,keepsSort:false), TableMemory.Keep(CommunicationList,"CommunicationTimeline",store,keepsSort:false), TableMemory.Keep(SignalList,"SelectedPlcDetails",store), TableMemory.Keep(SecsMessageList,"SelectedSecsDetails",store,keepsSort:false) };
        internal TextBox Search => CommunicationTabs.SelectedIndex==0?CommunicationSearch:LogSearch;
        private void OpenTimelineReset(object sender,RoutedEventArgs e){if(sender is FrameworkElement button&&button.ContextMenu is { } menu){menu.PlacementTarget=button;menu.IsOpen=true;}}
        private void ResetTimeline(object sender,RoutedEventArgs e)=>Model.ResetCommunicationFilters();
        private void PinTimeline(object sender,RoutedEventArgs e)=>Model.ToggleCommunicationPin();
        private void WatchTimeline(object sender,RoutedEventArgs e)=>Model.ToggleCommunicationWatch();
        private void ClearTimelinePins(object sender,RoutedEventArgs e)=>Model.ClearCommunicationPinsAndWatches();
        private void CommunicationTabChanged(object sender,SelectionChangedEventArgs e)
        {if(ReferenceEquals(e.Source,CommunicationTabs)&&CommunicationDetailTabs is not null)CommunicationDetailTabs.SelectedIndex=CommunicationTabs.SelectedIndex==0&&DataContext is BenchViewModel model&&model.SelectedCommunicationRow is not null?0:1;}
        private void ShowTimelineDetails(object sender,MouseButtonEventArgs e){if(CommunicationList.SelectedItem is CommunicationTimelineRow)CommunicationDetailTabs.SelectedIndex=0;}
        private void TimelineRowChosen(object sender,SelectionChangedEventArgs e){if(CommunicationDetailTabs is not null&&CommunicationList.IsKeyboardFocusWithin&&CommunicationList.SelectedItem is CommunicationTimelineRow)CommunicationDetailTabs.SelectedIndex=0;}
        private BenchViewModel Model => (BenchViewModel)DataContext;

        /// <summary>통신 종류에 맞는 시뮬레이터 설정의 이름. 그런 설정이 없는 종류면 null.</summary>
        internal Func<string?,string?> SimulatorOf {get;set;}=_=>null;
        internal event Action<string>? SimulatorRequested;
        private void LinkChosen(object sender,SelectionChangedEventArgs e)
        {
            if(CommunicationDetailTabs is not null&&LinkTable.IsKeyboardFocusWithin)CommunicationDetailTabs.SelectedIndex=1;
            string? name=LinkTable.SelectedItem is LinkRow row?SimulatorOf(row.Item.Setup.Link.Kind):null;
            SimulatorButton.Visibility=name is null?Visibility.Collapsed:Visibility.Visible;
            SimulatorButton.ToolTip=$"{name} 설정 창 열기. 상대 프로그램을 시작하거나 연결하지 않습니다.";
        }
        private void OpenSimulator(object sender,RoutedEventArgs e) { if(LinkTable.SelectedItem is LinkRow { Item: { Setup: { Link: { Kind: { } kind } } } }) SimulatorRequested?.Invoke(kind); }
        private void Connect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Connect(row); }
        private void Disconnect(object sender,RoutedEventArgs e) { if(Model.SelectedLink is { } row) Model.Disconnect(row); }
        private void ConnectAll(object sender,RoutedEventArgs e)=>Model.ConnectAll();
        private void DisconnectAll(object sender,RoutedEventArgs e)=>Model.DisconnectAll();
        private void SaveLog(object sender,RoutedEventArgs e)
        {
            BenchDialogs.SaveText(Window.GetWindow(this),"CSV (*.csv)|*.csv",$"연결 기록-{DateTime.Now:yyyyMMdd-HHmm}.csv",
                CsvText.Build(new string?[]{"시각","연결","내용"},Model.Log.Select(entry=>new[]{entry.At.ToString("O"),entry.Who,entry.Text})));
        }
        private void Edit(object sender,RoutedEventArgs e)
        {
            if(Model.SelectedLink is not { CanEdit:true } row) return;
            new LinkSettingsDialog(Model,row){Owner=Window.GetWindow(this)}.ShowDialog();
        }
    }
}
