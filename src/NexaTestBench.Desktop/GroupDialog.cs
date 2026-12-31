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
    /// <summary>시나리오의 그룹을 고르거나 새로 적는 창. 쓸 수 없는 이름이면 칸 아래에 사유를 보이고 그대로 둔다.</summary>
    internal sealed class GroupDialog:Window
    {
        internal const int Longest=128;
        internal FormFieldWidget Field{get;}
        internal ComboBox Input{get;}
        internal CheckBox WholeGroup{get;}
        private string? _refused;

        internal GroupDialog(string scenario,string? previous,IEnumerable<string> groups)
        {
            Title="시나리오 그룹 편집";Width=420;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
            BenchDialogs.Dress(this);
            Input=new ComboBox{IsEditable=true,ItemsSource=new[]{""}.Concat(groups).ToArray(),Text=previous??"",Margin=new Thickness(0)};
            AutomationProperties.SetName(Input,"워크플로우 그룹 이름");
            Field=new FormFieldWidget{Label=$"{scenario} 그룹",Hint="기존 그룹 선택 또는 새 이름 입력. 비우면 그룹 없음",Content=Input};
            FormFieldWidget.SetLabelPlacement(Field,LabelPlacement.Top);
            Input.AddHandler(System.Windows.Controls.Primitives.TextBoxBase.TextChangedEvent,new TextChangedEventHandler((_,_)=>{if(Input.Text!=_refused)Field.ErrorText=null;}));
            WholeGroup=new CheckBox{Content="같은 그룹의 시나리오 모두 변경",IsEnabled=previous is not null,Margin=new Thickness(3,12,3,2)};
            var cancel=BenchDialogs.Button("취소");cancel.IsCancel=true;
            var okay=BenchDialogs.Button("적용",Icons.Check,()=>{if(Accept())DialogResult=true;},ButtonVariant.Primary);okay.IsDefault=true;
            var panel=new StackPanel{Margin=new Thickness(18)};
            panel.Children.Add(Field);panel.Children.Add(WholeGroup);panel.Children.Add(BenchDialogs.Footer(cancel,okay));Content=panel;
            Loaded+=(_,_)=>Input.Focus();
        }

        internal bool Accept()
        {
            Field.ErrorText=Input.Text.Length>Longest?$"{Longest}자 이하 필요":Input.Text.Any(char.IsControl)?"줄바꿈 같은 제어 문자 사용 불가":null;
            _refused=Field.HasError?Input.Text:null;
            return !Field.HasError;
        }
    }
}
