using System;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    /// <summary>보고 있는 화면의 도움말. NG나 중단으로 끝난 시험이면 그 원인과 할 일을 맨 위에 보인다.</summary>
    internal sealed class HelpWindow:Window
    {
        internal const string Caution="미리보기는 실제 통신하지 않습니다. 시험 중지는 설비의 물리적 정지가 아닙니다.";
        internal HelpTopic Topic{get;}
        internal Trouble? Now{get;}

        internal HelpWindow(HelpTopic topic,Trouble? now=null)
        {
            Topic=topic;Now=now;
            Title=$"{topic.Title} 도움말";Width=520;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
            MaxHeight=Math.Max(320,SystemParameters.WorkArea.Height-40);
            BenchDialogs.Dress(this);
            var panel=new StackPanel();
            if(now is not null)
            {
                var text=new StackPanel();
                var mark=new TextBlock{Text=$"이 시험 · {now.Mark}",FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap};mark.SetResourceReference(TextBlock.ForegroundProperty,ThemeKeys.DangerText);
                text.Children.Add(mark);
                text.Children.Add(new TextBlock{Text=now.Cause,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)});
                text.Children.Add(new TextBlock{Text=now.Action,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)});
                panel.Children.Add(Box(text,ThemeKeys.DangerSoft,new Thickness(0,0,0,14)));
            }
            var items=Table(130);
            foreach(var (name,text) in topic.Items)Add(items,new TextBlock{Text=name,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,8,5)},text);
            panel.Children.Add(items);
            var heading=BenchDialogs.Heading("단축키");heading.Margin=new Thickness(0,0,0,6);panel.Children.Add(heading);
            var keys=Table(130);
            foreach(var (key,work) in topic.Keys)
            {
                var cap=new Border{Child=new TextBlock{Text=key,FontSize=12,FontWeight=FontWeights.SemiBold},BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(4),Padding=new Thickness(7,2,7,2),Margin=new Thickness(0,2,0,2),HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
                cap.SetResourceReference(Border.BackgroundProperty,"Nx.SurfaceAlt");cap.SetResourceReference(Border.BorderBrushProperty,"Nx.Border");
                Add(keys,cap,work);
            }
            panel.Children.Add(keys);
            var root=new DockPanel{Margin=new Thickness(18)};
            var close=BenchDialogs.Button("닫기",null,Close);close.IsCancel=true;close.IsDefault=true;
            var bottom=new StackPanel();
            if(topic.Safety)
            {
                var caution=new TextBlock{Text=Caution,TextWrapping=TextWrapping.Wrap};caution.SetResourceReference(TextBlock.ForegroundProperty,ThemeKeys.WarningText);
                bottom.Children.Add(Box(caution,ThemeKeys.WarningSoft,new Thickness(0,4,0,0)));
            }
            bottom.Children.Add(BenchDialogs.Footer(close));DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            root.Children.Add(new ScrollViewer{Content=panel,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});Content=root;
        }

        private static Border Box(UIElement content,object fill,Thickness margin)
        {
            var box=new Border{Child=content,CornerRadius=new CornerRadius(6),Padding=new Thickness(12,9,12,9),Margin=margin};box.SetResourceReference(Border.BackgroundProperty,fill);
            return box;
        }

        private static Grid Table(double first)
        {
            var grid=new Grid{Margin=new Thickness(0,0,0,12)};
            grid.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(first)});grid.ColumnDefinitions.Add(new ColumnDefinition());
            return grid;
        }

        private static void Add(Grid grid,FrameworkElement name,string text)
        {
            int row=grid.RowDefinitions.Count;grid.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
            var line=new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,5)};
            Grid.SetRow(name,row);Grid.SetRow(line,row);Grid.SetColumn(line,1);grid.Children.Add(name);grid.Children.Add(line);
        }
    }
}
