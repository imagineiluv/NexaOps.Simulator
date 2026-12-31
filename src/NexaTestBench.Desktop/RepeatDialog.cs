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
    /// <summary>반복 횟수를 묻는 작은 창. 잘못 쓴 횟수는 입력 칸 아래에 사유를 보이고 창을 그대로 둔다.</summary>
    internal sealed class RepeatDialog:Window
    {
        internal const int Least=2,Most=100;
        internal FormFieldWidget Field{get;}
        internal TextBox Input{get;}
        internal ButtonWidget StartButton{get;}
        internal ButtonWidget CancelButton{get;}
        internal int Count{get;private set;}

        internal RepeatDialog(bool dark)
        {
            Title="반복 시험";Width=340;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;ShowInTaskbar=false;
            WindowStartupLocation=WindowStartupLocation.CenterOwner;
            BenchTheme.Apply(this,dark);
            SetResourceReference(BackgroundProperty,"Panel");SetResourceReference(ForegroundProperty,"Text");
            Input=new TextBox{Text="5"};
            AutomationProperties.SetName(Input,"반복 횟수");
            Field=new FormFieldWidget{Label="반복 횟수",Hint=$"{Least}~{Most}회. NG 발생 시 중지",Content=Input};
            FormFieldWidget.SetLabelPlacement(Field,LabelPlacement.Top);
            Input.TextChanged+=(_,_)=>Field.ErrorText=null;
            CancelButton=new ButtonWidget{Content="취소",Variant=ButtonVariant.Secondary,IsCancel=true};
            StartButton=new ButtonWidget{Content="시작",Icon=Icons.Play,Variant=ButtonVariant.Primary,IsDefault=true};
            StartButton.Click+=(_,_)=>{if(Accept())DialogResult=true;};
            var buttons=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,14,-3,0)};
            buttons.Children.Add(CancelButton);buttons.Children.Add(StartButton);
            var panel=new StackPanel{Margin=new Thickness(18)};
            panel.Children.Add(Field);panel.Children.Add(buttons);Content=panel;
            Loaded+=(_,_)=>{Input.Focus();Input.SelectAll();};
        }

        internal bool Accept()
        {
            if(int.TryParse(Input.Text,out int count)&&count is >=Least and <=Most){Count=count;return true;}
            Field.ErrorText=$"{Least}~{Most} 사이의 숫자 필요";
            Input.Focus();Input.SelectAll();
            return false;
        }
    }
}
