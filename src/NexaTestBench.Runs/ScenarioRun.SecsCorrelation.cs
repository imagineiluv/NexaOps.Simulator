using System;
using System.Collections.Generic;
using System.Linq;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    public sealed partial class ScenarioRun
    {
        private const int MaximumSecsTransactionsPerEpoch = 4096;
        private const int MaximumRetiredSecsEpochs = 64;
        private sealed class SecsEpochState
        {
            internal Guid? Current { get; set; }
            internal HashSet<Guid> Retired { get; } = new();
            internal HashSet<(uint SystemBytes, ushort? DeviceId)> SeenPrimary { get; } = new();
            internal HashSet<Guid> SeenResponse { get; } = new();
        }

        private sealed class SecsOperation
        {
            internal SecsOperation(LinkItem item,long sent,long generation) { Item=item; Stamp=sent; Generation=generation; }
            internal Guid Id { get; }=Guid.NewGuid();
            internal LinkItem Item { get; }
            internal long Stamp { get; }
            internal long Generation { get; }
            internal bool Consumed { get; set; }
            internal string? Error { get; set; }
        }

        private readonly Dictionary<LinkItem,SecsEpochState> _secsEpochs=new();
        private readonly Dictionary<LinkItem,long> _secsGeneration=new();
        private readonly Dictionary<int,Arrival> _acceptedSecsPrimaries=new();
        private readonly HashSet<int> _answeredSecsPrimaries=new();
        private readonly Dictionary<int,SecsOperation> _sentSecsOperations=new();
        private bool _secsCorrelationOverflow;

        private void SecsConnectionLeft(LinkItem item)
        {
            if(item.Setup.Link.Kind!="hsms")return;
            ObserveSecs(SecsObservationPhase.ConnectionLost,item,epoch:_secsEpochs.GetValueOrDefault(item)?.Current);
            _secsGeneration[item]=_secsGeneration.GetValueOrDefault(item)+1;
            RetireSecsEpoch(item);
        }

        private SecsOperation BeginSecsOperation(LinkItem item,long stamp)=>new(item,stamp,_secsGeneration.GetValueOrDefault(item));

        private void RetireSecsEpoch(LinkItem item)
        {
            if(!_secsEpochs.TryGetValue(item,out var state)||state.Current is not Guid epoch)return;
            if(state.Retired.Count>=MaximumRetiredSecsEpochs)_secsCorrelationOverflow=true;
            else state.Retired.Add(epoch);
            state.Current=null;
            state.SeenPrimary.Clear();
            state.SeenResponse.Clear();
        }

        // A duplicate or retired frame remains in the unconsumed inbox/wire evidence, but is ineligible
        // for acceptance, for another response, or for satisfaction of a later successful occurrence.
        private bool RegisterSecsArrival(LinkItem item,LinkMessage message)
        {
            if(message is not HsmsMessage hsms)return true;
            bool Observed(SecsObservationPhase phase,bool eligible){ObserveSecs(phase,item,hsms);return eligible;}
            if(hsms.SessionEpoch is not Guid epoch)
                return Observed(SecsObservationPhase.Uncorrelated,hsms.Message.IsPrimary&&!hsms.NeedsAnswer); // no transaction provenance means no paired evidence
            if(!_secsEpochs.TryGetValue(item,out var state))_secsEpochs[item]=state=new();
            if(state.Retired.Contains(epoch))return Observed(SecsObservationPhase.RetiredEpoch,false);
            if(state.Current!=epoch)
            {
                if(state.Current.HasValue)SecsConnectionLeft(item);
                state.Current=epoch;
            }
            if(_secsCorrelationOverflow)return Observed(SecsObservationPhase.CapacityExceeded,false);
            if(hsms.NeedsAnswer)
            {
                var key=(hsms.Message.SystemBytes,hsms.Message.DeviceId);
                if(state.SeenPrimary.Contains(key))return Observed(SecsObservationPhase.Duplicate,false);
                if(state.SeenPrimary.Count>=MaximumSecsTransactionsPerEpoch){_secsCorrelationOverflow=true;return Observed(SecsObservationPhase.CapacityExceeded,false);}
                state.SeenPrimary.Add(key);
            }
            if(hsms.OperationId is Guid operation)
            {
                if(state.SeenResponse.Contains(operation))return Observed(SecsObservationPhase.Duplicate,false);
                if(state.SeenResponse.Count>=MaximumSecsTransactionsPerEpoch){_secsCorrelationOverflow=true;return Observed(SecsObservationPhase.CapacityExceeded,false);}
                state.SeenResponse.Add(operation);
            }
            return Observed(SecsObservationPhase.EligibleReceived,true);
        }

        private void EnsureSecsCapacity()
        {
            if(_secsCorrelationOverflow)
                throw new Halt("중단","HSMS occurrence evidence capacity exceeded. No further message was sent or confirmed; no automatic retry.");
        }

        private bool InCurrentEpoch(Arrival arrival)
            =>arrival.Message is not HsmsMessage hsms ||
                arrival.SecsUsable && (hsms.SessionEpoch is not Guid epoch
                    ? hsms.Message.IsPrimary&&!hsms.NeedsAnswer
                    : _secsEpochs.TryGetValue(arrival.Item,out var state)&&state.Current==epoch&&!state.Retired.Contains(epoch));

        private bool EligibleSecsArrival(Arrival arrival,SecsOperation? expected)
        {
            if(arrival.Message is not HsmsMessage hsms)return expected is null;
            if(!InCurrentEpoch(arrival))return false;
            return expected is null || arrival.Item==expected.Item && hsms.OperationId==expected.Id && hsms.SessionEpoch.HasValue;
        }

        private bool OperationLost(SecsOperation? operation)=>operation is not null &&
            (_secsGeneration.GetValueOrDefault(operation.Item)!=operation.Generation || IsLost(operation.Item));

        private SecsOperation? ExpectedSecsOperation(int index,Step step,LinkItem item)
        {
            if(!step.Reply||step.Message is null||Plan.Profile.Messages[step.Message].Kind!="secs")return null;
            var prior=Plan.Visible.Where(i=>i<index && Plan.KindOf(i)==StepKind.Send && IsAnswerTo(step,Plan.Scenario.Steps[i]));
            var pending=prior.Select(i=>_sentSecsOperations.GetValueOrDefault(i)).Where(p=>p is not null&&!p.Consumed&&p.Item==item).ToArray();
            if(pending.Length!=1)
                throw new Halt("중단","No unique prior outgoing HSMS transaction for this response occurrence. No response was accepted.");
            return pending[0];
        }

        private void RecordAcceptedSecsPrimary(int index,Arrival arrival)
        {
            if(arrival.Message is HsmsMessage{NeedsAnswer:true,SessionEpoch:not null})
                _acceptedSecsPrimaries[index]=arrival;
        }

        private HsmsMessage? AcceptedQuestionFor(int index,Step reply,LinkItem item)
        {
            int[] planned=Plan.Visible.Where(i=>i<index&&Plan.KindOf(i)==StepKind.Auto&&IsAnswerTo(reply,Plan.Scenario.Steps[i])).ToArray();
            var accepted=planned.Where(i=>!_answeredSecsPrimaries.Contains(i)&&_acceptedSecsPrimaries.ContainsKey(i))
                .Select(i=>(Index:i,Arrival:_acceptedSecsPrimaries[i])).ToArray();
            if(planned.Length>0)
            {
                if(accepted.Length!=1||accepted[0].Arrival.Item!=item||!InCurrentEpoch(accepted[0].Arrival))return null;
                _answeredSecsPrimaries.Add(accepted[0].Index); // once attempted, never reuse after a failure
                return (HsmsMessage)accepted[0].Arrival.Message;
            }

            // A legacy answer-only row is allowed only for one unambiguous not-yet-used actual primary.
            // No latest-match fallback when the plan specifies a prior receive.
            var (stream,function)=SecsName.Of(reply.Message!);
            var candidates=_inbox.Where(a=>!a.Taken&&a.Item==item&&InCurrentEpoch(a)&&
                a.Message is HsmsMessage{NeedsAnswer:true,Message:var secs}&&secs.Stream==stream&&secs.Function==function-1).ToArray();
            if(candidates.Length!=1)return null;
            candidates[0].Taken=true;
            return (HsmsMessage)candidates[0].Message;
        }
    }
}
