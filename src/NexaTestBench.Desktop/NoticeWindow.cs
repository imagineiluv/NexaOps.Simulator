using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>주 창이 없을 때도 뜰 수 있는 알림. 오류 파일의 자리를 옮겨 적을 수 있게 글을 고를 수 있다.</summary>
    internal sealed class NoticeWindow:Window
    {
        internal TextBox Detail{get;}
        internal ButtonWidget CopyAllButton{get;}
        private readonly Action<string> _copy;
        private readonly string _heading;
        private readonly TextBlock _copyStatus=new(){TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,4)};

        internal NoticeWindow(string title,string detail,VisualTone tone,Action<string>? copy=null)
        {
            _copy=copy??Clipboard.SetText;_heading=title;Title="NexaTestBench";Width=480;SizeToContent=SizeToContent.Height;MaxHeight=560;ResizeMode=ResizeMode.NoResize;
            BenchDialogs.Dress(this);
            var heading=new StatusBadgeWidget{Text=title,Tone=tone,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,12)};
            Detail=new TextBox{Text=detail,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,BorderThickness=new Thickness(0),Background=null,Padding=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(Detail,title);
            var okay=BenchDialogs.Button("확인",null,Close,ButtonVariant.Primary);okay.IsDefault=true;okay.IsCancel=true;
            CopyAllButton=BenchDialogs.Button("전체 복사",Icons.Copy,()=>Copy(true));
            var menu=new ContextMenu();
            var copySelection=new MenuItem{Header="선택 복사 (Ctrl+C)"};copySelection.Click+=(_,_)=>Copy(false);
            var copyAll=new MenuItem{Header="전체 복사"};copyAll.Click+=(_,_)=>Copy(true);
            menu.Items.Add(copySelection);menu.Items.Add(copyAll);Detail.ContextMenu=menu;
            CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy,(_,_)=>Copy(false),(_,e)=>e.CanExecute=Detail.Text.Length>0));
            InputBindings.Add(new KeyBinding(ApplicationCommands.Copy,Key.C,ModifierKeys.Control));
            PreviewKeyDown+=(_,e)=>{if(Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.C){Copy(false);e.Handled=true;}};
            var footer=BenchDialogs.Footer(CopyAllButton,okay);
            var root=new DockPanel{Margin=new Thickness(18)};
            DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);DockPanel.SetDock(_copyStatus,Dock.Bottom);root.Children.Add(_copyStatus);root.Children.Add(Detail);
            Content=root;Loaded+=(_,_)=>Detail.Focus();
        }
        private void Copy(bool all)
        {
            string text=!all&&Detail.SelectionLength>0?Detail.SelectedText:_heading+Environment.NewLine+Detail.Text;
            try{_copy(text);_copyStatus.Text="복사했습니다.";}
            catch(System.Runtime.InteropServices.ExternalException){_copyStatus.Text="클립보드가 사용 중입니다. 다시 시도하세요.";}
        }
    }
}
