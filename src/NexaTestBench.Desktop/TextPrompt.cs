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
    /// <summary>글 한 줄을 묻는 작은 창. 쓸 수 없는 글이면 입력 칸 아래에 사유를 보이고 창을 그대로 둔다.</summary>
    internal sealed class TextPrompt:Window
    {
        private readonly Func<string,string?> _accept;
        internal FormFieldWidget Field{get;}
        internal TextBox Input{get;}

        /// <param name="accept">적은 글을 받아 처리한다. 받을 수 없으면 사유를 돌려준다.</param>
        internal TextPrompt(string title,string label,string value,Func<string,string?> accept)
        {
            _accept=accept;
            Title=title;Width=380;SizeToContent=SizeToContent.Height;ResizeMode=ResizeMode.NoResize;
            BenchDialogs.Dress(this);
            Input=new TextBox{Text=value};
            AutomationProperties.SetName(Input,label);
            Field=new FormFieldWidget{Label=label,Content=Input};
            FormFieldWidget.SetLabelPlacement(Field,LabelPlacement.Top);
            Input.TextChanged+=(_,_)=>Field.ErrorText=null;
            var cancel=BenchDialogs.Button("취소");cancel.IsCancel=true;
            var okay=BenchDialogs.Button("확인",null,()=>{if(Accept())DialogResult=true;},ButtonVariant.Primary);okay.IsDefault=true;
            var panel=new StackPanel{Margin=new Thickness(18)};
            panel.Children.Add(Field);panel.Children.Add(BenchDialogs.Footer(cancel,okay));Content=panel;
            Loaded+=(_,_)=>{Input.Focus();Input.SelectAll();};
        }

        internal bool Accept()
        {
            Field.ErrorText=_accept(Input.Text.Trim());
            return !Field.HasError;
        }
    }
}
