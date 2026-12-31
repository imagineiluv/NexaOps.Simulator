using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed partial class WorkflowDraftWorkspace
    {
        private const string ClipSchema="nexa-testbench-steps/1";
        private const int MaxBatch=128, MaxClip=256*1024;

        private int[] Selection(int scenario,IEnumerable<int> selected)
        {
            if(scenario<0||scenario>=Draft.ItemsOf(DraftList.Scenarios).Count)return Array.Empty<int>();
            var result=selected.Distinct().OrderBy(i=>i).ToArray();
            return result.Length>0&&result.Length<=MaxBatch&&result.All(i=>i>=0&&i<Draft.StepsOf(scenario).Count)?result:Array.Empty<int>();
        }
        private string? CommitBatch(ProfileDraft candidate)
        {
            var errors=candidate.Check(ReadDraft);
            if(errors.Count>0)return "변경 전 검증 실패: "+errors[0].Text;
            Draft.Replace(candidate);
            return null;
        }
        private string DefinitionRevision()=>Bcl.ToHexString(Bcl.Sha256(System.Text.Encoding.UTF8.GetBytes(new JsonObject{["participants"]=Draft.Root["participants"]?.DeepClone(),["modes"]=Draft.Root["modes"]?.DeepClone(),["links"]=Draft.Root["links"]?.DeepClone(),["messages"]=Draft.Root["messages"]?.DeepClone(),["signals"]=Draft.Root["signals"]?.DeepClone(),["plcItems"]=Draft.Root["plcItems"]?.DeepClone(),["nativeBinding"]=_bound?.EffectiveBindingRevision}.ToJsonString())));
        private static int? TimerRef(JsonNode? node)=>node is JsonValue v&&v.TryGetValue<int>(out int i)&&i>=0?i:null;
        private static double? Numeric(JsonNode? node)=>node?.GetValueKind()==JsonValueKind.Number&&
            double.TryParse(node.ToJsonString(),NumberStyles.Float,CultureInfo.InvariantCulture,out double value)&&
            !double.IsNaN(value)&&!double.IsInfinity(value)?value:null;
        private static int? Ref(JsonNode? node)
        {
            if(node?.GetValueKind()!=JsonValueKind.Number)return null;
            string raw=node.ToJsonString();
            if(raw.Length>128)return null;
            var match=Regex.Match(raw,@"^(-?)([0-9]+)(?:\.([0-9]+))?(?:[eE]([+-]?[0-9]+))?$");
            if(!match.Success)return null;
            int exponent=0;
            if(match.Groups[4].Success&&!int.TryParse(match.Groups[4].Value,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out exponent))return null;
            string fraction=match.Groups[3].Value;
            string digits=(match.Groups[2].Value+fraction).TrimStart('0');
            if(digits.Length==0)return 0;
            if(match.Groups[1].Value=="-")return null;
            long scale=(long)exponent-fraction.Length;
            if(scale<0)
            {
                long remove=-scale;
                if(remove>=digits.Length||digits.Skip(digits.Length-(int)remove).Any(c=>c!='0'))return null;
                digits=digits.Substring(0,digits.Length-(int)remove);
            }
            else if(scale>0)
            {
                if(scale+digits.Length>10)return null;
                digits+=new string('0',(int)scale);
            }
            return int.TryParse(digits,NumberStyles.None,CultureInfo.InvariantCulture,out int result)?result:null;
        }
        private static bool ImplicitSince(JsonObject step,int old)=>old>0&&step["limit"] is not null&&step["since"] is null&&!ProfileDraft.FlagOf(step,"wait");
        private static JsonObject Owner(ProfileDraft draft,int scenario)=>(JsonObject)draft.ItemsOf(DraftList.Scenarios)[scenario].Node!;
        private static string? RemapReferences(JsonObject owner, List<(JsonObject Step,int Was)> order)
        {
            var map=order.Select((x,i)=>(x.Was,i)).Where(x=>x.Was>=0).ToDictionary(x=>x.Was,x=>x.i);
            for(int row=0;row<order.Count;row++)
            {
                var (step,was)=order[row];if(was<0)continue;
                int? since=Ref(step["since"]);
                if(step["since"] is not null&&since is null)return "시간 기준 인덱스는 유한 정수여야 합니다.";
                if(since is null&&ImplicitSince(step,was))since=was-1;
                if(since is int reference)
                {
                    if(!map.TryGetValue(reference,out int destination)||destination>=row)return "시간 기준 단계가 앞에 있어야 합니다. 선택 및 순서를 확인하세요.";
                    if(step["since"] is not null||destination!=row-1)step["since"]=destination;
                }
                if(ProfileDraft.FlagOf(step,"wait")&&((map.TryGetValue(was+1,out int successor)&&successor!=row+1)||(!map.ContainsKey(was+1)&&row!=order.Count-1)))
                    return "대기 단계는 원래 다음 단계와 함께 이동해야 합니다.";
                // A reply must not silently acquire a different predecessor when moved.
                if(ProfileDraft.FlagOf(step,"reply")&&was>0&&(!map.TryGetValue(was-1,out int previous)||previous!=row-1))
                    return "응답 단계는 원래 요청 단계와 함께 이동해야 합니다.";
            }
            if(owner["timers"] is JsonArray timers)
                foreach(var timer in timers.OfType<JsonArray>())
                {
                    if(timer.Count!=3||TimerRef(timer[1]) is not int start||TimerRef(timer[2]) is not int end||
                        !map.TryGetValue(start,out int from)||!map.TryGetValue(end,out int to)||from>=to)return "타이머 시작/끝 순서를 유지해야 합니다.";
                    timer[1]=from;timer[2]=to;
                }
            owner["steps"]=new JsonArray(order.Select(x=>(JsonNode?)x.Step.DeepClone()).ToArray());
            return null;
        }
        public string? MoveBatch(int scenario,IEnumerable<int> selected,int by,bool keepSlots,out int[] moved)
        {
            moved=Selection(scenario,selected);
            if(moved.Length==0||by is not (-1 or 1))return "단계를 선택하세요.";
            var copy=ProfileDraft.Read(Draft.Written)!;
            var old=copy.StepsOf(scenario);
            var set=moved.ToHashSet();
            if(by<0&&set.Contains(0)||by>0&&set.Contains(old.Count-1))return "선택 단계가 이미 이동 경계에 있습니다.";
            var order=old.Select((step,index)=>(Step:step,Was:index)).ToList();
            var positions=by<0?moved:moved.Reverse().ToArray();
            foreach(int index in positions)
            {
                int at=order.FindIndex(x=>x.Was==index);
                if(at+by>=0&&at+by<order.Count&&!set.Contains(order[at+by].Was))
                    (order[at],order[at+by])=(order[at+by],order[at]);
            }
            var times=old.Select(s=>s["t"]?.DeepClone()).ToArray();
            if(keepSlots)for(int i=0;i<order.Count;i++)order[i].Step["t"]=times[i];
            string? error=RemapReferences(Owner(copy,scenario),order);
            if(error is not null)return error;
            error=CommitBatch(copy);
            if(error is null)moved=order.Select((x,i)=>(x.Was,i)).Where(x=>set.Contains(x.Was)).Select(x=>x.i).ToArray();
            return error;
        }
        public string? CopyBatch(int scenario,IEnumerable<int> selected,out string? clip)
        {
            clip=null;var indexes=Selection(scenario,selected);
            if(indexes.Length==0)return "복사할 단계를 선택하세요.";
            var steps=Draft.StepsOf(scenario);
            var map=indexes.Select((index,i)=>(index,i)).ToDictionary(x=>x.index,x=>x.i);
            var rows=new JsonArray();
            foreach(int index in indexes)
            {
                var step=(JsonObject)steps[index].DeepClone();
                int? since=Ref(step["since"]);
                if(step["since"] is not null&&since is null)return "시간 기준 인덱스는 유한 정수여야 합니다.";
                if(since is null&&ImplicitSince(step,index))since=index-1;
                if(since is int r)
                {
                    if(!map.TryGetValue(r,out int local)||local>=map[index])return "시간 기준 단계도 함께 선택하세요.";
                    step["since"]=local;
                }
                if(ProfileDraft.FlagOf(step,"reply")&&(!map.TryGetValue(index-1,out int prior)||prior!=map[index]-1))return "요청/응답을 함께 복사하세요.";
                if(ProfileDraft.FlagOf(step,"wait")&&(!map.TryGetValue(index+1,out int next)||next!=map[index]+1))return "대기 단계와 원래 다음 단계를 함께 복사하세요.";
                rows.Add(step);
            }
            // A timer is scenario-level evidence; never silently clone a partial or rename an existing timer.
            if(Owner(Draft,scenario)["timers"] is JsonArray timers&&timers.OfType<JsonArray>().Any(t=>t.Count==3&&(map.ContainsKey(TimerRef(t[1])??-1)||map.ContainsKey(TimerRef(t[2])??-1))))
                return "타이머가 연결된 단계는 복사할 수 없습니다. 타이머를 별도로 검토하세요.";
            var data=new JsonObject{["schema"]=ClipSchema,["profile"]=ProfileDraft.TextOf(Draft.Root,"id"),["definitions"]=DefinitionRevision(),["steps"]=rows};
            string serialized=data.ToJsonString();
            if(serialized.Length>MaxClip)return "복사 크기 제한을 초과했습니다.";
            clip=serialized;return null;
        }
        public string? PasteBatch(int scenario,int after,string clip,out int[] inserted)
        {
            inserted=Array.Empty<int>();
            if(scenario<0||scenario>=Draft.ItemsOf(DraftList.Scenarios).Count||clip.Length>MaxClip)return "붙여넣기 크기 또는 시나리오가 잘못되었습니다.";
            try
            {
                if(JsonNode.Parse(clip,documentOptions:new JsonDocumentOptions{AllowDuplicateProperties=false}) is not JsonObject envelope||
                    ProfileDraft.TextOf(envelope,"schema")!=ClipSchema||ProfileDraft.TextOf(envelope,"profile")!=ProfileDraft.TextOf(Draft.Root,"id")||
                    ProfileDraft.TextOf(envelope,"definitions")!=DefinitionRevision()||envelope["steps"] is not JsonArray rows||rows.Count<1||rows.Count>MaxBatch||rows.Any(x=>x is not JsonObject))
                    return "같은 프로필 및 정의(MAP/SMD/링크)에서 복사한 단계만 붙여넣을 수 있습니다.";
                var copy=ProfileDraft.Read(Draft.Written)!;var old=copy.StepsOf(scenario);
                if(after<-1||after>=old.Count)return "붙여넣을 위치를 선택하세요.";
                int at=after+1;
                var order=old.Select((step,index)=>(Step:step,Was:index)).ToList();
                double anchor=Numeric(after>=0?old[after]["t"]:old.FirstOrDefault()?["t"])??0;
                double? origin=Numeric(rows[0]!["t"]);
                if(origin is null||origin<0)return "복사된 계획 시간이 잘못되었습니다.";
                double previous=anchor;
                for(int i=0;i<rows.Count;i++)
                {
                    var step=(JsonObject)rows[i]!.DeepClone();
                    if(step["since"] is not null)
                    {
                        if(Ref(step["since"]) is not int local||local<0||local>=i)return "복사된 시간 기준이 잘못되었습니다.";
                        step["since"]=at+local;
                    }
                    else if(step["limit"] is not null&&!ProfileDraft.FlagOf(step,"wait"))return "복사된 제한 시간의 기준 단계가 없습니다.";
                    if(ProfileDraft.FlagOf(step,"reply")&&i==0)return "응답보다 요청이 먼저 있어야 합니다.";
                    if(ProfileDraft.FlagOf(step,"wait")&&i==rows.Count-1)return "대기 단계와 다음 단계가 함께 있어야 합니다.";
                    // Preserve relative timing; never shift existing rows or collapse a wait to zero.
                    if(Numeric(step["t"]) is not double original||original<origin.Value)return "복사된 계획 시간이 잘못되었습니다.";
                    double time=anchor+(original-origin.Value);
                    if(double.IsInfinity(time)||double.IsNaN(time)||time<previous||(at<old.Count&&Numeric(old[at]["t"]) is double nextTime&&time>nextTime))return "복사 단계의 상대 시간이 선택 위치에 맞지 않습니다.";
                    step["t"]=time;previous=time;
                    order.Insert(at+i,(step,-1));
                }
                string? error=RemapReferences(Owner(copy,scenario),order);
                if(error is not null)return error;
                error=CommitBatch(copy);
                if(error is null)inserted=Enumerable.Range(at,rows.Count).ToArray();
                return error;
            }
            catch(JsonException){return "TestBench 단계 JSON 형식이 잘못되었습니다.";}
            catch(InvalidOperationException){return "TestBench 단계 값 형식이 잘못되었습니다.";}
        }
        public string? TimeoutBatch(int scenario,IEnumerable<int> selected,string seconds)
        {
            var indexes=Selection(scenario,selected);
            if(indexes.Length==0||!decimal.TryParse(seconds,NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out decimal value)||value<=0||value>86400)return "제한 시간을 0~86400초 사이의 양수로 입력하세요.";
            var copy=ProfileDraft.Read(Draft.Written)!;
            foreach(int index in indexes)
            {
                var step=copy.StepsOf(scenario)[index];
                if(step["limit"] is not JsonValue v||!v.TryGetValue<string>(out string? old)||old is null)return "이미 단일 제한 시간이 있는 단계만 한 번에 변경할 수 있습니다.";
                var match=Regex.Match(old,@"^(?:(\S+)\s+)?[0-9]+(?:\.[0-9]+)?초$");
                if(!match.Success)return "기존 제한 시간 형식이 다릅니다.";
                step["limit"]=(match.Groups[1].Success?match.Groups[1].Value+" ":"")+value.ToString(CultureInfo.InvariantCulture)+"초";
            }
            return CommitBatch(copy);
        }
    }
}
