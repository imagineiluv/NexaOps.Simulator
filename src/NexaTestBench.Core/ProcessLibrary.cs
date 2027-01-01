using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace NexaTestBench.Core
{
    // The export contains only catalog references. Bindings belong to the local project.
    public static class ProcessLibrary
    {
        public const string Version="1.0.0";
        public const string Runner="testbench.label.tcp";
        public sealed record Instance(string Id,string Template,string Name,string ProfileJson);
        public static bool Matches(string id, LabelTemplate template)
        {
            string key = "label-" + template.ToString().ToLowerInvariant();
            string prefix = key + "-v1-";
            return id == key || (id.Length == prefix.Length + 32 &&
                id.StartsWith(prefix, StringComparison.Ordinal) &&
                Guid.TryParseExact(id.Substring(prefix.Length), "N", out _));
        }

        public static object Catalog() => Enum.GetValues(typeof(LabelTemplate)).Cast<LabelTemplate>()
            .Select(t=>new {
                id=t.ToString().ToLowerInvariant(), version=Version, runner=Runner, title=LabelProject.Title(t),
                parameters=new { name="string",tag="signal",address="M-bit",readerPort=t==LabelTemplate.Printer?null:"integer",printerPort=t==LabelTemplate.Cognex?null:"integer" },
                dependencies=new[]{"tag"}, example=new { scenario="label-test", code="ABC123", steps=t==LabelTemplate.Combined?5:t==LabelTemplate.Cognex?3:2 }
            }).ToArray();

        public static object Package(IEnumerable<Instance> instances) => new {
            schema="nexa-process-library/1", runner=Runner,
            templates=instances.Select(i=>new { template=i.Template,version=Version }).ToArray()
        };

        public static IReadOnlyList<LabelTemplate> ReadPackage(string json)
        {
            if (json.Length > 65536) throw new ArgumentException("패키지가 너무 큽니다.");
            using var document = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = 6 });
            var root = document.RootElement;
            void CheckKeys(JsonElement item, params string[] expected)
            {
                var keys = new HashSet<string>(expected, StringComparer.Ordinal);
                if (item.ValueKind != JsonValueKind.Object || item.EnumerateObject().Any(p => !keys.Remove(p.Name)) || keys.Count != 0)
                    throw new ArgumentException("패키지에 누락되거나 허용되지 않은 항목이 있습니다.");
            }
            CheckKeys(root, "schema", "runner", "templates");
            if (!root.GetProperty("schema").ValueEquals("nexa-process-library/1") || !root.GetProperty("runner").ValueEquals(Runner))
                throw new ArgumentException("지원하지 않는 패키지 형식 또는 실행기입니다.");
            var rows = root.GetProperty("templates");
            if (rows.ValueKind != JsonValueKind.Array || rows.GetArrayLength() is < 1 or > 16)
                throw new ArgumentException("템플릿은 1~16개까지 불러올 수 있습니다.");
            var result = new List<LabelTemplate>();
            foreach (var row in rows.EnumerateArray())
            {
                CheckKeys(row, "template", "version");
                if (!row.GetProperty("version").ValueEquals(Version))
                    throw new ArgumentException($"요청 버전 {row.GetProperty("version")} · 설치 버전 {Version}. 자동 변경하지 않습니다.");
                result.Add(Resolve(row.GetProperty("template").GetString()));
            }
            return result;
        }

        static LabelTemplate Resolve(string? template) => template switch
        {
            "cognex" => LabelTemplate.Cognex,
            "printer" => LabelTemplate.Printer,
            "combined" => LabelTemplate.Combined,
            _ => throw new ArgumentException("Unknown process template.")
        };
        public static IReadOnlyList<Instance> Prepare(string request)
        {
            if(request.Length>65536)throw new ArgumentException("Template request too large.");
            if(JsonNode.Parse(request) is not JsonArray rows || rows.Count is <1 or >16)
                throw new ArgumentException("Expected 1–16 template instances.");
            var ports=new HashSet<int>();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var tags=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var addresses=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var output=new List<Instance>();
            foreach(var row in rows)
            {
                if(row is not JsonObject fields)throw new ArgumentException("Invalid template row.");
                string Required(string key) => fields[key] is JsonValue v && v.TryGetValue<string>(out var text) &&
                    !string.IsNullOrWhiteSpace(text) ? text.Trim() : throw new ArgumentException("Missing binding: "+key);
                var template=Required("template");
                var type=Resolve(template);
                if(Required("version")!=Version || Required("runner")!=Runner)throw new ArgumentException("Incompatible template version or runner.");
                foreach(var key in fields.Select(f=>f.Key))
                    if(key is not ("template" or "version" or "runner" or "name" or "tag" or "address") &&
                       !(key=="readerPort" && type!=LabelTemplate.Printer) && !(key=="printerPort" && type!=LabelTemplate.Cognex))
                        throw new ArgumentException("Unsupported template parameter: "+key);
                string name=Required("name"), tag=Required("tag"), address=Required("address");
                if(name.Length>60 || name.Any(char.IsControl) || !names.Add(name))throw new ArgumentException("Invalid or duplicate instance name.");
                if(!Regex.IsMatch(tag,@"\A[A-Za-z_][A-Za-z0-9_]{0,47}\z") || !tags.Add(tag))throw new ArgumentException("Invalid or duplicate tag.");
                if(!Regex.IsMatch(address,@"\AM(0|[1-9][0-9]{0,4})\z") || int.Parse(address.Substring(1)) > 65535 || !addresses.Add(address))throw new ArgumentException("Invalid or duplicate M-bit address.");
                var doc=JsonNode.Parse(LabelProject.Sample(type))!.AsObject();
                string id="label-"+template+"-v1-"+Guid.NewGuid().ToString("N");
                doc["id"]=id;
                doc["name"]=name;
                doc["signals"]=new JsonObject { [tag]=address };
                foreach(var link in doc["links"]!.AsArray())
                {
                    string key=(string?)link!["id"]=="dmcc"?"readerPort":"printerPort";
                    if(fields[key] is not JsonValue value || !value.TryGetValue<int>(out int port) || port is <1 or >65535 || !ports.Add(port))
                        throw new ArgumentException("Missing, invalid or duplicate port: "+key);
                    link["address"]="127.0.0.1:"+port.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
                var scenario=doc["scenarios"]![0]!;
                scenario["name"]=name;
                scenario["goal"]="모의 시험 • "+tag+" ("+address+") • "+template+" "+Version;
                string json=doc.ToJsonString();
                var profile=ProfileFile.Read(json).Profile ?? throw new ArgumentException("Invalid template profile.");
                if(profile.Scenarios.Single().Steps.Count!=(type==LabelTemplate.Combined?5:type==LabelTemplate.Cognex?3:2))
                    throw new ArgumentException("Unexpected template workflow.");
                output.Add(new Instance(id,template,name,json));
            }
            return output;
        }
    }
}
