using System.Windows;
using System.Windows.Controls;

namespace NexaTestBench.Wpf;

internal static class ConfirmDialog
{
    public static bool Ask(Window owner,string title,string text)
    {
        var window=new Window {Title=title,Owner=owner,WindowStartupLocation=WindowStartupLocation.CenterOwner,Width=680,Height=500,MinHeight=300,MinWidth=440};
        var panel=new DockPanel {Margin=new Thickness(18)};
        var bottom=new StackPanel {Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(bottom,Dock.Bottom);
        var check=new CheckBox {Content="위 내용을 읽고 시험 대상 및 조건을 확인했습니다.",Margin=new Thickness(0,6,0,10)};
        var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};
        var cancel=new Button {Content="취소",IsDefault=true,IsCancel=true,Padding=new Thickness(18,8,18,8),Margin=new Thickness(5)};
        var accept=new Button {Content="확인 및 진행",IsEnabled=false,Padding=new Thickness(18,8,18,8),Margin=new Thickness(5)};
        check.Checked+=(_,_)=>accept.IsEnabled=true;
        check.Unchecked+=(_,_)=>accept.IsEnabled=false;
        accept.Click+=(_,_)=>window.DialogResult=true;
        buttons.Children.Add(cancel);buttons.Children.Add(accept);bottom.Children.Add(check);bottom.Children.Add(buttons);
        panel.Children.Add(bottom);
        panel.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=15,LineHeight=24}});
        window.Content=panel;
        return window.ShowDialog()==true;
    }
}
