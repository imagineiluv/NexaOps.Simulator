using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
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
            window.SourceInitialized+=(_,_)=>{if(window.Owner is { } owner){BenchTheme.Apply(window,BenchTheme.IsDark(owner));if(owner.TryFindResource("Bench.Density") is BenchDensity density)BenchTheme.SetDensity(window,density);}};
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

        /// <summary>창의 도움말을 여는 버튼. F1과 같다.</summary>
        internal static ButtonWidget HelpButton(Window window)=>IconButton("도움말 (F1)",BenchIcons.Help,()=>{if(HelpTopic.Of(window) is { } topic)MainWindow.ShowHelp(window,topic);});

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
        internal static bool Ask(Window? owner,string title,string? detail,string accept,bool destructive=false,string cancel="취소")=>
            MessageDialog.Show(owner,new DialogQuestion(title,detail){AcceptText=accept,CancelText=cancel,IsDestructive=destructive,Tone=destructive?VisualTone.Warning:VisualTone.Info})==DialogAnswer.Accept;

        internal static void Tell(Window? owner,string title,string? detail=null,VisualTone tone=VisualTone.Info,Action<NoticeWindow>? show=null,Action<string>? copy=null)=>
            Notice(owner,title,detail??string.Empty,tone,show:show,copy:copy);

        /// <summary>저장할 곳을 묻는 일을 시험에서 바꾼다. 스레드마다 따로다.</summary>
        [ThreadStatic] internal static Func<string,string?>? PickSave;

        /// <summary>저장할 곳을 물어 글을 저장한다. 저장한 파일을, 그만두었거나 저장하지 못했으면 null을 돌려준다.</summary>
        internal static string? SaveText(Window? owner,string filter,string name,string text)
        {
            string? path;
            if(PickSave is { } pick)path=pick(name);
            else{var dialog=new SaveFileDialog{Filter=filter,FileName=name};path=dialog.ShowDialog(owner)==true?dialog.FileName:null;}
            if(path is null)return null;
            // Excel은 파일 앞에 표시(BOM)가 있어야 CSV의 한글을 바르게 읽는다.
            try{File.WriteAllText(path,text,new UTF8Encoding(filter.StartsWith("CSV",StringComparison.Ordinal)));return path;}
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){Tell(owner,"저장 실패",FileTrouble.Of(error,"다시 저장",elsewhere:true),VisualTone.Danger);return null;}
        }

        internal static void ClipboardBusy(Window? owner)=>Tell(owner,"복사 실패","클립보드가 사용 중입니다. 잠시 뒤 다시 복사해 주세요.",VisualTone.Warning);

        /// <summary>오류 알림. 앱의 창을 띄우지 못하면 윈도우 기본 알림으로 보인다. 켜 둔 신호를 알리는 글이라 사라지면 안 된다.</summary>
        /// <param name="show">시험에서 창을 띄우는 일을 바꾼다.</param>
        internal static void Notice(Window? owner,string title,string detail,VisualTone tone,Action<NoticeWindow>? show=null,Action<string>? plain=null,Action<string>? copy=null)
        {
            try
            {
                var window=new NoticeWindow(title,detail,tone,copy);
                if(owner is {IsVisible:true})window.Owner=owner;else{window.WindowStartupLocation=WindowStartupLocation.CenterScreen;window.ShowInTaskbar=true;}
                if(show is null)window.ShowDialog();else show(window);
            }
            catch(Exception) when(show is null||plain is not null)
            {
                if(plain is null)MessageBox.Show(detail,"NexaTestBench",MessageBoxButton.OK,MessageBoxImage.Error);else plain(detail);
            }
        }
    }
}
