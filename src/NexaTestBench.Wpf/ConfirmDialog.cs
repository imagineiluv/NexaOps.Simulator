using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Wpf;

/// <summary>내용을 읽었다고 표시해야 진행할 수 있는 확인 창. Enter와 Esc는 모두 취소다.</summary>
internal sealed class ConfirmDialog:Window
{
    internal CheckBox ReadCheck{get;}=new(){Content="위 내용을 모두 확인함",Margin=new Thickness(3,0,0,0)};
    internal ButtonWidget AcceptButton{get;}
    internal ButtonWidget CancelButton{get;}

    internal ConfirmDialog(string title,string text)
    {
        Title=title;Width=620;SizeToContent=SizeToContent.Height;MinWidth=440;MinHeight=220;MaxHeight=560;
        BenchDialogs.Dress(this);
        AcceptButton=BenchDialogs.Button("진행",Icons.Check,()=>DialogResult=true,ButtonVariant.Primary);
        AcceptButton.IsEnabled=false;AcceptButton.DisabledReason="내용 확인 표시 필요";
        CancelButton=BenchDialogs.Button("취소");CancelButton.IsDefault=CancelButton.IsCancel=true;
        ReadCheck.Checked+=(_,_)=>AcceptButton.IsEnabled=true;
        ReadCheck.Unchecked+=(_,_)=>AcceptButton.IsEnabled=false;

        var root=new DockPanel{Margin=new Thickness(18)};
        var bottom=new StackPanel{Margin=new Thickness(0,14,0,0)};
        bottom.Children.Add(ReadCheck);bottom.Children.Add(BenchDialogs.Footer(CancelButton,AcceptButton));
        DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
        var body=new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(14,12,14,12)};
        body.SetResourceReference(Border.BackgroundProperty,"Panel");body.SetResourceReference(Border.BorderBrushProperty,"Border");
        body.Child=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=14,LineHeight=23}};
        root.Children.Add(body);Content=root;
        Loaded+=(_,_)=>ReadCheck.Focus();
    }

    public static bool Ask(Window owner,string title,string text)=>new ConfirmDialog(title,text){Owner=owner}.ShowDialog()==true;
}
