using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using NexaEmulator.Tags;

namespace NexaTestBench.Core
{
    public sealed record SignalSpecificationIssue(string Field,string Code,int[] Indices);
    public sealed record SignalSpecificationResult(string Schema,JsonArray Rows,IReadOnlyList<SignalSpecificationIssue> Issues,
        string? Workflow,string? Draft,string? Expectation,string? Settings,object? Diagnostics)
    {
        public bool WorkflowValid=>Draft is not null;
        public bool RequiresReview=>true;
        public bool Saved=>false;
        public bool Executed=>false;
    }
    public sealed record SignalSpecificationReference(int Row,string Source,string Location,string Signal,string Address,
        string Scenario,int Step,string WorkflowTarget,int ExpectationLine,int ClientLine,string Assignment);
    public sealed record SignalSpecificationReview(string Schema,string Revision,string MapRevision,JsonArray Rows,JsonArray CanonicalRows,
        int[] SelectedRows,int[] ExcludedRows,IReadOnlyList<SignalSpecificationIssue> Issues,string? Workflow,string? Draft,
        string? Expectation,string? Settings,object? Diagnostics,IReadOnlyList<SignalSpecificationReference> References)
    {
        public string? DraftRevision { get; init; }
        public bool WorkflowValid=>Draft is not null;
        public bool RequiresReview=>true;
        public bool Saved=>false;
        public bool Executed=>false;
    }
    public static partial class SignalSpecification
    {
        public const string ReviewSchema="nexa-signal-review/1";
        private static JsonObject ParseDocument(string json)
        {
            if(json.Length>262144)throw new ArgumentException("Signal evidence exceeds limit.");
            using var strict=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8,AllowDuplicateProperties=false});
            return JsonNode.Parse(json)?.AsObject()??throw new ArgumentException("Signal evidence must be an object.");
        }
        private static string Digest(string text)=>Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
        public static SignalSpecificationReview Review(string json,NativeImportArtifact map,string mapPath,string mapRawRevision,
            JsonArray? requestedRows,string? expectedRevision,CancellationToken token,Action<string,CancellationToken> validate)
        {
            token.ThrowIfCancellationRequested();
            var doc=ParseDocument(json);
            if((string?)doc["schema"]!=Schema||doc.Count!=2||doc["rows"] is not JsonArray rows||rows.Count is <1 or >128)
                throw new ArgumentException("Expected nexa-signals/1 with 1-128 rows.");
            // Bind selection to original evidence bytes, explicitly named MAP identity and actual raw MAP hash.
            string revision=Digest(JsonSerializer.Serialize(new[]{ReviewSchema,json,mapPath,mapRawRevision,Digest(map.Content)}));
            if(expectedRevision!=null&&!string.Equals(expectedRevision,revision,StringComparison.Ordinal))throw new InvalidOperationException("Evidence or MAP changed; preview again.");
            if(requestedRows!=null&&expectedRevision==null)throw new ArgumentException("Selection requires current evidence revision.");
            var selected=requestedRows==null?Enumerable.Range(0,rows.Count).ToArray():requestedRows.Select(n=>
                n is JsonValue v&&v.TryGetValue<int>(out int i)&&i>=0&&i<rows.Count?i:throw new ArgumentException("Invalid evidence row index.")).ToArray();
            if(selected.Length==0||selected.Length>rows.Count||selected.Distinct().Count()!=selected.Length)throw new ArgumentException("Select distinct original evidence rows.");
            Array.Sort(selected);
            var chosen=new HashSet<int>(selected);
            var omitted=Enumerable.Range(0,rows.Count).Where(i=>!chosen.Contains(i)).ToArray();
            var allCanonical=new JsonArray();
            var used=new JsonArray();
            var issues=new List<SignalSpecificationIssue>();
            var physical=new Dictionary<string,(int Index,string Signal)>(StringComparer.OrdinalIgnoreCase);
            for(int i=0;i<rows.Count;i++)
            {
                token.ThrowIfCancellationRequested();
                if(rows[i] is not JsonObject original||original.Any(pair=>!Keys.Contains(pair.Key)))throw new ArgumentException("Invalid or unknown signal column.");
                var row=(JsonObject)original.DeepClone();
                foreach(string key in Keys)
                    if(row[key]!=null&&(row[key] is not JsonValue item||!item.TryGetValue<string>(out string? value)||value.Length>(key=="raw"?512:128)||value.Any(char.IsControl)))
                        throw new ArgumentException("Signal evidence fields must be bounded text.");
                string Value(string key)=>(string?)row[key]??"";
                foreach(string key in new[]{"protocol","role","relation"})if(row[key]!=null)row[key]=Value(key).ToLowerInvariant();
                if(row["type"]!=null)row["type"]=Value("type").ToUpperInvariant();
                string address=Value("address");
                if(DeviceAddress.TryParse(address,out var device,out var number)&&address.Trim()==address)
                {
                    string canonical=DeviceAddress.Format(device,number);
                    if(number>0xffffff){if(chosen.Contains(i))issues.Add(new("address","range",new[]{i}));}
                    else if(NativeMapBindingResolver.LegacyBit.IsMatch(canonical))
                    {
                        row["address"]=canonical;
                        if(chosen.Contains(i))
                        {
                            string key=Value("device")+"/"+canonical;
                            if(physical.TryGetValue(key,out var previous)&&!string.Equals(previous.Signal,Value("signal"),StringComparison.OrdinalIgnoreCase))
                                issues.Add(new("address","overlap",new[]{previous.Index,i}));
                            else if(!physical.ContainsKey(key))physical.Add(key,(i,Value("signal")));
                        }
                    }
                    else if(chosen.Contains(i))issues.Add(new("address","unsupported",new[]{i}));
                }
                else if(chosen.Contains(i))issues.Add(new("address","required-or-invalid",new[]{i}));
                allCanonical.Add(row);
                if(chosen.Contains(i))used.Add(row.DeepClone());
            }
            var canonicalDocument=new JsonObject{["schema"]=Schema,["rows"]=used};
            var result=PreviewLegacy(canonicalDocument.ToJsonString(),()=>map,token,validate);
            foreach(var issue in result.Issues)
            {
                int[] indices=issue.Indices.Select(i=>selected[i]).ToArray();
                if(issue.Code=="overlap"&&issues.Any(x=>x.Code=="overlap"&&indices.All(i=>x.Indices.Contains(i))))continue;
                if(!issues.Any(x=>x.Code==issue.Code&&x.Field==issue.Field&&x.Indices.SequenceEqual(indices)))issues.Add(issue with{Indices=indices});
            }
            // Native importer diagnostics carry target source location. Map recognized failures
            // back to the exact evidence row, without treating missing locations as proof.
            if(result.Diagnostics is IReadOnlyList<NativeImportDiagnostic> native)
                foreach(var diagnostic in native.Where(d=>d.Severity==NativeImportSeverity.Error))
                {
                    string? relation=diagnostic.Location.StartsWith("metadata.extensions.nexa.plcemu.trigger",StringComparison.Ordinal)?"trigger":
                        diagnostic.Location.StartsWith("graph.nodes",StringComparison.Ordinal)?"reply":null;
                    if(relation==null)continue;
                    string? code=diagnostic.Code switch{"PLC.MAP_RANGE"=>"range","PLC.MAP_REF"=>"missing-reference","PLC.MAP_ALIAS"=>"overlap","PLC.MAP_BIT_UNSUPPORTED"=>"unsupported","PLC.MAP_TYPED_UNSUPPORTED"=>"unsupported",_=>null};
                    if(code!=null)issues.Add(new("address",code,selected.Where(i=>(string?)allCanonical[i]?["relation"]==relation).ToArray()));
                }
            bool valid=result.WorkflowValid&&issues.Count==0;
            var links=valid?Trace(allCanonical,selected,result.Draft!,result.Workflow!,result.Expectation!):Array.Empty<SignalSpecificationReference>();
            return new SignalSpecificationReview(ReviewSchema,revision,mapRawRevision,rows,allCanonical,selected,omitted,issues,
                valid?result.Workflow:null,valid?result.Draft:null,valid?result.Expectation:null,valid?result.Settings:null,result.Diagnostics,links)
                { DraftRevision=valid?Digest(JsonSerializer.Serialize(new{revision,selected,result.Workflow,result.Draft,result.Expectation,result.Settings,links})):null };
        }
        private static SignalSpecificationReference[] Trace(JsonArray evidence,int[] indices,string scenarioJson,string workflowJson,string expectation)
        {
            var scenario=JsonNode.Parse(scenarioJson)!;
            var workflow=JsonNode.Parse(workflowJson)!;
            var lines=expectation.Replace("\r","").Split('\n');
            var plan=scenario["scenarios"]!.AsArray().Single()!;
            var steps=plan["steps"]!.AsArray();
            var trigger=workflow["metadata"]?["extensions"]?["nexa.plcemu"]?["trigger"];
            var reply=workflow["graph"]!["nodes"]!.AsArray().Single()!;
            InvalidOperationException Invalid()=>new("Signal evidence and generated targets differ.");
            return indices.Select(index=>{
                var row=evidence[index]!;
                string Field(string key)=>(string?)row[key]??throw Invalid();
                string signal=Field("signal"),address=Field("address"),value=Field("value"),assignment=signal+" = "+value;
                bool input=Field("relation") switch{"trigger"=>true,"reply"=>false,_=>throw Invalid()};
                if(value is not("0" or "1")||(string?)scenario["signals"]?[signal]!=address)throw Invalid();
                var matches=steps.Select((s,i)=>(s,i)).Where(x=>(string?)x.s?["sig"]==signal).ToArray();
                if(matches.Length!=1||(bool?)matches[0].s?["on"]!=(value=="1")||(string?)matches[0].s?["expect"]!=assignment)throw Invalid();
                if(input)
                {
                    if((string?)trigger?["tag"]+"."+(string?)trigger?["item"]!=signal||(string?)trigger?["value"]!=value||
                        (string?)trigger?["op"]!="eq"||(string?)trigger?["on"]!="write"||(string?)trigger?["source"]!="client")throw Invalid();
                }
                else if((string?)reply["typeId"]!="plc.write"||(string?)reply["id"]!="reply"||(string?)reply["properties"]?["writes"]!=assignment)throw Invalid();
                int Find(string key)
                {
                    string target=key+": '"+assignment+"'";
                    var found=lines.Select((line,i)=>(line,i)).Where(x=>x.line.Trim()==target).ToArray();
                    return found.Length==1?found[0].i+1:throw Invalid();
                }
                return new SignalSpecificationReference(index,Field("source"),Field("location"),signal,address,(string)plan["id"]!,matches[0].i+1,
                    input?"metadata.extensions.nexa.plcemu.trigger":"node:reply",Find(input?"when":"then"),Find(input?"- write":"- wait"),assignment);
            }).ToArray();
        }
    }
}
