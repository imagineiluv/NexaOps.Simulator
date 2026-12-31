using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record LegacyMapStep(int Scenario,int Index,string ScenarioId,string From,string To,bool? WasOn,bool Simple)
    {
        internal string Key=>"S"+Scenario+":"+Index;
        internal string Caption=>$"{ScenarioId} / {Index+1}단계 / {From} → {To} / 기존 {(WasOn==true?"ON":WasOn==false?"OFF":"값 없음")}";
    }
    internal sealed record LegacyMapRow(string Name,string OldAddress,string? NativeAddress,string? Representation,
        string? NativeName,string? NativeDetail,string? DefinitionJson,IReadOnlyList<LegacyMapStep> Steps,IReadOnlyList<string> OtherReferences,string Status)
    {
        internal bool CanMove=>DefinitionJson is not null;
        internal bool CanConvertSteps=>CanMove&&OtherReferences.Count==0&&Steps.All(s=>s.Simple);
    }

    /// <summary>One reviewed local draft transaction; no writes to the MAP, profile file or PLC.</summary>
    internal sealed class LegacyMapRepair
    {
        private readonly NativeSourceSnapshot _source;
        private readonly string _revision;
        internal IReadOnlyList<LegacyMapRow> Rows {get;}
        private LegacyMapRepair(NativeSourceSnapshot source,string revision,IReadOnlyList<LegacyMapRow> rows)
            =>(_source,_revision,Rows)=(source,revision,rows);

        private static (byte Device,int Start,int? Bit)? Location(string address)
        {
            var field=new PlcItemDefinition(address,address.Contains('.')?"BIT":"I",1);
            return field.ValidationError is null?(field.DeviceCode,field.Start,field.BitOffset):null;
        }
        internal static LegacyMapRepair Preview(ProfileDraft draft,string path)
        {
            var source=NativeSourceSnapshot.Read(path,".xml");
            var catalog=NativeSettingsCatalog.Plc(source.Content,null,null);
            var rows=new List<LegacyMapRow>();
            if(draft.Root["signals"] is not JsonObject signals)return new(source,draft.Written,rows);
            foreach(var signal in signals)
            {
                string name=signal.Key,address=signal.Value!.GetValue<string>();
                if(Location(address) is not { } location)continue; // leave native true bit signals or invalid syntax alone
                var candidates=catalog.Rows.Where(r=>Location(r.Address)==location).ToArray();
                var steps=new List<LegacyMapStep>();var refs=new List<string>();
                foreach(string field in new[]{"signalsOn","safetyOn"})
                    if(Contains(draft.Root[field],name))refs.Add(field);
                var scenarios=draft.Root["scenarios"]!.AsArray();
                for(int s=0;s<scenarios.Count;s++)
                {
                    var scenario=scenarios[s]!.AsObject();string id=(string?)scenario["id"]??$"#{s+1}";
                    if(Contains(scenario["wave"],name))refs.Add(id+" / wave");
                    var list=scenario["steps"]!.AsArray();
                    for(int i=0;i<list.Count;i++)
                    {
                        var step=list[i]!.AsObject();
                        if(Contains(step["see"],name))refs.Add(id+" / "+(i+1)+"단계 see");
                        if((string?)step["sig"]!=name)continue;
                        bool simple=step["from"] is not null&&step["to"] is not null&&step["on"] is not null&&
                            new[]{"early","off","wait","reply","both","skip"}.All(f=>step[f] is null||step[f]?.GetValueKind()==System.Text.Json.JsonValueKind.False)&&
                            new[]{"see","do","ask","at","msg","plcItem","plcValue"}.All(f=>step[f] is null)&&
                            !list.Any(node=>node?["off"]?.GetValueKind()==System.Text.Json.JsonValueKind.True)&&
                            scenario["replay"]?.GetValueKind()!=System.Text.Json.JsonValueKind.True;
                        steps.Add(new(s,i,id,(string?)step["from"]??"?",(string?)step["to"]??"?",(bool?)step["on"],simple));
                    }
                }
                NativeCatalogRow? native=candidates.Length==1?candidates[0]:null;
                bool collision=draft.Root["plcItems"] is JsonObject existing&&existing.ContainsKey(name);
                string? definition=!collision&&native is {CanImport:true,PlcItemJson:not null}?native.PlcItemJson:null;
                string status=collision?"동일 이름의 PLC 데이터 항목이 이미 있습니다.":candidates.Length!=1?
                    (candidates.Length==0?"MAP에 정확한 시작 주소/비트가 없습니다.":"MAP 주소에 여러 항목이 있습니다. 자동 변환하지 않습니다."):
                    definition is null?native!.Support:
                    (native!.Name==name||native.Name.EndsWith("."+name,StringComparison.Ordinal)?"이름·주소 일치":"주소 일치 / 이름 다름: 원본 항목을 직접 확인하세요.");
                if(steps.Count>0||refs.Count>0)status+=" / 기존 단계·참조 확인 필요";
                rows.Add(new(name,address,native?.Address,native?.Type,native?.Name,native?.Detail,definition,steps,refs,status));
            }
            // Multiple legacy aliases for a single native field are not safely resolvable.
            return new(source,draft.Written,rows.Select(row=>row.CanMove&&rows.Count(other=>other.CanMove&&Location(other.NativeAddress!)==Location(row.NativeAddress!))>1
                ?row with{DefinitionJson=null,Status="동일 PLC 주소를 여러 기존 신호가 사용합니다. 직접 확인하세요."}:row).ToArray());
        }
        private static bool Contains(JsonNode? node,string value)=>node switch
        {
            JsonArray list=>list.Any(child=>Contains(child,value)),
            JsonObject obj=>obj.Any(pair=>Contains(pair.Value,value)),
            JsonValue val=>val.GetValueKind()==System.Text.Json.JsonValueKind.String&&val.GetValue<string>()==value,
            _=>false
        };
        private static PlcItemDefinition Field(JsonObject definition)=>new((string)definition["address"]!, (string)definition["representation"]!,
            (int)definition["points"]!, (double?)definition["multiplier"]??1);

        internal string? Apply(ProfileDraft draft,bool confirmed,IReadOnlyDictionary<string,string> stepValues,bool declarationsOnly=false)
        {
            if(!confirmed)return "변환을 취소했습니다.";
            if(draft.Written!=_revision||!_source.Current())return "프로필 또는 MAP이 변경되었습니다. 다시 미리보기 하세요.";
            var chosen=Rows.Where(r=>r.CanMove).ToArray();
            if(chosen.Length==0)return "안전하게 변환할 수 있는 일치 항목이 없습니다.";
            var copy=ProfileDraft.Read(draft.Written)!;
            var items=copy.Root["plcItems"] as JsonObject??new JsonObject();
            if(copy.Root["plcItems"] is null)copy.Root["plcItems"]=items;
            foreach(var row in chosen)
            {
                var definition=JsonNode.Parse(row.DefinitionJson!)!.AsObject();
                items[row.Name]=definition;
                copy.Root["signals"]!.AsObject().Remove(row.Name);
                if(declarationsOnly||!row.CanConvertSteps)continue;
                foreach(var step in row.Steps)
                {
                    if(!stepValues.TryGetValue(step.Key,out string value))return $"{step.Caption}: 실제 값을 직접 입력해야 합니다.";
                    try{if(Field(definition).CanonicalValue(value)!=value)return $"{step.Caption}: MAP 자료형의 정확한 표기를 입력하세요.";}
                    catch(Exception e) when(e is ArgumentException or FormatException or OverflowException){return $"{step.Caption}: {e.Message}";}
                    var node=copy.Root["scenarios"]![step.Scenario]!["steps"]![step.Index]!.AsObject();
                    node.Remove("sig");node.Remove("on");node["plcItem"]=row.Name;node["plcValue"]=value;
                    if(node["limit"] is null)node["limit"]="5초"; // explicit default documented in preview; no inferred value
                }
            }
            draft.Replace(copy);
            return null;
        }
    }
}
