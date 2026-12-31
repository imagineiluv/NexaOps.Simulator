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
    /// <summary>내용을 읽었다고 표시해야 진행할 수 있는 확인 창. Enter와 Esc는 모두 취소다.</summary>
    internal sealed class ConfirmDialog:Window
    {
        internal CheckBox ReadCheck{get;}=new(){Content="위 내용을 모두 확인함",Margin=new Thickness(3,0,0,0)};
        internal ButtonWidget AcceptButton{get;}
        internal ButtonWidget CancelButton{get;}

        internal ConfirmDialog(string title,string text):this(title,Boxed(new TextBlock{Text=text,TextWrapping=TextWrapping.Wrap,FontSize=14,LineHeight=23}),"진행"){}

        /// <summary>시험을 시작하기 전에 묻는다. 대상과 보낼 것을 먼저, 주의할 것을 그 아래에 보인다.</summary>
        internal ConfirmDialog(StartQuestion question):this(question.Title,Drawn(question),"시험 시작"){}

        private ConfirmDialog(string title,FrameworkElement body,string accept)
        {
            Title=title;Width=620;SizeToContent=SizeToContent.Height;MinWidth=440;MinHeight=220;MaxHeight=680;
            BenchDialogs.Dress(this);
            AcceptButton=BenchDialogs.Button(accept,Icons.Check,()=>DialogResult=true,ButtonVariant.Primary);
            AcceptButton.IsEnabled=false;AcceptButton.DisabledReason="내용 확인 표시 필요";
            CancelButton=BenchDialogs.Button("취소");CancelButton.IsDefault=CancelButton.IsCancel=true;
            ReadCheck.Checked+=(_,_)=>AcceptButton.IsEnabled=true;
            ReadCheck.Unchecked+=(_,_)=>AcceptButton.IsEnabled=false;

            var root=new DockPanel{Margin=new Thickness(18)};
            var bottom=new StackPanel{Margin=new Thickness(0,14,0,0)};
            bottom.Children.Add(ReadCheck);bottom.Children.Add(BenchDialogs.Footer(CancelButton,AcceptButton));
            DockPanel.SetDock(bottom,Dock.Bottom);root.Children.Add(bottom);
            root.Children.Add(body);Content=root;
            Loaded+=(_,_)=>ReadCheck.Focus();
        }

        private static Border Boxed(UIElement content)
        {
            var box=new Border{BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),Padding=new Thickness(14,12,14,12),
                Child=new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=content}};
            box.SetResourceReference(Border.BackgroundProperty,"Panel");box.SetResourceReference(Border.BorderBrushProperty,"Border");
            return box;
        }

        private static ScrollViewer Drawn(StartQuestion question)
        {
            var body=new StackPanel();
            body.Children.Add(new TextBlock{Text=question.Heading,FontSize=16,FontWeight=FontWeights.SemiBold,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(3,0,3,10)});
            if(question.Danger is { } danger)body.Children.Add(Caution(new[] { danger },"Nx.Danger",15));
            foreach(var group in question.Groups)
            {
                var row=new Grid{Margin=new Thickness(3,0,3,10)};
                row.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength(120)});row.ColumnDefinitions.Add(new ColumnDefinition());
                var label=BenchDialogs.Muted(group.Label);label.Margin=new Thickness(0,2,8,0);row.Children.Add(label);
                var items=new StackPanel();Grid.SetColumn(items,1);row.Children.Add(items);
                foreach(var item in group.Items)items.Children.Add(Line(item));
                body.Children.Add(row);
            }
            if(question.Warnings.Count>0)body.Children.Add(Caution(question.Warnings,"Nx.Warning",13));
            return new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=body};
        }
        private static DockPanel Line(StartItem item)
        {
            var line=new DockPanel{Margin=new Thickness(0,0,0,4)};
            if(item.Mark is { } mark)
            {
                var badge=new StatusBadgeWidget{Text=mark,Tone=item.Tone,VerticalAlignment=VerticalAlignment.Top,Margin=new Thickness(0,0,8,0)};
                DockPanel.SetDock(badge,Dock.Left);line.Children.Add(badge);
            }
            var text=new TextBlock{TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,2,0,0)};
            text.Inlines.Add(new System.Windows.Documents.Run(item.Text){FontWeight=FontWeights.SemiBold});
            if(item.Detail is { } detail)text.Inlines.Add(new System.Windows.Documents.Run("  "+detail));
            line.Children.Add(text);AutomationProperties.SetName(line,item.Line);
            return line;
        }
        /// <summary>닫거나 접을 수 없는 주의 글.</summary>
        private static Border Caution(IReadOnlyList<string> lines,string color,double size)
        {
            var list=new StackPanel();
            for(int index=0;index<lines.Count;index++)
                list.Children.Add(new TextBlock{Text=lines[index],TextWrapping=TextWrapping.Wrap,FontSize=size,FontWeight=color=="Nx.Danger"?FontWeights.SemiBold:FontWeights.Normal,
                    Margin=new Thickness(0,index==0?0:7,0,0)});
            var box=new Border{BorderThickness=new Thickness(4,1,1,1),CornerRadius=new CornerRadius(4),Padding=new Thickness(12,10,12,10),Margin=new Thickness(3,2,3,10),Child=list};
            box.SetResourceReference(Border.BackgroundProperty,"Panel");box.SetResourceReference(Border.BorderBrushProperty,color);
            return box;
        }

        public static bool Ask(Window owner,string title,string text)=>new ConfirmDialog(title,text){Owner=owner}.ShowDialog()==true;
        public static bool Ask(Window owner,StartQuestion question)=>new ConfirmDialog(question){Owner=owner}.ShowDialog()==true;
    }
}
