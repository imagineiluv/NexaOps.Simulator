using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using NexaFramework.Design;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    /// <summary>상태를 적은 짧은 말과 그 색. 색만으로 뜻을 나누지 않도록 언제나 말을 함께 둔다.</summary>
    public sealed record StateMark(string Text,VisualTone Tone,string? Tip=null)
    {
        public static StateMark Of(RunRecord run)=>new(StepText.Of(run.Verdict),ToneOf(run.Verdict),$"마지막 시험 {run.StartedAt:yyyy-MM-dd HH:mm}");

        /// <summary>기록 하나의 전체 결과. 하나라도 NG면 NG이고, 모두 OK일 때만 OK로 보인다.</summary>
        public static StateMark Of(ResultTally tally)=>new(tally.OverallText,ToneOf(tally.Overall));

        /// <summary>시험하지 않은 것은 통과로도 경고로도 보이지 않게 회색으로 둔다.</summary>
        public static VisualTone ToneOf(RunVerdict? verdict)=>verdict switch
        {
            RunVerdict.Pass=>VisualTone.Success,RunVerdict.Fail=>VisualTone.Danger,null=>VisualTone.Neutral,_=>VisualTone.Warning,
        };

        /// <summary>보냈을 뿐 판정하지 않은 단계는 통과로 보이지 않게 회색으로 둔다.</summary>
        public static VisualTone ToneOf(StepResult result)=>result switch
        {
            StepResult.Pass=>VisualTone.Success,StepResult.Fail=>VisualTone.Danger,
            StepResult.Unchecked or StepResult.Stopped=>VisualTone.Warning,_=>VisualTone.Neutral,
        };
    }

    /// <summary>상태 배지. 보일 상태가 없으면 자리도 차지하지 않는다.</summary>
    public sealed class StateBadge:StatusBadgeWidget
    {
        public static readonly DependencyProperty MarkProperty=DependencyProperty.Register(nameof(Mark),typeof(StateMark),typeof(StateBadge),
            new PropertyMetadata(null,(owner,_)=>((StateBadge)owner).Present()));

        public StateBadge()=>Visibility=Visibility.Collapsed;

        public StateMark? Mark { get=>(StateMark?)GetValue(MarkProperty); set=>SetValue(MarkProperty,value); }

        private void Present()
        {
            Text=Mark?.Text??"";
            Tone=Mark?.Tone??VisualTone.Neutral;
            ToolTip=Mark?.Tip;
            Visibility=Mark is null?Visibility.Collapsed:Visibility.Visible;
        }
    }
}
