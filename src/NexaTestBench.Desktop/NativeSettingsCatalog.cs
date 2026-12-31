using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using NexaEmulator.Tags;
using NexaSimulator.Secs;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed record NativeSourceSnapshot(string Path,string Content,string Hash)
    {
        internal static NativeSourceSnapshot Read(string path,params string[] extensions)
        {
            var source=NativeImportFileReader.Read(path,extensions);
            return new(path,source.Content,Bcl.ToHexString(Bcl.Sha256(System.Text.Encoding.UTF8.GetBytes(source.Content))));
        }
        internal bool Current()
        {
            try {return Read(Path,System.IO.Path.GetExtension(Path)).Hash==Hash;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException){return false;}
        }
        internal static string Resolve(string yamlPath,string? reference)
        {
            if(string.IsNullOrWhiteSpace(reference))return "";
            if(reference!.Contains('%')||reference!.StartsWith(@"\\",StringComparison.Ordinal))
                throw new InvalidDataException("환경 변수·네트워크 경로는 자동으로 열지 않습니다. 직접 파일을 선택하세요.");
            var path=System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(reference!)?reference!:
                System.IO.Path.Combine(System.IO.Path.GetDirectoryName(yamlPath)!,reference!));
            if(!System.IO.Path.IsPathRooted(path))throw new InvalidDataException("절대 경로가 필요합니다.");
            return path;
        }
    }

    internal sealed record NativeCatalogRow(string Name,string Address,string Type,string Detail,bool CanImport,string? DefinitionJson=null,string? ReferenceReason=null,string? PlcItemJson=null,bool ReadOnlyAlias=false,bool DuplicateAddress=false,string? MapBlock=null,string? MapItem=null)
    {
        public string Support=>ReadOnlyAlias?"읽기 전용 별칭":CanImport?(PlcItemJson is not null?"PLC 데이터 / 값":"가져오기 가능"):"참고 전용: "+(ReferenceReason??"현재 실행 기능 미지원");
    }
    internal sealed record NativeCatalog(IReadOnlyList<NativeCatalogRow> Rows,IReadOnlyList<string> Warnings);
    internal static class NativeSettingsCatalog
    {
        private static readonly Regex Bit=new(@"^(?:(?:SM|M|L)[0-9]{1,7}|[XYB][0-9A-F]{1,6})$",RegexOptions.CultureInvariant);
        private static XDocument Xml(string text,string root)
        {
            using var input=new StringReader(text);
            using var reader=XmlReader.Create(input,new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=NativeImportFileReader.MaxBytes});
            var doc=XDocument.Load(reader,LoadOptions.SetLineInfo);
            if(doc.Root?.Name.LocalName!=root)throw new InvalidDataException("원본 XML 형식이 맞지 않습니다: "+root);
            return doc;
        }
        internal static NativeCatalog Plc(string map,string? io,string? driver)
        {
            var parsed=PlcMapReader.Read(Xml(map,"PLCDriver"));
            if(parsed.Blocks.Count==0)throw new InvalidDataException("MAP에 유효한 블록이 없습니다.");
            var catalog=new TagCatalog(parsed.Blocks,io is null?Array.Empty<IoTag>():IoConfigReader.Parse(io,driver),parsed.Warnings);
            var rows=new List<NativeCatalogRow>();
            foreach(var block in catalog.Blocks)
            {
                string aliases=string.Join(", ",catalog.IoTagsOf(block).Select(tag=>tag.IoName));
                foreach(var item in block.Items)
                {
                    long firstBit=(long)item.Offset*16+Math.Max(item.BitOffset,0);
                    long offset=item.IsWordBit?firstBit/16:item.Offset;
                    long number=(long)block.HeadDevice+offset;
                    long end=item.IsWordBit?(firstBit+item.Points+15)/16:(long)item.Offset+item.Points;
                    bool inRange=number>=0&&number<=0xFFFFFF&&end<=block.Points&&
                        (long)block.HeadDevice+end-1<=0xFFFFFF&&(!item.IsWordBit||firstBit<=int.MaxValue);
                    string address=inRange?block.ItemAddress(item):"주소/범위 초과";
                    bool bit=inRange&&block.IsBitDevice&&!item.IsWordBit&&item.Representation==ItemRepresentation.BIT&&
                        item.Points==1&&item.Multiplier==1&&Bit.IsMatch(address);
                    string? typed=null;
                    string? reason=null;
                    if(!bit)
                    {
                        if(!inRange)reason="주소 / 블록 범위 확인 필요";
                        else if((block.IsBitDevice||item.IsWordBit)&&(item.Representation!=ItemRepresentation.BIT||item.Multiplier!=1))
                            reason="BIT representation and multiplier 1 required for a native bit field.";
                        else
                        {
                            var field=new PlcItemDefinition(address,item.Representation.ToString(),item.Points,item.Multiplier);
                            if(field.ValidationError is string error)reason=error;
                            else
                            {
                                var definition=new JsonObject{["address"]=address,["representation"]=item.Representation.ToString(),["points"]=item.Points};
                                if(item.Multiplier!=1)definition["multiplier"]=item.Multiplier;
                                typed=definition.ToJsonString();
                            }
                        }
                    }
                    rows.Add(new(block.Name+"."+item.Name,address,item.RepresentationText,
                        "Offset "+item.OffsetText+" / Points "+item.PointsText+" / Multiplier "+item.Multiplier.ToString("G",CultureInfo.InvariantCulture)+(aliases.Length>0?" / IO: "+aliases:""),bit||typed is not null,ReferenceReason:reason,PlcItemJson:typed,MapBlock:block.Name,MapItem:item.Name));
                    if(rows.Count>50000)throw new InvalidDataException("MAP 항목 50,000개 제한을 초과했습니다.");
                }
            }
            var duplicate=rows.Where(r=>r.CanImport).GroupBy(r=>r.Address,StringComparer.Ordinal).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
            // Keep ambiguous aliases visible, never select both implicitly.
            return new(rows.Select(r=>r.CanImport&&duplicate.Contains(r.Address)?r with{CanImport=false,DuplicateAddress=true,ReferenceReason="중복 주소",Detail=r.Detail+" / 중복 주소"}:r).ToArray(),catalog.Warnings);
        }
        internal static NativeCatalog Secs(string smd)
        {
            var document=Xml(smd,"SECSMessage");
            var file=SmdFile.Parse(document.ToString(SaveOptions.DisableFormatting));
            if(file.Messages.Count==0)throw new InvalidDataException("SMD 메시지 정의가 없습니다.");
            if(file.Messages.Count>50000)throw new InvalidDataException("SMD 메시지 50,000개 제한을 초과했습니다.");
            var duplicate=file.Messages.GroupBy(m=>m.SxFy,StringComparer.Ordinal).Where(g=>g.Count()>1).Select(g=>g.Key).ToHashSet(StringComparer.Ordinal);
            var rows=new List<NativeCatalogRow>();
            foreach(var m in file.Messages)
            {
                JsonNode? shape=null;var names=new HashSet<string>(StringComparer.Ordinal);
                bool ok=!duplicate.Contains(m.SxFy)&&m.Stream>=1&&m.Stream<=127&&m.Direction is "H->E" or "H<-E" or "H<->E";
                if(m.Body is not null&&!Shape(m.Body,names,0,out shape))ok=false;
                var definition=new JsonObject{["kind"]="secs",["title"]=m.Name+" ["+m.Direction+(m.Wait?" W":"")+"]"};
                if(shape is not null)definition["body"]=shape;
                string detail=m.Body is null?"No body":Describe(m.Body,0);
                if(duplicate.Contains(m.SxFy))detail+=" / 중복 SxFy";
                rows.Add(new(m.Name,m.SxFy,m.Direction+(m.Wait?" / W":""),detail,ok,ok?definition.ToJsonString():null));
            }
            return new(rows,Array.Empty<string>());
        }
        private static string Describe(SmdItem item,int depth)
        {
            if(depth>12)return "...";
            if(item.IsList)return "L "+(item.Count?.ToString()??"?")+(item.Fixed?"":" (가변)")+" ["+string.Join(", ",item.Children.Take(128).Select(child=>Describe(child,depth+1)))+"]";
            return item.Name+":"+item.Format+"["+item.Count+"]";
        }
        private static bool Shape(SmdItem item,HashSet<string> names,int depth,out JsonNode? shape)
        {
            shape=null;
            if(depth>12||names.Count>=128||item.Count is not int count||count<0)return false;
            if(item.IsList)
            {
                if(!item.Fixed||item.Repeats||count!=item.Children.Count||count>128)return false;
                var array=new JsonArray();
                foreach(var child in item.Children){if(!Shape(child,names,depth+1,out var node))return false;array.Add(node);}
                shape=array;return true;
            }
            if(string.IsNullOrWhiteSpace(item.Name)||item.Name.Contains(':')||item.Name.Any(char.IsControl)||!names.Add(item.Name))return false;
            if(item.Format=="A"){if(item.Fixed||count>4096)return false;}
            else if(!item.Fixed||count!=1||item.Format is not ("B" or "BOOLEAN" or "U1" or "U2" or "U4" or "U8" or "I1" or "I2" or "I4" or "I8" or "F4" or "F8"))return false;
            shape=JsonValue.Create(item.Name+":"+item.Format);return true;
        }
    }

    internal sealed record NativeSettingsSelection(string LinkId,bool Plc,bool ReplaceNative,string Host,string Port,NativeConfigInspection? Settings,IReadOnlyList<NativeCatalogRow> Rows);
    internal static class NativeSettingsDraft
    {
        internal static ProfileDraft Build(Profile profile,TestMode mode,NativeSettingsSelection chosen)
        {
            if(profile.FlowLocalOnly)throw new InvalidDataException("분기/반복 또는 재생용 프로필은 원본 일반 프로필에서 먼저 설정하세요.");
            if(profile.NativeMapBindings is not null)throw new InvalidDataException("MAP 단일 참조 프로필에는 기존 MAP/SMD 복사 미리보기를 사용할 수 없습니다. PLC는 MAP 단일 참조 미리보기에서 원본과 리비전을 먼저 확인하세요. 기존 참조를 복사형으로 바꾸지 않습니다.");
            var setup=LinkSetup.For(profile,mode).SingleOrDefault(s=>s.Link.Id==chosen.LinkId&&s.Link.Kind==(chosen.Plc?"mc3e":"hsms")&&s.Role!=LinkRole.None);
            if(setup is null)throw new InvalidDataException("현재 시험 방식에서 사용할 연결을 선택하세요.");
            if(chosen.Rows.Count>5000||chosen.Rows.Any(r=>!r.CanImport))throw new InvalidDataException("지원하는 항목만 5,000개까지 선택하세요.");
            if(chosen.Plc&&!setup.Link.Signals&&chosen.Rows.Count>0)throw new InvalidDataException("프로필에서 PLC 신호 연결을 먼저 지정하세요.");
            if(chosen.Settings is { } settings)
            {
                if(settings.Diagnostics.Any(d=>d.Severity!=NativeConfigSeverity.Warning))throw new InvalidDataException("YAML 설정에 오류가 있습니다.");
                LinkRole nativeRole=chosen.Plc?settings.Plc?.Role??LinkRole.None:settings.Hsms?.Role??LinkRole.None;
                LinkRole expected=chosen.ReplaceNative?nativeRole:nativeRole==LinkRole.Listen?LinkRole.Dial:nativeRole==LinkRole.Dial?LinkRole.Listen:LinkRole.None;
                if(setup.Role!=expected)throw new InvalidDataException("현재 프로필의 접속 방향과 원본 대비 역할이 다릅니다. 대체/접속 또는 시험 방식을 변경하세요.");
                if(chosen.Host=="0.0.0.0"&&setup.Role==LinkRole.Dial)throw new InvalidDataException("접속 대상에는 실제 IP 또는 127.0.0.1을 지정하세요.");
            }
            if(chosen.Settings is null&&chosen.Rows.Count==0)throw new InvalidDataException("설정 또는 정의 항목을 선택하세요.");
            var draft=ProfileDraft.Read(profile.Written)??throw new InvalidDataException("원본 프로필을 읽을 수 없습니다.");
            draft.Change(()=>
            {
                draft.Root["id"]="native-"+Guid.NewGuid().ToString("N");
                draft.Root["name"]=profile.Name.EndsWith(" (MAP/SMD)",StringComparison.Ordinal)?profile.Name:profile.Name+" (MAP/SMD)";
                var link=draft.Root["links"]!.AsArray().Single(n=>(string?)n!["id"]==chosen.LinkId)!;
                if(chosen.Settings is not null)
                {
                    SetMode(link,"address",profile,mode,JsonValue.Create(chosen.Host+":"+chosen.Port)!);
                    if(!chosen.Plc)
                    {
                        var hsms=chosen.Settings.Hsms??throw new InvalidDataException("SECS 설정 없음");
                        var values=setup.Options.ToDictionary(o=>o.Name,o=>o,StringComparer.Ordinal);
                        foreach(var option in hsms.Options)values[option.Name]=option;
                        string identity=chosen.ReplaceNative?hsms.EquipmentRole:hsms.EquipmentRole=="host"?"equipment":"host";
                        values[LinkOptionNames.SecsRole]=new(LinkOptionNames.SecsRole,identity,null);
                        var options=new JsonArray(values.Values.Select(o=>(JsonNode?) (o.Unit is null?new JsonArray(o.Name,o.Value):new JsonArray(o.Name,o.Value,o.Unit))).ToArray());
                        SetMode(link,"options",profile,mode,options);
                    }
                }
                if(chosen.Plc)
                {
                    var signals=draft.Root["signals"] as JsonObject??new JsonObject();if(draft.Root["signals"] is null)draft.Root["signals"]=signals;
                    var plcItems=draft.Root["plcItems"] as JsonObject??new JsonObject();
                    foreach(var row in chosen.Rows)
                    {
                        if(row.PlcItemJson is string definitionJson)
                        {
                            if(signals.ContainsKey(row.Name))throw new InvalidDataException("기존 비트 신호 이름 충돌: "+row.Name);
                            var definition=JsonNode.Parse(definitionJson) as JsonObject??throw new InvalidDataException("PLC 항목 정의 오류: "+row.Name);
                            if((string?)definition["address"]!=row.Address)throw new InvalidDataException("PLC 항목 주소 불일치: "+row.Name);
                            if(plcItems[row.Name] is JsonNode existingItem)
                            {
                                if(!JsonNode.DeepEquals(existingItem,definition))throw new InvalidDataException("기존 PLC 데이터 정의 충돌: "+row.Name);
                                continue;
                            }
                            if((bool?)definition["readOnly"]!=true&&plcItems.Any(pair=>(string?)pair.Value?["address"]==row.Address&&(bool?)pair.Value?["readOnly"]!=true))
                                throw new InvalidDataException("다른 PLC 데이터 항목과 주소 중복: "+row.Address);
                            plcItems[row.Name]=definition;
                        }
                        else
                        {
                            if(plcItems.ContainsKey(row.Name))throw new InvalidDataException("기존 PLC 데이터 이름 충돌: "+row.Name);
                            if(signals[row.Name] is JsonNode existing)
                            {if(existing.GetValue<string>()!=row.Address)throw new InvalidDataException("기존 태그 주소 충돌: "+row.Name);continue;}
                            if(signals.Any(pair=>pair.Value?.GetValue<string>()==row.Address))throw new InvalidDataException("다른 신호와 주소가 중복됩니다: "+row.Address);
                            signals[row.Name]=row.Address;
                        }
                    }
                    if(plcItems.Count>0&&draft.Root["plcItems"] is null)draft.Root["plcItems"]=plcItems;
                }
                else
                {
                    var messages=draft.Root["messages"] as JsonObject??new JsonObject();if(draft.Root["messages"] is null)draft.Root["messages"]=messages;
                    foreach(var row in chosen.Rows)
                    {
                        var definition=JsonNode.Parse(row.DefinitionJson??throw new InvalidDataException("SMD 정의 없음"))!;
                        if(messages[row.Address] is JsonNode existing)
                        {
                            if((string?)existing["kind"]!="secs"||existing["body"]?.ToJsonString()!=definition["body"]?.ToJsonString())throw new InvalidDataException("기존 메시지 구조와 충돌: "+row.Address);
                            continue;
                        }
                        messages[row.Address]=definition;
                    }
                }
            });
            var result=ProfileFile.Read(draft.Written);
            if(result.Profile is not { } verified)throw new InvalidDataException(string.Join("\n",result.Problems));
            foreach(var candidateMode in verified.Modes)
            {
                var all=LinkSetup.For(verified,candidateMode);
                var failures=all.SelectMany(l=>l.Problems(all).Select(p=>l.Link.Name+": "+p.Text)).ToArray();
                if(failures.Length>0)throw new InvalidDataException(string.Join("\n",failures));
            }
            return draft;
        }
        private static void SetMode(JsonNode link,string field,Profile profile,TestMode mode,JsonNode value)
        {
            if(profile.Modes.Count==1){link[field]=value;return;}
            var current=link[field];
            JsonObject each;
            if(current is JsonObject objectValue)each=(JsonObject)objectValue.DeepClone();
            else
            {
                each=new JsonObject();
                if(current is not null)foreach(var other in profile.Modes)each[other.Id]=current.DeepClone();
            }
            each[mode.Id]=value;link[field]=each;
        }
    }
}
