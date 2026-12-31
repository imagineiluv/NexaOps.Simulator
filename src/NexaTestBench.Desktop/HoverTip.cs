using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace NexaTestBench.Desktop
{
    /// <summary>직접 그린 그림의 한 곳에 머물면 뜨는 풍선 도움말.</summary>
    /// <remarks>그림은 요소 하나라서, 기본 도움말은 다른 줄로 옮겨도 처음 글을 그대로 보인다.</remarks>
    internal sealed class HoverTip
    {
        private readonly FrameworkElement _owner;
        private readonly ToolTip _tip=new(){Placement=PlacementMode.Mouse,MaxWidth=460};
        private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(400)};
        private string? _text;

        /// <param name="find">그 자리에 보일 글. 없으면 null.</param>
        public HoverTip(FrameworkElement owner,Func<Point,string?> find)
        {
            _owner=owner;_tip.PlacementTarget=owner;
            _timer.Tick+=(_,_)=>Open();
            owner.MouseMove+=(_,e)=>Move(find(e.GetPosition(owner)));
            owner.MouseLeave+=(_,_)=>Move(null);
            owner.Unloaded+=(_,_)=>Move(null);
            owner.PreviewMouseDown+=(_,_)=>{_timer.Stop();_tip.IsOpen=false;};
        }

        private void Move(string? text)
        {
            if(text==_text)return;
            _text=text;_tip.IsOpen=false;_timer.Stop();
            if(text is not null)_timer.Start();
        }

        private void Open()
        {
            _timer.Stop();
            if(_text is null)return;
            // 도움말은 창 밖의 요소라 테마를 스스로 찾지 못한다.
            if(_owner.TryFindResource("Panel") is Brush back)_tip.Background=back;
            if(_owner.TryFindResource("Text") is Brush ink)_tip.Foreground=ink;
            if(_owner.TryFindResource("Border") is Brush line)_tip.BorderBrush=line;
            _tip.Content=new TextBlock{Text=_text,TextWrapping=TextWrapping.Wrap,FontFamily=new FontFamily("Malgun Gothic"),FontSize=12,Margin=new Thickness(4)};
            _tip.IsOpen=true;
        }
    }
}
