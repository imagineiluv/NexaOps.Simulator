using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop
{
    // The original monotonic event stamp and local sequence are the row identity. They are not a wire capture or a scenario-step ID.
    public sealed record CommunicationTimelineRow(long Sequence,long Stamp,DateTimeOffset At,long Scope,string Protocol,string Direction,
        string LinkId,string LinkName,string ModeId,string ModeName,string Identity,string Transaction,string Value,bool IsChange,string? PreviousValue,bool PreviousTruncated,string Detail,string Sml,string Hex,string StepEvidence)
    {
        public string Source=>"관측 #"+Sequence.ToString(CultureInfo.InvariantCulture);
        public string DisplayValue=>Protocol=="PLC"?(PreviousTruncated?"이전 표시 제한":PreviousValue is null?"미관측":PreviousValue.Length==0?"(빈 문자열)":PreviousValue)+" → "+(Value.Length==0?"(빈 문자열)":Value):Value;
    }

    internal sealed class CommunicationTimeline
    {
        internal const int Capacity=2000, ProjectionLimit=500, PinLimit=32;
        private const int ValueLimit=2048, BodyLimit=8192, NodeLimit=128, PayloadPointsLimit=256;
        private const string NoStep="시험 단계와 연결하는 직접 증거 미확인 (시각/메시지명으로 추정하지 않음).";
        private const string NoHex="원본 패킷 HEX 미수집. 디코딩된 데이터만 표시합니다.";
        private readonly Queue<CommunicationTimelineRow> _rows=new();
        private readonly Dictionary<long,CommunicationTimelineRow> _pins=new();
        private readonly HashSet<(long Scope,string Mode,string Protocol,string Link,string Identity)> _watches=new();
        private readonly ConditionalWeakTable<Profile,ScopeIdentity> _scopes=new();
        private sealed record ScopeIdentity(long Value);
        private long _nextScope,_nextRow,_omitted,_captureErrors;
        internal long Omitted=>_omitted;
        internal long CaptureErrors=>_captureErrors;
        internal void DroppedObservation()=>_captureErrors++;
        internal long ScopeOf(Profile profile)=>_scopes.GetValue(profile,_=>new(++_nextScope)).Value;
        internal bool Pinned(long sequence)=>_pins.ContainsKey(sequence);
        internal int PinCount=>_pins.Count;
        internal int WatchCount=>_watches.Count;
        private static (long,string,string,string,string) WatchKey(CommunicationTimelineRow row)=>(row.Scope,row.ModeId,row.Protocol,row.LinkId,row.Identity);
        internal bool Watched(CommunicationTimelineRow row)=>_watches.Contains(WatchKey(row));
        internal bool ToggleWatch(CommunicationTimelineRow row)=>_watches.Remove(WatchKey(row))||(_watches.Count<PinLimit&&_watches.Add(WatchKey(row)));
        internal void ClearPinsAndWatches(){_pins.Clear();_watches.Clear();}
        internal bool TogglePin(CommunicationTimelineRow row)
        {
            if(_pins.Remove(row.Sequence))return true;
            if(_pins.Count>=PinLimit)return false;
            _pins[row.Sequence]=row;return true;
        }
        internal CommunicationTimelineRow[] Snapshot(long scope)=>_rows.Concat(_pins.Values).Where(r=>r.Scope==scope)
            .GroupBy(r=>r.Sequence).Select(g=>g.First()).OrderByDescending(r=>r.Sequence).ToArray();
        internal IReadOnlyList<CommunicationTimelineRow> Project(IEnumerable<CommunicationTimelineRow> rows,string protocol,string direction,string link,string search,bool pinned,bool watched,bool changes,out int matches)
        {
            string query=search.Trim();
            bool Contains(string? text)=>text?.IndexOf(query,StringComparison.OrdinalIgnoreCase)>=0;
            var matching=rows.Where(r=>(protocol=="전체"||r.Protocol==protocol)&&(direction=="전체"||r.Direction==direction)&&
                (link=="전체"||r.LinkId==link)&&(!pinned||Pinned(r.Sequence))&&(!watched||Watched(r))&&(!changes||r.IsChange)&&
                (query.Length==0||Contains(r.LinkName)||Contains(r.LinkId)||Contains(r.Identity)||Contains(r.Transaction)||Contains(r.Value)||Contains(r.Sml)||Contains(r.Detail)))
                .ToArray();
            matches=matching.Length;return matching.Take(ProjectionLimit).ToArray();
        }
        private void Add(LinkItem item,long stamp,DateTimeOffset at,string protocol,string direction,string identity,string transaction,string value,bool changed,string detail,string sml,string hex,string? previous=null,bool previousTruncated=false)
        {
            var setup=item.Setup;
            long sequence=++_nextRow;
            var row=new CommunicationTimelineRow(sequence,stamp,at,ScopeOf(setup.Profile),protocol,direction,setup.Link.Id,setup.Link.Name,setup.Mode.Id,setup.Mode.Name,
                identity,transaction,Bound(value,ValueLimit),changed,previous is null?null:Bound(previous,ValueLimit),previousTruncated,Bound($"관측 #{sequence} · 연결 {setup.Link.Name} / {setup.Mode.Name}\n발생 stamp: {stamp}\n"+detail,BodyLimit),Bound(sml,BodyLimit),Bound(hex,BodyLimit),NoStep);
            _rows.Enqueue(row);
            if(_rows.Count>Capacity){_rows.Dequeue();_omitted++;}
        }
        internal void Plc(LinkItem item,long stamp,DateTimeOffset at,string alias,string value,bool changed,string? previous=null,bool previousTruncated=false)
        {
            var profile=item.Setup.Profile;
            bool typed=profile.PlcItems.TryGetValue(alias,out var definition);
            string? address=typed?definition!.Address:profile.Signals.GetValueOrDefault(alias);
            if(address is null)return; // only a field declared by the actual link's own profile
            string type=typed?definition!.RepresentationName+" / Points "+definition.Points+(definition.ReadOnly?" / RO":""):"BIT / 1";
            string before=previousTruncated?"이전 표시 제한 (정확한 값 미보관)":previous is null?"미관측":previous.Length==0?"(빈 문자열)":Bound(previous,ValueLimit);
            string detail=$"관측된 PLC 값 · {(changed?"변경":previous is null?"첫 관측":"관측")}\n항목: {alias}\n주소: {address}\n자료형: {type}\n이전: {before}\n현재: "+(value.Length==0?"(빈 문자열)":Bound(value,ValueLimit));
            Add(item,stamp,at,"PLC","PLC 관측",address,"해당 없음",value,changed,detail,"PLC 디코딩 값 (SML 해당 없음)",NoHex+"\n\n"+PlcConversion(definition,value),previous,previousTruncated);
        }
        // This is a bounded interpretation of a decoded observed value, not a capture of the device's raw memory.
        internal static string PlcConversion(PlcItemDefinition? definition,string observed)
        {
            const int conversionLimit=32;
            const string label="정의 기반 환산 · 원본 패킷/실제 원시 워드 아님";
            if(observed.Length>ValueLimit || definition is not null&&definition.Points>conversionLimit)
                return label+"\n환산 제한 (값/Points 표시 한도 초과)";
            if(definition is null)
                return label+"\n"+(observed=="ON"?"BIT: 1":observed=="OFF"?"BIT: 0":"환산 불가 (관측 BIT 값 아님)");
            if(definition.ValidationError is not null)
                return label+"\n환산 불가 (정의 오류)";
            try
            {
                if(definition.IsWordBit||definition.IsBitDevice)
                {
                    bool[] bits=definition.EncodeBits(observed);
                    return label+"\nBIT: "+string.Concat(bits.Select(bit=>bit?'1':'0'))+
                        (definition.IsWordBit?"\nWORD 일부 비트만 해당 · 나머지 비트 미관측":"");
                }
                if(definition.WordCount>conversionLimit)return label+"\n환산 제한 (WORD 표시 한도 초과)";
                ushort[] words=definition.Encode(observed);
                if(definition.Decode(words)!=observed)return label+"\n환산 불가 (정규 값 불일치)";
                return label+"\nWORD 순서 · 부호 없는 10진수 / HEX\n"+
                    string.Join("\n",words.Select((word,index)=>$"[{index}] {word.ToString(CultureInfo.InvariantCulture)} / 0x{word:X4}"))+
                    "\n배율 "+definition.Multiplier.ToString(CultureInfo.InvariantCulture)+" 적용 정의 · 패딩/비트 원본은 미확인";
            }
            catch(Exception e) when(e is ArgumentException or FormatException or InvalidOperationException or OverflowException)
            {return label+"\n환산 불가 (관측 값과 정의 불일치)";}
        }
        internal void Secs(LinkItem item,long stamp,DateTimeOffset at,bool sent,HsmsMessage observed)
        {
            var message=observed.Message;
            string code=$"S{message.Stream}F{message.Function}";
            string number=sent?(message.SystemBytes==0?"미확정":$"요청값 0x{message.SystemBytes:X8}"):$"0x{message.SystemBytes:X8}";
            string identity=sent?"TX 시도: 로컬 요청 객체만 기록, 실제 전송/ACK 확인 아님":"RX 수신: 실제 디코딩된 SECS-II 메시지";
            string session=observed.SessionEpoch is Guid epoch&&epoch!=Guid.Empty?epoch.ToString("D"):"미확인";
            string detail=$"{identity}\n메시지: {code}\nW: {(message.ReplyExpected?1:0)}\nSystem Bytes: {number}\n세션 epoch: {session}\n로컬 SECS 역할: {observed.LocalSecsRole??"미확인"}";
            string sml="본문 없음",hex=NoHex,preview="";
            if(message.Root is Item body)
            {
                // Bound BEFORE traversing/formatting; no expensive unbounded ToString or packet re-encoding in the event callback.
                if(Fits(body))
                {
                    try
                    {
                        sml=SmlText.Write(body);preview=Bound(SmlText.WriteLine(body),ValueLimit);
                        var fields=new List<string>();var binary=new List<string>();Read(body,"$",fields,binary);
                        detail+="\n\n"+(sent?"TX 요청 객체 항목 (실제 전송 증거 아님)":"RX 실제 항목")+" 위치 / 타입 / 값 (이름 추정 안 함)\n"+string.Join("\n",fields);
                        if(binary.Count>0)hex+="\n\n"+(sent?"TX 객체의 B 항목 내용 (전송 증거 아님)":"RX에서 디코딩한 B 항목 내용 (전체 패킷 아님)")+"\n"+string.Join("\n",binary);
                    }
                    catch(Exception e) when(e is ArgumentException or InvalidOperationException or FormatException)
                    {sml="본문 표시 불가 (디코딩 객체 형식)";preview="";hex=NoHex;}
                }
                else sml="본문 표시 생략 (표시 안전 한도 초과; 수신 사실만 기록)";
            }
            Add(item,stamp,at,"SECS",sent?"TX 시도":"RX 수신",code,number,preview,false,detail,sml,hex);
        }
        private static bool Fits(Item root)
        {
            int nodes=0,points=0;var pending=new Stack<(Item Item,int Depth)>();pending.Push((root,0));
            while(pending.Count>0)
            {
                var (item,depth)=pending.Pop();if(++nodes>NodeLimit||depth>16||item.Count>PayloadPointsLimit)return false;
                if(item.Format==SecsFormat.List)
                {if(item.Count>NodeLimit-nodes-pending.Count)return false;foreach(var child in item.Items)pending.Push((child,depth+1));}
                else {points+=item.Count;if(points>PayloadPointsLimit)return false;}
            }
            return true;
        }
        private static void Read(Item item,string path,List<string> fields,List<string> binary)
        {
            string name=$"{path} {SmlText.TagOf(item.Format)}[{item.Count}]";
            if(item.Format==SecsFormat.List)
            {fields.Add(name);for(int i=0;i<item.Count;i++)Read(item.Items[i],path+"["+(i+1)+"]",fields,binary);return;}
            string value=SmlText.ValueOf(item);fields.Add(name+" = "+(value.Length==0?"(빈 값)":value));
            if(item.Format==SecsFormat.Binary)binary.Add(name+" = "+value);
        }
        private static string Bound(string value,int max)=>value.Length<=max?value:value.Substring(0,max)+"… (표시 제한)";
    }
}