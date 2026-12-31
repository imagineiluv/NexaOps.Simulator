using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using NexaTestBench.Traces;

namespace NexaTestBench.Desktop
{
    internal sealed record EvidenceStep(int Index,string Protocol,string Title,string Direction,double PlanTime,double? ActualTime,double? Used,string Verdict,string Evidence,string Checks)
    {
        public int Number=>Index+1;
    }
    internal sealed record EvidenceTraffic(DateTimeOffset At,double RelativeTime,string Protocol,string Link,string Sender,string Name,string Value,string Status,string Path,long Line,string Raw);

    internal sealed record EvidenceTrace(IReadOnlyList<EvidenceTraffic> Rows,IReadOnlyList<string> Unread);

    /// <summary>Read-only projection of actual RunRecord and native WireRecord evidence. Never invents a sample or correlates clocks.</summary>
    internal static class UnifiedEvidence
    {
        public static IReadOnlyList<EvidenceStep> StepRows(RunRecord run)
        {
            var plan=run.Plan;
            return plan.Visible.Select(index=>
            {
                var step=plan.Scenario.Steps[index];var record=run.Of(index);
                string protocol=step.PlcItem is not null||step.Signal is not null||step.Off||step.See?.Signals.Any()==true?"PLC":
                    step.Message is string message&&plan.Profile.Messages.TryGetValue(message,out var definition)?definition.Kind.ToUpperInvariant():"LOCAL";
                return new EvidenceStep(index,protocol,StepText.NameOf(step,plan.Profile),step.At??$"{step.From} → {step.To}",step.Time,record?.Time,record?.Used,
                    record is null?"기록 없음":record is { Result:StepResult.Unchecked,Mark:"SKIP" }?"SKIP · 확인 못 함":ResultTable.ResultTextOf(record.Result,plan.KindOf(index)),record?.Why??record?.Note??record?.Mark??"",
                    record is null?"":string.Join("\n",record.Checks.Select(check=>$"{check.Name}: {check.Expected} → {check.Actual} ({check.State})")));
            }).ToArray();
        }

        public static EvidenceTrace Read(ScenarioPlan plan,string path)
        {
            var file=new FileInfo(path);
            if(!file.Exists)throw new FileNotFoundException("실제 통신 기록 파일이 없습니다.");
            if(file.Length>128L*1024*1024)throw new InvalidDataException("통신 기록이 128 MiB를 초과합니다. 기존 로그 분석 도구로 확인하세요.");
            if(file.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new InvalidDataException("링크 경로의 기록 파일을 열 수 없습니다.");
            long length=file.Length;DateTime modified=file.LastWriteTimeUtc;
            using(var reader=new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)))
            {
                // The run book path and header must agree. A log for another scenario is not evidence of this run.
                string? header=reader.ReadLine();
                if(header is null||header.Length>65536)throw new InvalidDataException("통신 기록 헤더가 없습니다.");
                try
                {
                    using var document=JsonDocument.Parse(header);
                    var root=document.RootElement;
                    if(root.GetProperty("kind").GetString()!="record"||root.GetProperty("schema").GetString()!="nexa-wire/0.1"||
                       root.GetProperty("profile").GetString()!=plan.Profile.Id||root.GetProperty("mode").GetString()!=plan.Mode.Id||
                       root.GetProperty("scenario").GetString()!=plan.Scenario.Id)
                        throw new InvalidDataException("통신 기록의 프로필, 시험 방식 또는 시나리오가 실행 기록과 다릅니다.");
                }
                catch(Exception error) when(error is JsonException or KeyNotFoundException or InvalidOperationException)
                {throw new InvalidDataException("통신 기록 헤더에 필요한 항목이 없습니다.");}
            }
            var trace=new TraceReader(plan.Profile,plan.Mode,TimeZoneInfo.Local).Read(new[] { path });
            file.Refresh();
            if(!file.Exists||length!=file.Length||modified!=file.LastWriteTimeUtc)throw new InvalidDataException("읽는 동안 통신 기록이 변경되었습니다. 완료된 실행 기록을 다시 여세요.");
            if(!trace.FromTester)throw new InvalidDataException("TestBench의 실제 통신 기록 형식이 아닙니다.");
            var ordered=trace.Events.OrderBy(item=>item.At).ToArray();
            var first=ordered.FirstOrDefault()?.At;
            return new EvidenceTrace(ordered.Select(item=>
            {
                string protocol=item.IsSignal?"PLC":plan.Profile.Links.FirstOrDefault(link=>link.Id==item.Link)?.Kind=="hsms"?"SECS":"OTHER";
                return new EvidenceTraffic(item.At,(item.At-first!.Value).TotalSeconds,protocol,item.Link,item.SenderName,item.Name,
                    string.Join(" · ",item.Values.Select(value=>$"{value.Name}={value.Value}")),
                    item.Problem??(item.Known?"관측됨":"해석 불확실"),item.Path,item.Line,item.Raw);
            }).ToArray(),trace.Unread);
        }
    }
}
