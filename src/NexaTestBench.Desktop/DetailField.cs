using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace NexaTestBench.Desktop
{
    /// <summary>이름과 값 한 쌍. 값이 비면 이름까지 숨겨, 채울 것이 빠진 듯한 빈 자리를 남기지 않는다.</summary>
    public sealed class DetailField:StackPanel
    {
        public static readonly DependencyProperty LabelProperty=DependencyProperty.Register(nameof(Label),typeof(string),typeof(DetailField),
            new PropertyMetadata("",(owner,e)=>((DetailField)owner)._label.Text=(string)e.NewValue));
        public static readonly DependencyProperty TextProperty=DependencyProperty.Register(nameof(Text),typeof(string),typeof(DetailField),
            new PropertyMetadata(null,(owner,_)=>((DetailField)owner).Present()));

        private readonly TextBlock _label=new(),_text=new(){TextWrapping=TextWrapping.Wrap,Margin=new(0,2,0,12)};

        public DetailField()
        {
            _label.SetResourceReference(StyleProperty,"Nx.FieldLabel");
            Children.Add(_label);Children.Add(_text);
            Visibility=Visibility.Collapsed;
        }

        public string Label { get=>(string)GetValue(LabelProperty); set=>SetValue(LabelProperty,value); }
        public string? Text { get=>(string?)GetValue(TextProperty); set=>SetValue(TextProperty,value); }

        private void Present()
        {
            _text.Text=Text??"";
            Visibility=string.IsNullOrWhiteSpace(Text)?Visibility.Collapsed:Visibility.Visible;
        }
    }
}
