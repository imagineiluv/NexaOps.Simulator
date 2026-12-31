using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;

namespace NexaTestBench.Desktop
{
    /// <summary>단축키와, 시험하기 전에 알아야 할 두 가지.</summary>
    internal sealed class HelpWindow:Window
    {
        internal const string Caution="미리보기는 실제 통신하지 않습니다. 시험 중지는 설비의 물리적 정지가 아닙니다.";
        /// <summary>MainWindow.HandleKeys가 받는 키. 키를 바꾸면 여기도 바꾼다.</summary>
        internal static readonly (string Group,(string Keys,string Work)[] Items)[] Shortcuts=
        new (string Group, (string Keys, string Work)[] Items)[] {
            ("화면",new (string Keys,string Work)[]{("Ctrl+1","연결"),("Ctrl+2","워크플로우"),("Ctrl+3","결과"),("Ctrl+4","시뮬레이터 설정"),("Ctrl+O","프로필 열기"),("F1","도움말")}),
            ("시험",new (string Keys, string Work)[] { ("F5","시험 시작 (워크플로우 화면)"),("Shift+F5","시험 중지 (모든 화면)"),("1  2  3","맞음, 다름, 확인 못 함"),("←  →","앞 단계, 다음 단계") }),
        };

        internal HelpWindow()
        {
            Title="NexaTestBench 도움말";Width=440;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
            BenchDialogs.Dress(this);
            var panel=new StackPanel{Margin=new Thickness(18)};
            foreach(var (group,items) in Shortcuts)
            {
                var heading=BenchDialogs.Heading(group);heading.Margin=new Thickness(0,0,0,6);panel.Children.Add(heading);
                var grid=new Grid{Margin=new Thickness(0,0,0,14)};
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(110)});grid.ColumnDefinitions.Add(new ColumnDefinition());
                foreach(var (keys,work) in items)
                {
                    int row=grid.RowDefinitions.Count;grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
                    var cap=new Border{Child=new TextBlock{Text=keys,FontSize=12,FontWeight=FontWeights.SemiBold},BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(4),Padding=new Thickness(7,2,7,2),Margin=new Thickness(0,2,0,2),HorizontalAlignment=HorizontalAlignment.Left};
                    cap.SetResourceReference(Border.BackgroundProperty,"Nx.SurfaceAlt");cap.SetResourceReference(Border.BorderBrushProperty,"Nx.Border");
                    var text=new TextBlock{Text=work,TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center};
                    Grid.SetRow(cap,row);Grid.SetRow(text,row);Grid.SetColumn(text,1);grid.Children.Add(cap);grid.Children.Add(text);
                }
                panel.Children.Add(grid);
            }
            var caution=new TextBlock{Text=Caution,TextWrapping=TextWrapping.Wrap};caution.SetResourceReference(TextBlock.ForegroundProperty,ThemeKeys.WarningText);
            var box=new Border{Child=caution,CornerRadius=new CornerRadius(6),Padding=new Thickness(12,9,12,9)};box.SetResourceReference(Border.BackgroundProperty,ThemeKeys.WarningSoft);
            panel.Children.Add(box);
            var close=BenchDialogs.Button("닫기",null,Close);close.IsCancel=true;close.IsDefault=true;
            panel.Children.Add(BenchDialogs.Footer(close));Content=panel;
        }
    }
}
