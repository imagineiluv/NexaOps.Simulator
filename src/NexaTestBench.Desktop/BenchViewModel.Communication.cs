using System;
using System.Collections.Generic;
using System.Linq;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop
{
    public sealed partial class BenchViewModel
    {
        private readonly CommunicationTimeline _communication=new();
        private string _communicationSearch="",_communicationProtocol="전체",_communicationDirection="전체",_communicationLink="전체";
        private bool _communicationPaused,_communicationOnlyPinned,_communicationWatchOnly,_communicationChangesOnly,_communicationDirty,_refreshingCommunication;
        private long _communicationScope;
        private int _communicationMatches;
        private CommunicationTimelineRow[]? _communicationFrozen;
        private IReadOnlyList<CommunicationTimelineRow> _communicationRows=Array.Empty<CommunicationTimelineRow>();
        private CommunicationTimelineRow? _selectedCommunicationRow;
        public IReadOnlyList<string> CommunicationProtocols {get;}=new[]{"전체","PLC","SECS"};
        public IReadOnlyList<string> CommunicationDirections {get;}=new[]{"전체","PLC 관측","RX 수신","TX 시도"};
        public IReadOnlyList<string> CommunicationLinks=>new[]{"전체"}.Concat(Links.Select(r=>r.Item.Setup.Link.Id))
            .Concat(_communicationRows.Select(r=>r.LinkId)).Distinct(StringComparer.Ordinal).ToArray();
        public string CommunicationSearch {get=>_communicationSearch;set{if(_communicationSearch==value)return;_communicationSearch=value??"";Notify();ProjectCommunication();}}
        public string CommunicationProtocol {get=>_communicationProtocol;set{if(value is null||_communicationProtocol==value)return;_communicationProtocol=value;Notify();ProjectCommunication();}}
        public string CommunicationDirection {get=>_communicationDirection;set{if(value is null||_communicationDirection==value)return;_communicationDirection=value;Notify();ProjectCommunication();}}
        public string CommunicationLink {get=>_communicationLink;set{if(value is null||_communicationLink==value)return;_communicationLink=value;Notify();ProjectCommunication();}}
        public bool CommunicationOnlyPinned {get=>_communicationOnlyPinned;set{if(_communicationOnlyPinned==value)return;_communicationOnlyPinned=value;Notify();ProjectCommunication();}}
        public bool CommunicationWatchOnly {get=>_communicationWatchOnly;set{if(_communicationWatchOnly==value)return;_communicationWatchOnly=value;Notify();ProjectCommunication();}}
        public bool CommunicationChangesOnly {get=>_communicationChangesOnly;set{if(_communicationChangesOnly==value)return;_communicationChangesOnly=value;Notify();ProjectCommunication();}}
        public bool CommunicationPaused
        {
            get=>_communicationPaused;
            set
            {
                if(_communicationPaused==value)return;_communicationPaused=value;
                _communicationFrozen=value?_communication.Snapshot(_communicationScope):null;
                Notify();ProjectCommunication();
            }
        }
        public long CommunicationOmitted=>_communication.Omitted;
        public string CommunicationSummary=>$"{(CommunicationPaused?"표시 정지 · 통신 계속":"실시간 관측")} · 표시 {CommunicationRows.Count}/{_communicationMatches}(최대500) · 고정 {_communication.PinCount}/32 · 관심 {_communication.WatchCount}/32 · 순환 밀림 {CommunicationOmitted} · 표시 실패 {_communication.CaptureErrors}";
        public IReadOnlyList<CommunicationTimelineRow> CommunicationRows=>_communicationRows;
        public CommunicationTimelineRow? SelectedCommunicationRow
        {
            get=>_selectedCommunicationRow;
            set
            {
                if(_refreshingCommunication||ReferenceEquals(_selectedCommunicationRow,value))return;
                if(value is not null&&!_communicationRows.Contains(value))return;
                _selectedCommunicationRow=value;Notify();NotifyMany(nameof(CommunicationPinText),nameof(CanPinCommunication),nameof(CommunicationWatchText),nameof(CanWatchCommunication));
            }
        }
        public bool CanPinCommunication=>SelectedCommunicationRow is not null&&(_communication.Pinned(SelectedCommunicationRow.Sequence)||_communication.PinCount<CommunicationTimeline.PinLimit);
        public string CommunicationPinText=>SelectedCommunicationRow is { } row&&_communication.Pinned(row.Sequence)?"고정 해제":"고정";
        internal void ToggleCommunicationPin()
        {
            if(SelectedCommunicationRow is not { } row||!_communication.TogglePin(row))return;
            ProjectCommunication();
        }
        public bool CanWatchCommunication=>SelectedCommunicationRow is { } row&&(_communication.Watched(row)||_communication.WatchCount<CommunicationTimeline.PinLimit);
        public string CommunicationWatchText=>SelectedCommunicationRow is { } row&&_communication.Watched(row)?"관심 해제":"관심";
        internal void ToggleCommunicationWatch()
        {
            if(SelectedCommunicationRow is not { } row||!_communication.ToggleWatch(row))return;
            ProjectCommunication();
        }
        internal void ClearCommunicationPinsAndWatches(){_communication.ClearPinsAndWatches();ProjectCommunication();}
        internal void ResetCommunicationFilters()
        {
            _communicationSearch="";_communicationProtocol=_communicationDirection=_communicationLink="전체";_communicationOnlyPinned=_communicationWatchOnly=_communicationChangesOnly=false;
            NotifyMany(nameof(CommunicationSearch),nameof(CommunicationProtocol),nameof(CommunicationDirection),nameof(CommunicationLink),nameof(CommunicationOnlyPinned),nameof(CommunicationWatchOnly),nameof(CommunicationChangesOnly));
            ProjectCommunication();
        }
        private void RefreshCommunicationScope()
        {
            long scope=Profile is null?0:_communication.ScopeOf(Profile.Profile);
            if(scope!=_communicationScope)
            {
                _communicationScope=scope;_communicationFrozen=CommunicationPaused?_communication.Snapshot(scope):null;
                _selectedCommunicationRow=null;_communicationLink="전체";
                NotifyMany(nameof(CommunicationLink),nameof(CommunicationLinks));ProjectCommunication();
            }
            else Notify(nameof(CommunicationLinks));
        }
        private void ProjectCommunication()
        {
            var snapshot=_communicationFrozen??_communication.Snapshot(_communicationScope);
            long? chosen=_selectedCommunicationRow?.Sequence;
            _communicationRows=_communication.Project(snapshot,CommunicationProtocol,CommunicationDirection,CommunicationLink,CommunicationSearch,CommunicationOnlyPinned,CommunicationWatchOnly,CommunicationChangesOnly,out _communicationMatches);
            _selectedCommunicationRow=_communicationRows.FirstOrDefault(r=>r.Sequence==chosen)??_communicationRows.FirstOrDefault();
            _refreshingCommunication=true;
            try{NotifyMany(nameof(CommunicationRows),nameof(SelectedCommunicationRow),nameof(CommunicationSummary),nameof(CommunicationOmitted),nameof(CommunicationLinks),nameof(CommunicationPinText),nameof(CanPinCommunication),nameof(CommunicationWatchText),nameof(CanWatchCommunication));}
            finally{_refreshingCommunication=false;}
        }
        private void PulseCommunication()
        {
            if(!_communicationDirty)return;_communicationDirty=false;
            if(!CommunicationPaused)ProjectCommunication();
            else NotifyMany(nameof(CommunicationOmitted),nameof(CommunicationSummary));
        }
        private void CaptureCommunication(LinkHappening happening)
        {try{CaptureCommunicationCore(happening);}catch(Exception){_communication.DroppedObservation();_communicationDirty=true;}}
        private void CaptureCommunicationCore(LinkHappening happening)
        {
            if(!IsCurrentLink(happening.Item)||happening.Item.Setup.Link.Kind!="mc3e"||!happening.Item.Setup.Link.Signals)return;
            if(happening is PlcFieldCame field&&field.Item.Status.State==ConnectionState.Connected&&field.Item.Setup.Profile.PlcItems.ContainsKey(field.Field))
            {
                string? previous=null;bool truncated=false;
                if(_observations.TryGetValue(field.Item,out var history)&&history.Typed.TryGetValue(field.Field,out var prior))
                {
                    // Selected detail cache truncates at 128 chars; never compare preview as exact data.
                    truncated=prior.Value.Length>128;previous=truncated?null:prior.Value;
                }
                // Native typed event is a real change observation; label first when no prior was observed.
                bool change=truncated||previous is not null&&previous!=field.Value;
                _communication.Plc(field.Item,field.Stamp,_desk.Time.GetLocalNow(),field.Field,field.Value,change,previous,truncated);_communicationDirty=true;
            }
            else if(happening is LevelsCame levels&&levels.Item.Status.State==ConnectionState.Connected)
            {
                // Initial known values and changed entries only. Never turn missing keys into OFF; no new read or write.
                foreach(var pair in levels.Now)
                {
                    bool existed=levels.Before is not null&&levels.Before.ContainsKey(pair.Key);
                    if(existed&&levels.Before![pair.Key]==pair.Value)continue;
                    _communication.Plc(levels.Item,levels.Stamp,_desk.Time.GetLocalNow(),pair.Key,pair.Value?"ON":"OFF",existed,existed?(levels.Before![pair.Key]?"ON":"OFF"):null);_communicationDirty=true;
                }
            }
        }
        private void CaptureCommunication(LinkTraffic traffic)
        {try{CaptureCommunicationCore(traffic);}catch(Exception){_communication.DroppedObservation();_communicationDirty=true;}}
        private void CaptureCommunicationCore(LinkTraffic traffic)
        {
            if(traffic is MessagePassed {Message:HsmsMessage hsms} message&&IsCurrentLink(message.Item)&&message.Item.Setup.Link.Kind=="hsms")
            {_communication.Secs(message.Item,message.Stamp,_desk.Time.GetLocalNow(),message.Sent,hsms);_communicationDirty=true;}
        }
    }
}