using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    // Run-local scope. It is not a credential or execution authority; callers still require owner admission.
    public sealed record SecsObservationScope(Guid RunId,string ProfileId,string ProfileRevision,string EffectiveBindingRevision,string ModeId,string ScenarioId);
    public enum SecsObservationPhase { EligibleReceived, Duplicate, RetiredEpoch, Uncorrelated, CapacityExceeded, Accepted, Rejected, Late, ConnectionLost, SendRequested, LocalSendCompleted, SendOutcomeUnknown }
    // Deliberately no body, endpoint, exception text, free-form message name or other payload.
    public sealed record SecsObservationEvent(long Sequence,SecsObservationPhase Phase,string LinkId,int? StepIndex,
        Guid? SessionEpoch,Guid? OperationId,byte? Stream,byte? Function,bool? ReplyExpected,ushort? DeviceId,uint? SystemBytes,
        DateTimeOffset ObservedUtc,long MonotonicTimestamp);
    public sealed record SecsObservationSnapshot(SecsObservationScope Scope,long Cursor,bool Gap,bool Completed,IReadOnlyList<SecsObservationEvent> Events);

    internal sealed class SecsObservationJournal
    {
        private readonly object _gate=new();
        private readonly Queue<SecsObservationEvent> _events=new();
        private readonly int _capacity;
        private long _cursor;
        private bool _completed;
        public SecsObservationJournal(SecsObservationScope scope,int capacity=256)
        {
            Scope=scope??throw new ArgumentNullException(nameof(scope));
            if(capacity<1||capacity>256)throw new ArgumentOutOfRangeException(nameof(capacity));
            _capacity=capacity;
        }
        public SecsObservationScope Scope{get;}
        public void Append(SecsObservationPhase phase,string linkId,int? stepIndex,Guid? epoch,Guid? operation,
            byte? stream,byte? function,bool? wait,ushort? device,uint? systemBytes,DateTimeOffset utc,long stamp)
        {
            lock(_gate)
            {
                if(_completed)return;
                if(_events.Count==_capacity)_events.Dequeue();
                _events.Enqueue(new SecsObservationEvent(++_cursor,phase,linkId,stepIndex,epoch,operation,stream,function,wait,device,systemBytes,utc,stamp));
            }
        }
        public SecsObservationSnapshot Read(SecsObservationScope scope,long after)
        {
            lock(_gate)
            {
                if(scope!=Scope||after<0||after>_cursor)throw new ArgumentException("Unknown or stale observation scope/cursor.");
                bool gap=_events.Count>0&&after<_events.Peek().Sequence-1;
                return new SecsObservationSnapshot(Scope,_cursor,gap,_completed,Array.AsReadOnly(_events.Where(e=>e.Sequence>after).ToArray()));
            }
        }
        public void Complete(){lock(_gate)_completed=true;}
    }

    public sealed partial class ScenarioRun
    {
        private volatile SecsObservationJournal? _secsObservation;
        /// <summary>Explicit opt-in, only for isolated loopback runs. Default execution remains unchanged.</summary>
        public bool ObserveSecsMetadata{get;init;}
        public SecsObservationScope? SecsObservationScope=>_secsObservation?.Scope;
        /// <summary>Returns an immutable copy; no transport queries, no commands and no mutable history.</summary>
        public SecsObservationSnapshot ReadSecsObservation(SecsObservationScope scope,long afterCursor)=>
            (_secsObservation??throw new InvalidOperationException("SECS metadata observation was not admitted.")).Read(scope,afterCursor);
        private void InitializeSecsObservation()
        {
            if(!ObserveSecsMetadata)return;
            if(!_items.Any(i=>i.Setup.Link.Kind=="hsms") || _items.Any(i=>i.Setup.Host!="127.0.0.1" ||
                (i.Status.IsOpen&&i.OpenedAddress!=i.Setup.Address)))
                throw new InvalidOperationException("SECS metadata observation requires an isolated literal-loopback run.");
            string revision=Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(Plan.Profile.Written))).ToLowerInvariant();
            _secsObservation=new SecsObservationJournal(new SecsObservationScope(Guid.NewGuid(),Plan.Profile.Id,revision,
                Plan.Profile.EffectiveBindingRevision??"",Plan.Mode.Id,Plan.Scenario.Id));
        }
        private void ObserveSecs(SecsObservationPhase phase,LinkItem item,HsmsMessage? hsms=null,int? index=null,Guid? epoch=null,
            Guid? operation=null,bool headerKnown=true)
        {
            var journal=_secsObservation;
            if(journal is null||item.Setup.Link.Kind!="hsms"||!_items.Contains(item))return;
            // Outbound constructed primary metadata is not an actual assigned wire header. Do not invent those fields.
            journal.Append(phase,item.Setup.Link.Id,index,epoch??hsms?.SessionEpoch,operation??hsms?.OperationId,
                hsms?.Message.Stream,hsms?.Message.Function,hsms?.Message.ReplyExpected,headerKnown?hsms?.Message.DeviceId:null,
                headerKnown?hsms?.Message.SystemBytes:null,_time.GetUtcNow(),_time.GetTimestamp());
        }
    }
}