using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>단계 하나를 시험한 결과.</summary>
    public enum StepResult
    {
        /// <summary>테스터가 보내거나 처리했거나, 시간이나 흐름만 지났다. 판정하지 않는다.</summary>
        Done,

        Pass,
        Fail,

        /// <summary>사람이 확인하지 못했다. OK로 세지 않는다.</summary>
        Unchecked,

        /// <summary>시험을 이어 갈 수 없었다. 시험 대상의 NG로 세지 않는다.</summary>
        Stopped,
    }

    /// <summary>시나리오 하나를 시험한 결과.</summary>
    public enum RunVerdict
    {
        Pass,
        Fail,
        Stopped,
        Unchecked,
    }

    /// <summary>받은 값 하나를 기대한 값과 비교한 결과.</summary>
    public enum ValueState
    {
        Same,
        Different,

        /// <summary>시험 대상이 정하는 값이라 받은 대로 기억했다.</summary>
        Taken,
    }

    public sealed record ValueCheck(string Name, string Expected, string Actual, ValueState State);

    /// <summary>시험한 단계 하나의 기록.</summary>
    public sealed record StepRecord(int Index, StepResult Result, double Time)
    {
        /// <summary>제한 시간을 재기 시작한 때부터 걸린 시간(초). 재지 않았으면 null.</summary>
        public double? Used { get; init; }

        /// <summary>차트의 판정 칸에 적을 짧은 까닭. OK이거나 적을 것이 없으면 null.</summary>
        public string? Mark { get; init; }

        /// <summary>왜 그렇게 판정했는지 한두 문장.</summary>
        public string? Why { get; init; }

        /// <summary>사람이 적은 내용.</summary>
        public string? Note { get; init; }

        /// <summary>기다리던 것이 끝내 오지 않았다. 왔지만 내용이나 순서가 다른 것과 구별한다.</summary>
        public bool Missed { get; init; }

        /// <summary>제한 시간을 넘긴 뒤에 왔다. NG이고, 걸린 시간은 실제로 온 때까지다.</summary>
        public bool Late { get; init; }

        /// <summary>기다리는 단계가 제한 시간을 넘겼다. 판정에는 넣지 않는다.</summary>
        public bool Slow { get; init; }

        public IReadOnlyList<ValueCheck> Checks { get; init; } = Array.Empty<ValueCheck>();

        /// <summary>실제로 주고받은 메시지.</summary>
        public MessageContent? Content { get; init; }
    }

    /// <summary>시나리오를 한 번 시험한 기록.</summary>
    public sealed class RunRecord
    {
        public RunRecord(ScenarioPlan plan, DateTimeOffset startedAt, IReadOnlyList<string> links)
        {
            Plan = plan;
            StartedAt = startedAt;
            Links = links;
        }

        private readonly Dictionary<int, StepRecord> _steps = new();

        public ScenarioPlan Plan { get; }
        public DateTimeOffset StartedAt { get; }

        /// <summary>시험한 테스터의 버전. 버전을 적기 전의 기록이면 null.</summary>
        public string? Version { get; init; }

        /// <summary>시험할 때 쓴 연결의 이름과 주소.</summary>
        public IReadOnlyList<string> Links { get; }

        /// <summary>시험한 순서대로 적은 단계.</summary>
        public bool PositionChanged { get; private set; }
        public void MarkPositionChanged() => PositionChanged = true;
        public IEnumerable<StepRecord> Steps => Plan.Visible.Where(_steps.ContainsKey).Select(index => _steps[index]);

        /// <summary>어느 단계에서도 기다리지 않은 메시지. 판정에는 넣지 않는다.</summary>
        public IReadOnlyList<string> Others { get; private set; } = Array.Empty<string>();

        /// <summary>시험이 끝났을 때 설비에 켜져 있는, 테스터가 켠 신호.</summary>
        public IReadOnlyList<string> LeftOn { get; private set; } = Array.Empty<string>();

        /// <summary>시험이 끝났는지 알려 준다.</summary>
        public bool IsOver { get; private set; }

        public int JudgedCount => _steps.Values.Count(step => ScenarioPlan.IsJudged(Plan.KindOf(step.Index)) && step.Result != StepResult.Stopped);

        public RunVerdict Verdict =>
            _steps.Values.Any(step => step.Result == StepResult.Fail) ? RunVerdict.Fail
            : PositionChanged || !IsOver || _steps.Count == 0 || _steps.Values.Any(step => step.Result == StepResult.Stopped) ? RunVerdict.Stopped
            : _steps.Values.Any(step => step.Result == StepResult.Unchecked) ? RunVerdict.Unchecked
            : RunVerdict.Pass;

        public StepRecord? Of(int index) => _steps.GetValueOrDefault(index);

        public void Add(StepRecord step) => _steps[step.Index] = step;

        public void Close(IReadOnlyList<string> others, IReadOnlyList<string> leftOn) => (Others, LeftOn, IsOver) = (others, leftOn, true);
    }
}
