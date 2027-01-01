using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NexaTestBench.Core;

namespace NexaTestBench.ConsoleHost {

// One device handshake per draft. Source strings are evidence, never local paths or commands.
internal static class Specification
{
    private static readonly string[] Keys = {"device","signal","address","width","type","unit","protocol","role","port","relation","value","source","location","raw"};
    public const string Schema = "nexa-signals/1";
    internal static object Preview(McpWorkspace workspace, JsonObject args, CancellationToken token, Action<string,CancellationToken> validate)
    {
        var document = JsonNode.Parse(args["json"]!.GetValue<string>())!.AsObject();
        if ((string?)document["schema"] != Schema || document["rows"] is not JsonArray rows || rows.Count is < 1 or > 128 ||
            document.Count != 2) throw new ArgumentException("Expected nexa-signals/1 with 1–128 rows.");
        var issues = new List<object>();
        var unique = new Dictionary<string,JsonObject>(StringComparer.OrdinalIgnoreCase);
        var ports = new Dictionary<int,string>();
        var addresses = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        string? device = null;
        string? port = null;
        JsonObject? trigger = null, reply = null;
        void Error(string field,string code,params int[] indices) => issues.Add(new {field,code,indices});
        object Result(string? workflow = null,string? draft = null,string? expectation = null,object? diagnostics = null,string? settings = null) =>
            new { schema=Schema, rows, issues, workflow, draft, expectation, settings, diagnostics, workflowValid = draft != null,
                requiresReview = true, saved = false, executed = false };
        for (int i=0;i<rows.Count;i++)
        {
            token.ThrowIfCancellationRequested();
            var row = rows[i]!.AsObject();
            if (row.Any(pair => !Keys.Contains(pair.Key))) throw new ArgumentException("Unknown signal column.");
            string Value(string key) => (string?)row[key] ?? "";
            foreach (var key in Keys)
                if (Value(key).Length > (key == "raw" ? 512 : 128) || string.IsNullOrWhiteSpace(Value(key)) || Value(key).Trim()!=Value(key))
                    Error(key,"required-or-invalid",i);
            var owner = Value("device");
            string signal = Value("signal");
            if (!Regex.IsMatch(owner,@"\A[A-Za-z0-9_-]{1,48}\z")) Error("device","invalid-id",i);
            if (!Regex.IsMatch(signal,@"\A[A-Za-z_][A-Za-z0-9_]*\.[A-Za-z_][A-Za-z0-9_]*\z")) Error("signal","expected-block-item",i);
            if (Value("type")!="BIT") Error("type","unsupported",i);
            if (Value("width")!="1") Error("width","single-bit-only",i);
            if (Value("protocol")!="mc3e") Error("protocol","unsupported",i);
            if (Value("role")!="listen") Error("role","unsupported",i);
            if (!int.TryParse(Value("port"),out int p) || p is <1 or >65535 || p.ToString()!=Value("port")) Error("port","range",i);
            else if (ports.TryGetValue(p,out var other) && other!=owner) Error("port","duplicate-listener",i);
            else ports[p]=owner;
            if ((device ??= owner)!=owner) Error("device","one-device-per-draft",i);
            if ((port ??= Value("port"))!=Value("port")) Error("port","conflict",0,i);
            if (Value("value") is not ("0" or "1")) Error("value","expected-bit",i);
            if (unique.TryGetValue(owner+"/"+signal,out var previous))
            {
                foreach (var key in Keys.Take(11))
                    if ((string?)previous[key] != Value(key)) Error(key,"conflict",rows.IndexOf(previous),i);
                continue;
            }
            unique.Add(owner+"/"+signal,row);
            if (addresses.ContainsKey(owner+"/"+Value("address"))) Error("address","overlap",i); else addresses.Add(owner+"/"+Value("address"),signal);
            switch (Value("relation"))
            {
                case "trigger" when trigger == null:
                    trigger = row;
                    if (Value("value")!="1") Error("value","requires-rising-edge",i);
                    break;
                case "reply" when reply == null: reply = row; break;
                default: Error("relation","expected-one-trigger-and-reply",i); break;
            }
        }
        if (trigger == null || reply == null) Error("relation","incomplete-pair");
        if (issues.Count > 0) return Result();
        string input = (string)trigger!["signal"]!, output = (string)reply!["signal"]!;
        var parts = input.Split('.');
        string assignment = output+" = "+(string)reply["value"]!;
        string id = "spec-"+device;
        var edge = new {on="write",source="client",tag=parts[0],item=parts[1],op="eq",value="1"};
        var workflow = JsonSerializer.Serialize(new {
            version="2.0", metadata=new {id,name=id,extensions=new Dictionary<string,object>{{"nexa.plcemu",new {trigger=edge}}}},
            graph=new {nodes=new[]{new { id="reply",typeId="plc.write",joinPolicy="all",properties=new {writes=assignment},
                ports=new[]{new {id="in",direction="input"},new {id="out",direction="output"}} }},edges=Array.Empty<object>()}
        });
        var request = new NativeWorkflowImportRequest {
            ProfileId=id, ProfileName=id, PlcAddress="127.0.0.1:"+port,
            PlcWorkflow=new(id+".workflow",workflow), PlcMap=workspace.ReadNativeArtifact(args["map"]!.GetValue<string>(),".xml")
        };
        var result = NativeWorkflowImporter.Import(request);
        if (!result.IsSuccess) { Error("map","native-validation"); return Result(diagnostics:result.Diagnostics); }
        var profile = ProfileFile.Read(result.DraftJson!).Profile!;
        foreach (var row in unique.Values)
        {
            string signal = (string)row["signal"]!;
            if (!profile.Signals.TryGetValue(signal,out var mapped) || mapped!=(string?)row["address"])
                Error("address","map-mismatch",rows.IndexOf(row));
        }
        if (issues.Count > 0) return Result();
        validate(result.DraftJson!,token);
        var expectation = $"device: '{device}'\nexpectations:\n  - name: '{id}'\n    when: '{input} = 1'\n    then: '{assignment}'\nclient:\n  - write: '{input} = 1'\n  - wait: '{assignment}'\n";
        var settings = $"devices:\n  - name: '{device}'\n    listenAddress: 127.0.0.1\n    port: {port}\n    mapFile: map.xml\n    workflowFolder: workflows\n";
        return Result(workflow,result.DraftJson,expectation,result.Diagnostics,settings);
    }
}
}
