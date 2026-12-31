using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    public sealed partial class ScenarioPlan
    {
        /// <summary>Returns the reason a row cannot be explicitly skipped, or null if its static plan is eligible.
        /// A connected run additionally checks the effective link endpoints and connection state.</summary>
        public string? SkipProblem(int index)
        {
            if (index < 0 || index >= Scenario.Steps.Count || !Visible.Contains(index))
                return "SKIP은 이 시험 방식에서 보이는 단계에만 씁니다.";
            if (JudgedCount == 0) return "SKIP을 쓰려면 시나리오에 따로 판정하는 단계가 하나 이상 있어야 합니다.";
            Step step = Scenario.Steps[index];
            if (Scenario.Replay || Scenario.Fresh || Mode.RawCaution?.ValueKind != System.Text.Json.JsonValueKind.False || Profile.SafetyOn.Count != 0)
                return "SKIP은 replay나 fresh를 적은 시나리오, caution이 false가 아닌 시험 방식, safetyOn에 신호를 적은 프로필에는 쓸 수 없습니다.";
            if (step.At is null || step.Check?.For(Mode) != "none" || step.Check.Values.Any(value => value != "none") ||
                step.From is not null || step.To is not null || step.Both || step.Reply || step.Link is not null ||
                step.Message is not null || step.Signal is not null || step.PlcItem is not null || step.PlcValue is not null || step.On is not null || step.Off || step.Wait ||
                step.Do is not null || step.Ask is not null || step.Expect is not null || step.See is not null ||
                step.Frame is not null || step.Items is not null || step.Json is not null || step.Early ||
                step.Limit is not null || step.Since is not null || step.Tone is "fail" or "warn")
                return "SKIP은 정보만 표시하는 단계(at을 적고 check가 none인 단계)에만 씁니다. 조작, 판정 기준, 신호, 메시지, 대기가 있는 단계에는 쓸 수 없습니다.";

            int previous = Visible.Where(other => other < index).DefaultIfEmpty(-1).Last();
            if (previous >= 0 && (Scenario.Steps[previous].Time != step.Time || Scenario.Steps[previous].Wait ||
                Scenario.Steps[previous].Do is not null))
                return "SKIP으로 시간 간격, 대기, 조작을 건너뛸 수 없습니다. 바로 앞 단계와 시간이 같아야 하고, 앞 단계에 대기나 조작이 없어야 합니다.";
            if (Scenario.Timers.Any(timer => timer.From <= index && timer.To >= index) ||
                Scenario.Steps.Any(other => other.Since == index) ||
                (index + 1 < Scenario.Steps.Count && Scenario.Steps[index + 1].Limit is not null &&
                    Scenario.Steps[index + 1].Since is null) ||
                Visible.Where(other => other > index).Take(1).Any(other =>
                    Scenario.Steps[other].Limit is not null && Scenario.Steps[other].Since is null))
                return "SKIP은 타이머, since, limit이 기준으로 삼는 단계에는 쓸 수 없습니다.";
            if (Links.Any(link => link.Address?.For(Mode) is not string address ||
                !address.StartsWith("127.0.0.1:", StringComparison.Ordinal)))
                return "SKIP은 모든 연결의 주소가 127.0.0.1이거나 연결이 없는 시나리오에만 씁니다.";
            return null;
        }
    }
}
