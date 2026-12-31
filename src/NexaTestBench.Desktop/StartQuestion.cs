using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Design;

namespace NexaTestBench.Desktop
{
    /// <summary>확인 창에서 한 줄로 보일 것. 예: 연결 하나, 보낼 신호 하나.</summary>
    /// <param name="Mark">줄 앞 배지의 글. 예: ON, 다른 PC</param>
    internal sealed record StartItem(string Text,string? Detail=null,string? Mark=null,VisualTone Tone=VisualTone.Neutral)
    {
        public string Line=>string.Join(" ",new[]{Text,Detail,Mark}.Where(part=>!string.IsNullOrEmpty(part)));
    }
    internal sealed record StartGroup(string Label,IReadOnlyList<StartItem> Items);

    /// <summary>시험을 시작하기 전에 사람이 확인할 내용. 창은 대상과 보낼 것을 나눠 그리고, <see cref="Text"/>는 같은 내용을 빠짐없이 글로 만든다.</summary>
    /// <param name="Danger">설비가 움직일 수 있다는 시험 방식의 주의 글. 없으면 null.</param>
    internal sealed record StartQuestion(string Title,string Heading,string? Danger,IReadOnlyList<StartGroup> Groups,IReadOnlyList<string> Warnings)
    {
        public string Text=>string.Join("\n",new[]{Heading,Danger}.OfType<string>()
            .Concat(Groups.Select(group=>$"{group.Label}: {string.Join(", ",group.Items.Select(item=>item.Line))}")).Concat(Warnings));
    }
}
