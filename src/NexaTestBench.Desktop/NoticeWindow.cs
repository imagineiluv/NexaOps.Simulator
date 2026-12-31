using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>주 창이 없을 때도 뜰 수 있는 알림. 오류 파일의 자리를 옮겨 적을 수 있게 글을 고를 수 있다.</summary>
    internal sealed class NoticeWindow:Window
    {
        internal TextBox Detail{get;}

        internal NoticeWindow(string title,string detail,VisualTone tone)
        {
            Title="NexaTestBench";Width=480;SizeToContent=SizeToContent.Height;MaxHeight=560;ResizeMode=ResizeMode.NoResize;
            BenchDialogs.Dress(this);
            var heading=new StatusBadgeWidget{Text=title,Tone=tone,HorizontalAlignment=HorizontalAlignment.Left,Margin=new Thickness(0,0,0,12)};
            Detail=new TextBox{Text=detail,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,BorderThickness=new Thickness(0),Background=null,Padding=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Top,VerticalScrollBarVisibility=ScrollBarVisibility.Auto};
            AutomationProperties.SetName(Detail,title);
            var okay=BenchDialogs.Button("확인",null,Close,ButtonVariant.Primary);okay.IsDefault=true;okay.IsCancel=true;
            var footer=BenchDialogs.Footer(okay);
            var root=new DockPanel{Margin=new Thickness(18)};
            DockPanel.SetDock(heading,Dock.Top);root.Children.Add(heading);DockPanel.SetDock(footer,Dock.Bottom);root.Children.Add(footer);root.Children.Add(Detail);
            Content=root;Loaded+=(_,_)=>okay.Focus();
        }
    }
}
