using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Wpf;

/// <summary>따로 뜨는 창이 함께 쓰는 모양. 테마, 글꼴, 버튼, 묻는 창을 한 곳에서 만든다.</summary>
internal static class BenchDialogs
{
    /// <summary>창에 테마를 입힌다. 화면에 뜰 때는 자기를 연 창의 밝은 화면이나 어두운 화면을 따르고, 크기를 바꿀 수 있는 창은 지난 자리에 뜬다.</summary>
    internal static void Dress(Window window)
    {
        window.FontFamily=new FontFamily("Malgun Gothic");window.FontSize=13;window.UseLayoutRounding=true;window.ShowInTaskbar=false;
        window.WindowStartupLocation=WindowStartupLocation.CenterOwner;
        BenchTheme.Apply(window,false);
        window.SetResourceReference(Control.BackgroundProperty,"Surface");window.SetResourceReference(Control.ForegroundProperty,"Text");
        window.SourceInitialized+=(_,_)=>{if(window.Owner is { } owner)BenchTheme.Apply(window,BenchTheme.IsDark(owner));};
        WindowPlaces.Follow(window);
    }

    internal static ButtonWidget Button(string text,Geometry? icon=null,Action? run=null,ButtonVariant variant=ButtonVariant.Secondary)
    {
        var button=new ButtonWidget{Content=text,Icon=icon,Variant=variant};
        if(run is not null)button.Click+=(_,_)=>run();
        return button;
    }

    /// <summary>그림만 있는 버튼. 이름은 풍선 도움말과 화면 읽기에 쓴다.</summary>
    internal static ButtonWidget IconButton(string name,Geometry icon,Action? run=null)
    {
        var button=new ButtonWidget{Icon=icon,FillMode=WidgetFillMode.Flat,ToolTip=name};
        AutomationProperties.SetName(button,name);
        if(run is not null)button.Click+=(_,_)=>run();
        return button;
    }

    internal static TextBlock Heading(string text)=>new(){Text=text,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,5)};

    /// <summary>덜 중요한 설명 한 줄.</summary>
    internal static TextBlock Muted(string text)
    {
        var line=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,8)};
        line.SetResourceReference(TextBlock.ForegroundProperty,"Nx.TextMuted");
        return line;
    }

    /// <summary>창 아래 오른쪽에 두는 버튼 줄. 주된 버튼을 마지막에 넣는다.</summary>
    internal static WrapPanel Footer(params UIElement[] buttons)
    {
        var row=new WrapPanel{HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        foreach(var button in buttons)row.Children.Add(button);
        return row;
    }

    /// <summary>두 가지 가운데 고르게 한다. 버튼에는 "예/아니오" 대신 하는 일을 적는다. 창을 그냥 닫으면 거절이다.</summary>
    internal static bool Ask(Window owner,string title,string? detail,string accept,bool destructive=false,string cancel="취소")=>
        MessageDialog.Show(owner,new DialogQuestion(title,detail){AcceptText=accept,CancelText=cancel,IsDestructive=destructive,Tone=destructive?VisualTone.Warning:VisualTone.Info})==DialogAnswer.Accept;

    internal static void Tell(Window owner,string title,string? detail=null,VisualTone tone=VisualTone.Info)=>
        MessageDialog.Show(owner,new DialogQuestion(title,detail){AcceptText="확인",CancelText=null,Tone=tone});
}
