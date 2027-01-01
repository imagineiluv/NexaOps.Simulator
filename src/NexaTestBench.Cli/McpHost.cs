using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NexaTestBench.Core;
using NexaTestBench.Runs;
using NexaTestBench.Traces;

namespace NexaTestBench.Cli;

/// <summary>Local, newline-framed MCP stdio server. stdout is reserved for JSON-RPC.</summary>
internal static class McpHost
{
    private const int MaxLine = 4 * 1024 * 1024;
    private const int MaxResult = 64 * 1024;
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private const string Version = "2025-06-18";

    public static int Start(string[] args, CancellationToken stop)
    {
        if (args.Length is < 2 or > 3 || args[0] != "--root" || (args.Length == 3 && args[2] != "--allow-local-run"))
            throw new ArgumentException("Usage: NexaTestBench.Cli mcp --root <absolute local project root> [--allow-local-run]");
        var utf8 = new UTF8Encoding(false, true);
        using var input = new StreamReader(Console.OpenStandardInput(), utf8);
        using var output = new StreamWriter(Console.OpenStandardOutput(), utf8) { NewLine = "\n", AutoFlush = true };
        Console.SetOut(Console.Error);
        RunAsync(args[1], args.Length == 3, input, output, stop).GetAwaiter().GetResult();
        return 0;
    }

    internal static async Task RunAsync(string root, bool execution, TextReader input, TextWriter output, CancellationToken stop)
    {
        var workspace = new McpWorkspace(root);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using var tools = new Tools(workspace, execution, lifetime.Token);
        var active = new Dictionary<string, (CancellationTokenSource Stop, Task Task)>();
        var writeLock = new SemaphoreSlim(1);
        bool initialized = false;
        Task Write(object value)
        {
            string line = JsonSerializer.Serialize(value, Json);
            return Send();
            async Task Send()
            {
                await writeLock.WaitAsync().ConfigureAwait(false);
                try { await output.WriteLineAsync(line).ConfigureAwait(false); await output.FlushAsync().ConfigureAwait(false); }
                finally { writeLock.Release(); }
            }
        }
        Task Error(JsonNode? id, int code, string message) => Write(new { jsonrpc = "2.0", id, error = new { code, message } });
        Task Reply(JsonNode? id, object result) => Write(new { jsonrpc = "2.0", id, result });
        try
        {
            while (!lifetime.IsCancellationRequested)
            {
                string? line;
                try { line = await ReadLine(input, lifetime.Token).ConfigureAwait(false); }
                catch (InvalidDataException) { await Error(null, -32700, "Request exceeds maximum size."); break; }
                if (line is null) break;
                JsonObject? req;
                try { using var parsed = JsonDocument.Parse(line, new JsonDocumentOptions { AllowDuplicateProperties = false }); req = JsonNode.Parse(parsed.RootElement.GetRawText()) as JsonObject; }
                catch (JsonException) { await Error(null, -32700, "Invalid JSON."); continue; }
                if (req is null) { await Error(null, -32600, "Invalid request."); continue; }
                JsonNode? id = req["id"];
                string? method = Text(req, "method");
                if (Text(req, "jsonrpc") != "2.0" || method is null
                    || (id is not null && id.GetValueKind() is not (JsonValueKind.Number or JsonValueKind.String)))
                { await Error(null, -32600, "Invalid request."); continue; }
                var p = req["params"] as JsonObject ?? new JsonObject();
                if (method == "notifications/cancelled")
                {
                    string? key = p["requestId"]?.ToJsonString();
                    if (key is not null && active.TryGetValue(key, out var pending)) pending.Stop.Cancel();
                    continue;
                }
                if (id is null) continue; // includes initialized and unknown notifications
                if (method == "initialize")
                {
                    initialized = true;
                    string requested = Text(p, "protocolVersion") ?? Version;
                    await Reply(id, new { protocolVersion = requested is "2024-11-05" or "2025-03-26" ? requested : Version,
                        capabilities = new { tools = new { listChanged = false } }, serverInfo = new { name = "NexaTestBench", version = TesterVersion.Current.ToString() },
                        instructions = "Local scenario testbench (SECS/PLC). Read authoring_catalog for supported scenario guides. Inspect/validate/plan first. Draft creation requires approval. Execution is optional and loopback-only." });
                    continue;
                }
                if (method == "ping") { await Reply(id, new { }); continue; }
                if (!initialized) { await Error(id, -32002, "Initialize first."); continue; }
                if (method == "tools/list") { await Reply(id, new { tools = tools.List() }); continue; }
                if (method != "tools/call") { await Error(id, -32601, "Method not found."); continue; }
                foreach (string finished in active.Where(item => item.Value.Task.IsCompleted).Select(item => item.Key).ToArray())
                { active[finished].Stop.Dispose(); active.Remove(finished); }
                string requestId = id.ToJsonString();
                if (active.Count >= 4 || active.ContainsKey(requestId)) { await Error(id, -32000, "Busy or duplicate request ID."); continue; }
                string? name = Text(p, "name");
                if (name is null || (p["arguments"] is not null && p["arguments"] is not JsonObject))
                { await Error(id, -32602, "Invalid tool arguments."); continue; }
                var args = p["arguments"] as JsonObject ?? new JsonObject();
                var cancellation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                var request = Task.Run(async () =>
                {
                    bool isError = false;
                    string result;
                    try
                    {
                        cancellation.Token.ThrowIfCancellationRequested();
                        Action<NexaTestBench.Links.LabelSuite.LineEvent>? notify=null;
                        if (name=="tb_label_case" && p["_meta"] is JsonObject meta && meta["progressToken"] is JsonValue key &&
                            ((key.TryGetValue<string>(out var token) && token.Length<=256) || key.TryGetValue<long>(out _)))
                        {
                            notify=e=>Write(new { jsonrpc="2.0", method="notifications/progress",
                                @params=new { progressToken=key,progress=e.Sequence,message=JsonSerializer.Serialize(e,Json) }
                            }).GetAwaiter().GetResult();
                        }
                        object value = tools.Call(name, args, cancellation.Token,notify);
                        result = JsonSerializer.Serialize(value, Json);
                        if (result.Length > MaxResult) throw new ArgumentException("Result exceeds 64 KiB. Use a smaller profile or trace.");
                    }
                    catch (OperationCanceledException) { result = "Cancelled."; isError = true; }
                    catch (ArgumentException e) { result = SafeError(e.Message); isError = true; }
                    catch (NexaTestBench.Links.LabelStartException e) { result = e.Message; isError = true; }
                    catch (McpPolicyException e) { result = e.Message; isError = true; }
                    catch (Exception) { result = "Tool failed. Check the allowed path, arguments and file access."; isError = true; }
                    await Reply(id, new { content = new[] { new { type = "text", text = result } }, isError });
                });
                active.Add(requestId, (cancellation, request));
            }
        }
        catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        finally
        {
            lifetime.Cancel();
            try { await Task.WhenAll(active.Values.Select(x => x.Task)).ConfigureAwait(false); }
            finally
            {
                foreach (var item in active.Values) item.Stop.Dispose();
                await tools.StopAsync().ConfigureAwait(false);
                writeLock.Dispose();
            }
        }
    }

    private static async Task<string?> ReadLine(TextReader reader, CancellationToken stop)
    {
        // Character-by-character reading is bounded before allocation beyond the input limit.
        var line = new StringBuilder();
        char[] buffer = new char[1];
        while (await reader.ReadAsync(buffer.AsMemory(), stop).ConfigureAwait(false) != 0)
        {
            if (buffer[0] == '\n') return line.ToString().TrimEnd('\r');
            if (line.Length == MaxLine) throw new InvalidDataException();
            line.Append(buffer[0]);
        }
        return line.Length == 0 ? null : line.ToString();
    }

    private static string? Text(JsonObject obj, string name) => obj[name] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
    private static string SafeError(string message) => message.Length <= 300 ? message : message[..300];

    private sealed class Tools(McpWorkspace workspace, bool execution, CancellationToken lifetime) : IDisposable
    {
        private readonly object gate = new();
        private Run? latest;
        private sealed record GroupBinding(ScenarioGroupSelector Selector, string[] Skipped, string Fingerprint);
        // Do not evict an existing preview and silently weaken group admission.
        private readonly Dictionary<(string Path, string Mode), GroupBinding> groups = [];
        private sealed record DebugEdit(string RequestId, string Target, int Version, decimal Before, int Value);

        private sealed class Run(string id, string folder, CancellationTokenSource stop)
        {
            public string Id { get; } = id;
            public string Folder { get; } = folder;
            public CancellationTokenSource Stop { get; } = stop;
            public Task? Task { get; set; }
            public int? ExitCode { get; set; }
            public bool UserCancelled { get; set; }
            public string? EvidenceFingerprint { get; set; }
            public string? PriorRunId { get; set; }
            public string? PlanFingerprint { get; set; }
            public string? ScenarioId { get; set; }
            public string State { get; set; } = "running";
            public required string Revision { get; init; }
            public int? Current { get; set; }
            public HashSet<int>? Breakpoints { get; init; }
            public Dictionary<int,DebugCondition> Conditions { get; set; } = [];
            public IReadOnlyDictionary<string,decimal>? Watch { get; set; }
            public Dictionary<string,int> Versions { get; } = [];
            public Dictionary<string,string> Writable { get; } = [];
            public Dictionary<string,DebugEdit> Requests { get; } = [];
            public DebugEdit? Pending { get; set; }
            public object? LastEdit { get; set; }
            public bool Edited { get; set; }
            public TaskCompletionSource EditReady { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public HashSet<string> DataPoints { get; set; } = [];
            public Dictionary<string,object> PendingChanges { get; } = [];
            public object[] DataHits { get; set; } = [];
            public Queue<object> Changes { get; } = new();
            private int changeNumber;

            public void Track(int? index,string target,string origin,decimal? before,decimal? after)
            {
                if (Changes.Count == 32) Changes.Dequeue();
                var change = new { sequence = ++changeNumber,index,target,origin,before,after };
                Changes.Enqueue(change);
                if (before != null && after != null && before != after && DataPoints.Contains(target))
                    PendingChanges.TryAdd(target,change);
            }

            public void Observe(IReadOnlyDictionary<string,decimal> values)
            {
                foreach (var pair in values)
                    if (Watch == null || !Watch.TryGetValue(pair.Key,out var old) || old != pair.Value)
                        Versions[pair.Key] = Versions.GetValueOrDefault(pair.Key) + 1;
                foreach (var pair in values)
                    if (pair.Key.StartsWith("tag.",StringComparison.Ordinal) && Watch != null &&
                        Watch.TryGetValue(pair.Key,out var before) && before != pair.Value)
                        Track(Current,pair.Key,"observed",before,pair.Value);
                Watch = values;
            }

            public object? Evaluation { get; set; }
            public int EvaluationId { get; set; }
            public required int[] Visible { get; init; }
            public int? Redirect { get; set; }
            public int Moves { get; set; }
            public int EventNumber { get; set; }
            public object? Failure { get; set; }
            public Queue<object> History { get; } = new();
            public void Trace(string kind,int index,int? from = null,string? result = null)
            {
                if (History.Count >= 256) History.Dequeue();
                History.Enqueue(new { sequence = ++EventNumber,kind,index,from,result });
            }
            public int? RunTo { get; set; }
            public bool PauseNext { get; set; }
            public int PauseId { get; set; }
            public TaskCompletionSource? Barrier { get; set; }
            public Dictionary<int,string> Results { get; } = [];
        }

        private static object Tool(string name, string description, bool readOnly, string[] required, params (string name, string type)[] fields) =>
            new { name, description, inputSchema = new { type = "object", properties = fields.ToDictionary(f => f.name, f => f.type == "array" ? (object)new { type = f.type, items = new { type = f.name=="restore"?"integer":"string" } } : new { type = f.type }),
                required, additionalProperties = false }, annotations = new { readOnlyHint = readOnly, destructiveHint = !readOnly, openWorldHint = false } };

        public object[] List()
        {
            object[] items =
            [
                Tool("authoring_catalog", "Discover supported scenario formats and the available guide, validation and execution tools.", true, []),
                Tool("tb_authoring_guide", "Get the TestBench scenario writing guide and an offline example for tb_validate_draft.", true, []),
                Tool("tb_profiles", "List validated NexaTestBench profiles in project root, profiles folder or samples/testbench folder.", true, []),
                Tool("tb_validate", "Validate a project-relative profile or a candidate JSON string without saving.", true, [], ("profile", "string"), ("json", "string")),
                Tool("tb_import_native", "Read ONLY explicitly named project-local native PLC .workflow + MAP .xml or SECS .yaml/.yml + SMD .smd/.xml files into a bounded canonical draft preview. For both choose order plcThenSecs|secsThenPlc; for SECS choose secsOwner tcHost|clientEquipment and explicit secsT3Seconds. No save/run/network. Review diagnostics.", true, [],
                    ("plcWorkflow", "string"), ("plcMap", "string"), ("secsScenario", "string"), ("secsSmd", "string"), ("order", "string"), ("secsOwner", "string"),
                    ("secsT3Seconds", "number"), ("plcAddress", "string"), ("secsAddress", "string"), ("profileId", "string"), ("profileName", "string")),
                Tool("tb_map_rename","Preview device-scoped MAP block rename patches for explicitly selected files. No writes.",true,["settings","map","block","replacement"],("settings","string"),("map","string"),("block","string"),("replacement","string"),("workflows","array"),("expect","string")),
                Tool("tb_workflow_compare","Compare baseline and current inline PLC graph or scenario JSON. Optional restore array of change indexes returns a checked draft only. No writes or execution.",true,["baseline","current"],("baseline","string"),("current","string"),("restore","array")),
                Tool("tb_workflow_quality","Inspect inline canonical PLC workflow graph for structural errors and potential runtime hazards without execution. Optional interlocks JSON string with schema nexa-interlocks/1, workflow ID and rules (id, target, signal, value, source). Optional subflows JSON array string. Target child nodes by callId/nodeId.",true,["json"],("json","string"),("interlocks","string"),("subflows","string")),
                Tool("tb_spec_preview","Review a PLC handshake against a workspace XML map. json is {schema: nexa-signals/1, rows: [...]} with string columns device, signal (Block.Item), address, width (1), type (BIT), unit, protocol (mc3e), role (listen), port, relation (trigger or reply), value, source, location, raw. No writes or execution.",true,["json","map"],("json","string"),("map","string")),
                Tool("tb_map_impact","Preview a PLCDriver MAP block relocation with full range collision detection. No writes.",true,["settings","map","block","address"],("settings","string"),("map","string"),("block","string"),("address","string"),("workflows","array"),("expect","string")),
                Tool("tb_signal_impact","Preview one TestBench signal bit address change within this profile. Includes affected checks and safety dependencies. No writes.",true,["json","tag","address"],("json","string"),("tag","string"),("address","string")),
                Tool("tb_label_plan","List isolated combined label simulator cases and expected paths. No execution.",true,["json"],("json","string")),
                Tool("tb_validate_all", "Validate an inline TestBench profile and compile all applicable mode/scenario workflows and report device conflicts without saving, connecting or executing.", true, ["json"], ("json", "string")),
                Tool("tb_validate_draft", "Validate an inline generated profile and compile its selected canonical Framework workflow. No save, run, network or payload output.", true, ["json", "mode", "scenario"], ("json", "string"), ("mode", "string"), ("scenario", "string")),
                Tool("tb_plan", "Inspect one scenario OR preview an exact named group (group) or ungrouped:true with optional skipScenarioIds. Group preview never runs, all cases Not Run; returns planFingerprint for one separately approved/reset case.", true, ["profile", "mode"], ("profile", "string"), ("mode", "string"), ("scenario", "string"), ("group", "string"), ("ungrouped", "boolean"), ("skipScenarioIds", "array")),
                Tool("tb_workflow_export", "Read-only canonical NexaFramework v2 workflow document for a validated Work profile/mode/scenario. Requires the matching Work step adapter/session to execute; no file creation, connection or run.", true, ["profile", "mode", "scenario"], ("profile", "string"), ("mode", "string"), ("scenario", "string")),
                Tool("tb_create_draft", "With explicit user approval, create a schema- and canonical-workflow-validated JSON profile at a new project-relative path. Never overwrites or runs.", false, ["path", "json", "confirm"], ("path", "string"), ("json", "string"), ("confirm", "boolean")),
                Tool("tb_result", "Read an existing bounded result.json summary without running tests.", true, ["path"], ("path", "string")),
                Tool("tb_diagnose", "Read bounded result.json and matching sibling run record. Structured observed failures, missing/slow/manual/stopped steps and residual counts; no payloads or invented root cause.", true, ["path"], ("path", "string"), ("scenario", "string")),
                Tool("tb_retest_plan", "Recommend a fresh isolated test after diagnosing a prior failure. If group preview exists, pass its exact group selector and planFingerprint. Never runs or retries.", true, ["priorResult", "profile", "mode", "scenario"], ("priorResult", "string"), ("profile", "string"), ("mode", "string"), ("scenario", "string"), ("group", "string"), ("ungrouped", "boolean"), ("skipScenarioIds", "array"), ("planFingerprint", "string")),
                Tool("tb_trace_compare", "Compare two local trace files with existing Work comparison engine. No output files or connections.", true, ["profile", "mode", "baseline", "actual"], ("profile", "string"), ("mode", "string"), ("baseline", "string"), ("actual", "string")),
                Tool("tb_replay_preview", "Preview trace-derived replay candidate without saving or executing.", true, ["profile", "mode", "log"], ("profile", "string"), ("mode", "string"), ("log", "string"))
            ];
            return execution ? [.. items,
                Tool("tb_label_case","Run one confirmed label simulator case on fresh temporary loopback ports. No physical devices. Optional feedMode on line cases: normal or sensor-retry for mock PC, robot, conveyor and sensor.",false,["json","caseId","confirm"],("json","string"),("caseId","string"),("confirm","boolean"),("secondCode","string"),("readerTrigger","string"),("feedMode","string")),
                Tool("tb_run_start", "After explicit user approval start one named scenario on isolated literal 127.0.0.1. If a group was previewed for this profile/mode, provide matching group or ungrouped:true, planFingerprint and resetConfirmed:true for that exact eligible case. Never runs a group.", false, ["profile", "mode", "scenario", "confirm"], ("profile", "string"), ("mode", "string"), ("scenario", "string"), ("confirm", "boolean"), ("profileRevision", "string"), ("sourceRevision", "string"), ("candidateJson", "string"), ("breakpoints", "array"), ("timeoutSeconds", "integer"), ("group", "string"), ("ungrouped", "boolean"), ("skipScenarioIds", "array"), ("planFingerprint", "string"), ("resetConfirmed", "boolean")),
                Tool("tb_run_retest", "Start a NEW isolated run only after explicit approval and confirmed reset. Requires unchanged prior evidence of latest definite failure; active group preview also requires exact selector/planFingerprint. Never resend or overwrite.", false, ["priorResult", "profile", "mode", "scenario", "confirm", "resetConfirmed"], ("priorResult", "string"), ("profile", "string"), ("mode", "string"), ("scenario", "string"), ("confirm", "boolean"), ("resetConfirmed", "boolean"), ("profileRevision", "string"), ("sourceRevision", "string"), ("candidateJson", "string"), ("timeoutSeconds", "integer"), ("group", "string"), ("ungrouped", "boolean"), ("skipScenarioIds", "array"), ("planFingerprint", "string")),
                Tool("tb_run_status", "Read the state of the current/latest MCP run. Manual-pending, failed and cancelled are not pass.", true, ["runId"], ("runId", "string")),
                Tool("tb_debug_write", "Apply one version-checked change to an eligible local simulation value. Requires explicit approval. Never repeat an uncertain write.", false,
                    ["runId","profileRevision","requestId","pauseId","target","version","value","confirm"],
                    ("runId","string"),("profileRevision","string"),("requestId","string"),("pauseId","integer"),("target","string"),("version","integer"),("value","integer"),("confirm","boolean")),
                Tool("tb_debug_control", "Control an opted-in debug run. pause stops at the next step boundary. continue, step and runTo require the current pauseId. runTo uses a later visible targetIndex. move requires profileRevision and current pauseId and pauses before targetIndex without executing intermediate steps. breakpoints replaces the visible index set without resuming. Use change:var.Name or change:tag.Name to pause at the next boundary after a numeric value changes. Use index or index:condition strings, e.g. 2:tag.Ready == true AND step.completed >= 1.", false, ["runId","action"], ("runId","string"), ("action","string"), ("pauseId","integer"), ("targetIndex","integer"), ("profileRevision","string"), ("breakpoints","array")),
                Tool("tb_run_cancel", "Cancel the active MCP run and request safe cleanup.", false, ["runId"], ("runId", "string"))
            ] : items;
        }

        public object Call(string name, JsonObject args, CancellationToken stop,Action<NexaTestBench.Links.LabelSuite.LineEvent>? notify=null)
        {
            stop.ThrowIfCancellationRequested();
            CheckArguments(name, args);
            switch (name)
            {
                case "authoring_catalog":
                    return new
                    {
                        version = 1,
                        skills = new[] { new {
                            skillId = "testbench-scenario", version = "1.0", artifactKind = "scenario",
                            format = ProfileFile.Schema, guideTool = "tb_authoring_guide", checkTool = "tb_validate_draft", checkAllTool = "tb_validate_all",
                            expectTool = execution ? "tb_run_start" : null,
                            executionPolicy = execution ? "approved-loopback-only" : "offline"
                        } }
                    };
                case "tb_authoring_guide":
                    return new
                    {
                        skillId = "testbench-scenario", version = "1.0",
                        steps = new[]
                        {
                            "Inspect tb_profiles and the selected mode, participants and links. Use tb_import_native only for supported source pairs.",
                            "Build a profile JSON string, not a standalone sequence. Keep participant, mode, message and scenario IDs consistent.",
                            "Check every selected mode and scenario with tb_validate_draft. Require valid and workflowValid. Review all diagnostics.",
                            "Use tb_create_draft only after approval, at a new path. Preview with tb_plan. Validation is not a runtime test."
                        },
                        example = new { mode = "test", scenario = "T1", json = """
                            {
                              "schema":"nexa-scenario/0.1","id":"example","name":"Status check",
                              "participants":[{"id":"pc","name":"PC"},{"id":"eqp","name":"Device"}],
                              "modes":[{"id":"test","name":"Test","target":["eqp"],"hide":[],"caution":false}],
                              "links":[{"id":"cmd","name":"Command","client":"pc","server":"eqp","kind":"tcp","address":"127.0.0.1:7000"}],
                              "signals":{},"messages":{"STAT":{"kind":"frame","title":"Status","fields":["Command"]}},
                              "scenarios":[{"id":"T1","name":"Status","goal":"Check reply","steps":[
                                {"t":0,"from":"pc","to":"eqp","msg":"STAT","frame":{"dir":"REQ","result":0,"body":"CMD"},"text":"Request"},
                                {"t":0.4,"from":"eqp","to":"pc","reply":true,"msg":"STAT","frame":{"dir":"REP","result":0,"body":"ACK"},"text":"Reply","expect":"Reply","limit":"3초"}
                              ]}]
                            }
                            """ }
                    };
                case "tb_profiles": return new { profiles = workspace.Profiles(stop) };
                case "tb_validate":
                    ProfileReadResult read = Text(args, "json") is string json
                        ? ProfileFile.Read(json) : workspace.ReadProfile(Need(args, "profile"));
                    return new { valid = read.Profile is not null, problems = read.Problems.Take(50).Select(SafeDiagnostic).ToArray(),
                        errorCount = read.Problems.Count, profile = read.Profile?.Id };
                case "tb_import_native": return ImportNative(args, stop);
                case "tb_map_rename": return MapImpact.Preview(workspace,args,stop,true);
                case "tb_workflow_compare": return WorkflowVersions.Compare(Need(args,"baseline"),Need(args,"current"),
                    args["restore"]?.AsArray(),stop,text=>
                    {
                        var profile=ProfileFile.Read(text).Profile ?? throw new ArgumentException("Restore would produce an invalid scenario profile.");
                        CompileAll(profile,stop,plan=>
                        {
                            if (ScenarioGroupPreview.DevicesFor(plan).Conflicts.FirstOrDefault() is string reason)
                                throw new ArgumentException(reason);
                        });
                    });
                case "tb_workflow_quality": return WorkflowQuality.Check(Need(args,"json"),stop,(string?)args["interlocks"],(string?)args["subflows"]);
                case "tb_spec_preview": return Specification.Preview(workspace,args,stop,ValidateEntireDraft);
                case "tb_map_impact": return MapImpact.Preview(workspace,args,stop);
                case "tb_signal_impact":
                    string sourceText = Need(args,"json");
                    ValidateEntireDraft(sourceText,stop);
                    var impact = NexaTestBench.Links.SignalImpact.Analyze(ProfileFile.Read(sourceText).Profile!,
                        Need(args,"tag"),Need(args,"address"),stop);
                    return new { impact, scope = "profile", completeProject = false, saved = false, executed = false,
                        profileRevision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(sourceText))).ToLowerInvariant() };
                case "tb_label_plan":
                case "tb_label_case" when execution:
                    string writtenLabel = Need(args,"json");
                    ValidateEntireDraft(writtenLabel,stop);
                    var suite = new NexaTestBench.Links.LabelSuite(ProfileFile.Read(writtenLabel).Profile!);
                    if (name == "tb_label_plan") return new { cases = NexaTestBench.Links.LabelSuite.Cases, extendedCases = NexaTestBench.Links.LabelSuite.ExtendedCases, lineCases = new[]{"line-reconnect","line-misread"}, timeoutSeconds = 10 };
                    Confirm(args);
                    string labelCase=Need(args,"caseId");
                    if (labelCase.StartsWith("line-",StringComparison.Ordinal)) return suite.RunLineAsync(labelCase,stop,notify,
                        args.ContainsKey("secondCode") ? Need(args,"secondCode") : null,
                        args.ContainsKey("readerTrigger") ? Need(args,"readerTrigger") : null,
                        args.ContainsKey("feedMode") ? Need(args,"feedMode") : null).GetAwaiter().GetResult();
                    if (args.ContainsKey("secondCode") || args.ContainsKey("readerTrigger") || args.ContainsKey("feedMode"))
                        throw new ArgumentException("Product and trigger overrides require a line case.");
                    return suite.RunAsync(labelCase,stop).GetAwaiter().GetResult();
                case "tb_validate_all": return CheckAll(Need(args, "json"), stop);
                case "tb_validate_draft": return ValidateDraft(args, stop);
                case "tb_plan":
                    if (HasGroupArguments(args)) return GroupPlan(args, stop);
                    var plan = Plan(args);
                    return new { profile = plan.Profile.Id, mode = plan.Mode.Id, scenario = plan.Scenario.Id, caution = plan.Mode.Caution is not null,
                        replay = plan.Scenario.Replay, devices = ScenarioGroupPreview.DevicesFor(plan), links = LinkSetup.For(plan.Profile, plan.Mode).Where(s => plan.Links.Contains(s.Link))
                            .Select(s => new { s.Link.Id, protocol = s.Link.Kind, role = s.Role.ToString(), localOnly = McpWorkspace.IsLocalHost(s.Host), s.Port }),
                        steps = plan.Visible.Select(i => new { index = i, kind = plan.KindOf(i).ToString(), plan.Scenario.Steps[i].Message, plan.Scenario.Steps[i].Signal,
                            plan.Scenario.Steps[i].From, plan.Scenario.Steps[i].To, skip = plan.Scenario.Steps[i].Skip, limitSeconds = plan.LimitOf(i)?.Seconds }).ToArray() };
                case "tb_workflow_export": return WorkflowExport(Plan(args), stop);
                case "tb_create_draft":
                    Confirm(args);
                    ValidateEntireDraft(Need(args, "json"), stop);
                    workspace.CreateDraft(Need(args, "path"), Need(args, "json"));
                    return new { created = true, workflowValidated = true, path = Need(args, "path") };
                case "tb_result": return Result(Need(args, "path"));
                case "tb_diagnose": return McpDiagnosis.Read(workspace, Need(args, "path"), stop).View(Text(args, "scenario"));
                case "tb_retest_plan": return RetestPlan(args, stop);
                case "tb_trace_compare":
                    var traceProfile = Profile(args);
                    var traceMode = Mode(traceProfile, args);
                    string baseline = workspace.File(Need(args, "baseline")), actual = workspace.File(Need(args, "actual"));
                    var baseTrace = new TraceReader(traceProfile, traceMode, TimeZoneInfo.Local).Read([baseline]);
                    stop.ThrowIfCancellationRequested();
                    var actualTrace = new TraceReader(traceProfile, traceMode, TimeZoneInfo.Local).Read([actual]);
                    stop.ThrowIfCancellationRequested();
                    var comparison = TraceComparison.Run(baseTrace, actualTrace, CompareRules.Of(traceProfile));
                    return new { verdict = comparison.Verdict.ToString(), baselineEvents = baseTrace.Events.Count, actualEvents = actualTrace.Events.Count,
                        rows = comparison.Rows.Count, counts = comparison.Counts.Select(c => new { verdict = c.Verdict.ToString(), kind = c.Kind.ToString(), c.Count }),
                        notCompared = comparison.NotCompared.Select(l => new { l.Id, protocol = l.Kind }) };
                case "tb_replay_preview":
                    var replayProfile = Profile(args);
                    var mode = Mode(replayProfile, args);
                    if (mode.Caution is not null) throw new ArgumentException("Cannot preview a caution mode.");
                    var draft = new ReplayMaker(replayProfile, mode, TimeZoneInfo.Local) { Places = [workspace.File(Need(args, "log"))] }.Draft();
                    return new { valid = draft.Json is not null, partial = draft.IsPartial, steps = draft.Steps,
                        notes = draft.Notes.Select(n => new { n.Blocks }).ToArray(), candidateScenarios = draft.Json is null ? null : ProfileFile.Read(draft.Json).Profile?.Scenarios.Select(s => new { s.Id, steps = s.Steps.Count, s.Replay }).ToArray(), containsRawPayload = false };
                case "tb_run_start" when execution: return StartRun(args, stop);
                case "tb_run_retest" when execution: return RetestRun(args, stop);
                case "tb_debug_write" when execution: return WriteDebug(args);
                case "tb_debug_control" when execution: return Control(args);
                case "tb_run_status" when execution: return Status(args, false);
                case "tb_run_cancel" when execution: return Status(args, true);
                default: throw new ArgumentException("Unknown or disabled tool.");
            }
        }

        private static void CheckArguments(string name, JsonObject args)
        {
            string[] allowed = name switch
            {
                "authoring_catalog" or "tb_authoring_guide" or "tb_profiles" => [],
                "tb_validate" => ["profile", "json"],
                "tb_import_native" => ["plcWorkflow", "plcMap", "secsScenario", "secsSmd", "order", "secsOwner", "secsT3Seconds", "plcAddress", "secsAddress", "profileId", "profileName"],
                "tb_map_rename" => ["settings","map","block","replacement","workflows","expect"],
                "tb_workflow_compare" => ["baseline","current","restore"],
                "tb_workflow_quality" => ["json","interlocks","subflows"],
                "tb_spec_preview" => ["json","map"],
                "tb_map_impact" => ["settings","map","block","address","workflows","expect"],
                "tb_signal_impact" => ["json","tag","address"],
                "tb_label_plan" => ["json"],
                "tb_label_case" => ["json","caseId","confirm","secondCode","readerTrigger","feedMode"],
                "tb_validate_all" => ["json"],
                "tb_validate_draft" => ["json", "mode", "scenario"],
                "tb_plan" => ["profile", "mode", "scenario", "group", "ungrouped", "skipScenarioIds"],
                "tb_workflow_export" => ["profile", "mode", "scenario"],
                "tb_create_draft" => ["path", "json", "confirm"],
                "tb_result" => ["path"],
                "tb_diagnose" => ["path", "scenario"],
                "tb_retest_plan" => ["priorResult", "profile", "mode", "scenario", "group", "ungrouped", "skipScenarioIds", "planFingerprint"],
                "tb_trace_compare" => ["profile", "mode", "baseline", "actual"],
                "tb_replay_preview" => ["profile", "mode", "log"],
                "tb_run_start" => ["profile", "mode", "scenario", "confirm", "profileRevision", "sourceRevision", "candidateJson", "breakpoints", "timeoutSeconds", "group", "ungrouped", "skipScenarioIds", "planFingerprint", "resetConfirmed"],
                "tb_run_retest" => ["priorResult", "profile", "mode", "scenario", "confirm", "resetConfirmed", "profileRevision", "sourceRevision", "candidateJson", "timeoutSeconds", "group", "ungrouped", "skipScenarioIds", "planFingerprint"],
                "tb_debug_write" => ["runId","profileRevision","requestId","pauseId","target","version","value","confirm"],
                "tb_debug_control" => ["runId","action","pauseId","targetIndex","profileRevision","breakpoints"],
                "tb_run_status" or "tb_run_cancel" => ["runId"],
                _ => throw new ArgumentException("Unknown or disabled tool.")
            };
            if (args.Any(p => !allowed.Contains(p.Key, StringComparer.Ordinal)))
                throw new ArgumentException("Unknown tool argument.");
            if (name == "tb_validate" && (Text(args, "profile") is null) == (Text(args, "json") is null))
                throw new ArgumentException("Supply exactly one of profile or json.");
        }

        private static object WorkflowExport(ScenarioPlan plan, CancellationToken stop)
        {
            // A large valid input profile is allowed in the workspace, but this tool's output
            // is bounded. Refuse an excessively large graph before compiler/codec allocations.
            if (plan.Visible.Count > 256) throw new ArgumentException("Workflow exceeds the 256-node export limit. Use a smaller scenario.");
            stop.ThrowIfCancellationRequested();
            ScenarioWorkflow workflow = ScenarioWorkflowCompiler.Compile(plan);
            ReadOnlyMemory<byte> bytes = workflow.ExportUtf8();
            if (bytes.Length > MaxResult) throw new ArgumentException("Workflow exceeds the 64 KiB export limit. Use a smaller scenario.");
            stop.ThrowIfCancellationRequested();
            // Return the actual Framework canonical document, not the test plan or a proprietary wrapper.
            // It contains stable original step indexes and a profile fingerprint, not message/PLC/endpoint values.
            return new
            {
                format = "NexaFramework.Workflow/v2",
                profile = plan.Profile.Id,
                mode = plan.Mode.Id,
                scenario = plan.Scenario.Id,
                workflow = JsonNode.Parse(bytes.Span),
                adapterContract = new
                {
                    nodeType = ScenarioWorkflowCompiler.StepTypeId,
                    executorInterface = "NexaTestBench.Runs.IScenarioWorkflowStepExecutor",
                    requiresPreparedWorkSession = true,
                    standaloneExecutable = false,
                    import = "ScenarioWorkflowCompiler.Import(exactValidatedPlan, workflowUtf8)",
                    run = "ScenarioWorkflow.RunAsync(preparedStepExecutor, timeProvider, cancellationToken)",
                    nativeWorkEntry = "ScenarioRun.RunAsync()",
                    maxParallelism = 1,
                    automaticRetry = false,
                    automaticResume = false,
                    note = "A Framework host must supply the exact matching Work profile/mode/scenario and prepared Work adapter/session owning timing, prompts, links, protocol and safety. Export is not execution authorization."
                }
            };
        }
        private static string SafeDiagnostic(string message)
        {
            string bounded = SafeError(message);
            return new[] { "password", "secret", "credential", "token", "authorization", "api_key" }
                .Any(word => bounded.Contains(word, StringComparison.OrdinalIgnoreCase))
                ? "Credential-related profile validation error (details omitted)." : bounded;
        }

        private object Result(string path)
        {
            if (!Path.GetFileName(path).Equals("result.json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Only result.json is supported.");
            var value = JsonNode.Parse(File.ReadAllText(workspace.File(path))) as JsonObject;
            if (value is null || Text(value, "schema") != RunBook.ResultSchema) throw new ArgumentException("Invalid TestBench result.");
            // Explicit fields, no arbitrary embedded text, paths, or wire payloads.
            return new { schema = Text(value, "schema"), profile = SafeId(value, "profile"), mode = SafeId(value, "mode"), exitCode = Int(value, "exitCode"),
                scenarios = (value["scenarios"] as JsonArray ?? []).OfType<JsonObject>().Take(200).Select(s => new { id = SafeId(s, "id"), result = Verdict(s), seconds = Number(s, "seconds") }).ToArray() };
        }

        private static string? SafeId(JsonObject obj, string key)
        {
            string? value = Text(obj, key);
            return value is { Length: > 0 and <= 96 } && value.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.') ? value : null;
        }
        private static string Verdict(JsonObject obj) => Text(obj, "result") switch
        {
            "pass" => "pass", "fail" => "fail", "unchecked" => "unchecked", "stopped" => "stopped", "not-run" => "not-run", _ => "unknown"
        };
        private static int? Int(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue<int>(out int n) && n is >= 0 and <= 4 ? n : null;
        private static double? Number(JsonObject obj, string key) => obj[key] is JsonValue v && v.TryGetValue<double>(out double n) && double.IsFinite(n) && n >= 0 ? n : null;

        private Profile Profile(JsonObject args) => workspace.ReadProfile(Need(args, "profile")).Profile
            ?? throw new ArgumentException("Invalid profile. Run tb_validate first.");
        private static TestMode Mode(Profile profile, JsonObject args) => profile.Modes.SingleOrDefault(m => m.Id == Need(args, "mode"))
            ?? throw new ArgumentException("Unknown mode ID.");
        private ScenarioPlan Plan(JsonObject args) => SelectPlan(Profile(args), args);
        private static ScenarioPlan SelectPlan(Profile profile, JsonObject args)
        {
            TestMode mode = Mode(profile, args);
            Scenario scenario = profile.ScenariosOf(mode).SingleOrDefault(s => s.Id == Need(args, "scenario"))
                ?? throw new ArgumentException("Unknown scenario ID.");
            return new ScenarioPlan(profile, mode, scenario);
        }

        private static string Need(JsonObject args, string key) => Text(args, key) is { Length: > 0 } value
            ? value : throw new ArgumentException("Missing " + key + ".");
        private static void Confirm(JsonObject args)
        {
            if (args["confirm"] is not JsonValue v || !v.TryGetValue<bool>(out bool confirmed) || !confirmed)
                throw new ArgumentException("Explicit user approval is required.");
        }

        private object ImportNative(JsonObject args, CancellationToken stop)
        {
            string? Optional(string key) => args.ContainsKey(key) ? Need(args, key) : null;
            string? plcWorkflow = Optional("plcWorkflow"), plcMap = Optional("plcMap"),
                secsScenario = Optional("secsScenario"), secsSmd = Optional("secsSmd");
            bool secsSelected = secsScenario is not null || secsSmd is not null;
            double? t3 = null;
            if (args.ContainsKey("secsT3Seconds"))
            {
                if (args["secsT3Seconds"] is not JsonValue value || !value.TryGetValue<double>(out double seconds)
                    || !double.IsFinite(seconds) || seconds <= 0 || seconds > 86400)
                    throw new ArgumentException("secsT3Seconds must be a finite positive number up to 86400.");
                t3 = seconds;
            }
            if (secsSelected && t3 is null) throw new ArgumentException("Explicit secsT3Seconds is required for SECS import.");
            NativeImportOrder order = Optional("order") switch
            {
                null => NativeImportOrder.Unspecified,
                "plcThenSecs" => NativeImportOrder.PlcThenSecs,
                "secsThenPlc" => NativeImportOrder.SecsThenPlc,
                _ => throw new ArgumentException("order must be plcThenSecs or secsThenPlc.")
            };
            NativeSecsOwner? owner = Optional("secsOwner") switch
            {
                null => null,
                "tcHost" => NativeSecsOwner.TcHost,
                "clientEquipment" => NativeSecsOwner.ClientEquipment,
                _ => throw new ArgumentException("secsOwner must be tcHost or clientEquipment.")
            };
            NativeImportArtifact? Artifact(string? path, params string[] extensions)
            {
                stop.ThrowIfCancellationRequested();
                return path is null ? null : workspace.ReadNativeArtifact(path, extensions);
            }
            // No implicit reference lookup: the pure importer gets only these four explicit file texts and basenames.
            var request = new NativeWorkflowImportRequest
            {
                PlcWorkflow = Artifact(plcWorkflow, ".workflow"),
                PlcMap = Artifact(plcMap, ".xml"),
                SecsScenario = Artifact(secsScenario, ".yaml", ".yml"),
                SecsSmd = Artifact(secsSmd, ".smd", ".xml"),
                Order = order, SecsOwner = owner, SecsT3Seconds = t3,
                PlcProtocol = "mc3e", SecsProtocol = "hsms",
                PlcAddress = Optional("plcAddress") ?? "127.0.0.1:57930",
                SecsAddress = Optional("secsAddress") ?? "127.0.0.1:57931",
                ProfileId = Optional("profileId") ?? "native-import",
                ProfileName = Optional("profileName") ?? "Native workflow import draft"
            };
            stop.ThrowIfCancellationRequested();
            NativeWorkflowImportResult result = NativeWorkflowImporter.Import(request);
            stop.ThrowIfCancellationRequested();
            string? draft = result.IsSuccess ? result.DraftJson : null;
            bool workflowValid = false;
            string? withheld = result.IsSuccess ? null : "invalid-import";
            if (draft is not null)
            {
                try { ValidateEntireDraft(draft, stop); workflowValid = true; }
                catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
                { draft = null; withheld = "canonical-validation-failed"; }
                if (draft is not null && PossibleCredential(draft))
                { draft = null; withheld = "possible-credential-content"; }
                if (draft is not null && Encoding.UTF8.GetByteCount(draft) > 32 * 1024)
                { draft = null; withheld = "output-limit"; }
            }
            var diagnostics = result.Diagnostics.Take(32).Select(d => new
            {
                severity = d.Severity.ToString(), code = SafeNativeLabel(d.Code), source = SafeNativeLabel(d.Source),
                location = SafeNativeLabel(d.Location), message = SafeDiagnostic(d.Message)
            }).ToArray();
            var sources = result.Sources.Select(s => new { kind = s.Kind, name = SafeNativeLabel(s.Name), sha256 = s.Sha256 }).ToArray();
            var steps = result.Steps.Take(128).Select(s => new
            {
                s.StepIndex, source = SafeNativeLabel(s.Source), location = SafeNativeLabel(s.Location),
                owner = SafeNativeLabel(s.Owner), s.SourceSha256
            }).ToArray();
            object View(string? candidate, string? reason) => new
            {
                valid = result.IsSuccess && workflowValid, workflowValid, requiresReview = result.RequiresReview,
                diagnostics, diagnosticCount = result.Diagnostics.Count, diagnosticsTruncated = result.Diagnostics.Count > diagnostics.Length,
                sources, steps, draftJson = candidate, draftWithheldReason = reason,
                saved = false, executed = false, automaticRetry = false,
                note = "Review explicit protocol roles, order, source values and deadlines before any separately approved draft save or loopback execution."
            };
            object view = View(draft, withheld);
            // Account for JSON escaping of the draft string and metadata, not only its raw character length.
            if (draft is not null && JsonSerializer.Serialize(view, Json).Length > MaxResult)
                view = View(null, "output-limit");
            return view;
        }

        private static bool PossibleCredential(string value) =>
            new[] { "password", "passwd", "credential", "secret", "api_key", "apikey", "api-key", "access_token", "access-token",
                "authorization", "bearer ", "private_key", "private-key", "begin private key", "client_secret", "refresh_token" }
                .Any(word => value.Contains(word, StringComparison.OrdinalIgnoreCase))
            || System.Text.RegularExpressions.Regex.IsMatch(value, @"eyJ[A-Za-z0-9_-]{12,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}",
                System.Text.RegularExpressions.RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));

        private static string SafeNativeLabel(string text) =>
            text.Length > 160 || text.Any(char.IsControl) || text.Contains('/') || text.Contains('\\') || PossibleCredential(text)
                ? "(omitted)" : text;

        private static object ValidateDraft(JsonObject args, CancellationToken stop)
        {
            string written = Need(args, "json");
            if (Encoding.UTF8.GetByteCount(written) > McpWorkspace.MaximumFileBytes) throw new ArgumentException("Draft exceeds 4 MiB.");
            ProfileReadResult read = ProfileFile.Read(written);
            if (read.Profile is not Profile profile)
                return new { valid = false, workflowValid = false, localRunEligible = false,
                    problems = read.Problems.Take(50).Select(SafeDiagnostic).ToArray(), errorCount = read.Problems.Count };
            ScenarioPlan plan = SelectPlan(profile, args);
            string[] blockers = LocalBlockers(plan);
            try
            {
                ValidateWorkflow(plan, stop);
                return new
                {
                    valid = true, workflowValid = true, localRunEligible = blockers.Length == 0,
                    profile = plan.Profile.Id, mode = plan.Mode.Id, scenario = plan.Scenario.Id, visibleSteps = plan.Visible.Count,
                    manualChecks = plan.Visible.Count(i => plan.KindOf(i) == StepKind.Manual),
                    profileRevision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(written))).ToLowerInvariant(),
                    devices = ScenarioGroupPreview.DevicesFor(plan),
                    links = LinkSetup.For(plan.Profile,plan.Mode).Where(s=>plan.Links.Contains(s.Link))
                        .Select(s=>new { s.Link.Id, protocol=s.Link.Kind, role=s.Role.ToString(), localOnly=McpWorkspace.IsLocalHost(s.Host), s.Port }),
                    blockers, saved = false, executed = false
                };
            }
            catch (ArgumentException ex)
            {
                return new { valid = true, workflowValid = false, localRunEligible = false, problems = new[] { SafeDiagnostic(ex.Message) } };
            }
            catch (InvalidOperationException)
            {
                return new { valid = true, workflowValid = false, localRunEligible = false, problems = new[] { "Canonical workflow validation failed." } };
            }
        }

        private static void ValidateWorkflow(ScenarioPlan plan, CancellationToken stop)
        {
            if (plan.Visible.Count > 256) throw new ArgumentException("Workflow exceeds 256-node validation limit.");
            stop.ThrowIfCancellationRequested();
            ScenarioWorkflow workflow = ScenarioWorkflowCompiler.Compile(plan);
            ReadOnlyMemory<byte> bytes = workflow.ExportUtf8();
            if (bytes.Length > MaxResult) throw new ArgumentException("Workflow exceeds 64 KiB validation limit.");
            // Import only the canonical exact graph, never an arbitrary graph provided by the model.
            _ = ScenarioWorkflowCompiler.Import(plan, bytes.Span);
            stop.ThrowIfCancellationRequested();
        }

        private static object CheckAll(string written, CancellationToken stop)
        {
            if (Encoding.UTF8.GetByteCount(written) > McpWorkspace.MaximumFileBytes) throw new ArgumentException("Draft exceeds 4 MiB.");
            var read = ProfileFile.Read(written);
            if (read.Profile is not Profile profile)
                return new { valid = false, workflowValid = false, saved = false, executed = false,
                    problems = read.Problems.Take(50).Select(SafeDiagnostic).ToArray(), errorCount = read.Problems.Count };
            try
            {
                int deviceConflictCount=0;
                var deviceConflicts=new List<string>();
                var (plans, steps) = CompileAll(profile, stop,plan =>
                {
                    foreach (var conflict in ScenarioGroupPreview.DevicesFor(plan).Conflicts)
                    {
                        deviceConflictCount++;
                        if (deviceConflicts.Count>=12) continue;
                        string message=$"{plan.Mode.Id} / {plan.Scenario.Id} • {conflict}";
                        deviceConflicts.Add(message.Length<=400 ? message : message[..399]+"…");
                    }
                });
                return new { valid = true, workflowValid = true, saved = false, executed = false, plans, visibleSteps = steps, deviceConflictCount, deviceConflicts,
                    profileRevision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(written))).ToLowerInvariant() };
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
            {
                return new { valid = true, workflowValid = false, saved = false, executed = false,
                    problems = new[] { ex is ArgumentException ? SafeDiagnostic(ex.Message) : "Canonical workflow validation failed." } };
            }
        }

        private static void ValidateEntireDraft(string written, CancellationToken stop)
        {
            if (Encoding.UTF8.GetByteCount(written) > McpWorkspace.MaximumFileBytes) throw new ArgumentException("Draft exceeds 4 MiB.");
            Profile profile = ProfileFile.Read(written).Profile ?? throw new ArgumentException("Invalid profile. Run tb_validate_draft first.");
            CompileAll(profile, stop);
        }

        private static (int Plans, int Steps) CompileAll(Profile profile, CancellationToken stop, Action<ScenarioPlan>? inspect=null)
        {
            int plans = 0, steps = 0;
            foreach (var mode in profile.Modes)
            foreach (var scenario in profile.ScenariosOf(mode))
            {
                var plan = new ScenarioPlan(profile, mode, scenario);
                if (++plans > 128 || (steps += plan.Visible.Count) > 2048)
                    throw new ArgumentException("Draft exceeds bounded workflow validation limits (128 plans/2048 visible steps).");
                inspect?.Invoke(plan);
                ValidateWorkflow(plan, stop);
            }
            if (plans == 0) throw new ArgumentException("Draft contains no workflow plan.");
            return (plans, steps);
        }

        private static string[] LocalBlockers(ScenarioPlan plan) => ScenarioGroupPreview.LocalBlockers(plan);

        private string[] RetestBlockers(McpDiagnosis prior, ScenarioPlan plan)
        {
            // This guard runs under gate for both read-only recommendation and final admission.
            var blockers = LocalBlockers(plan).ToList();
            if (!execution) blockers.Add("execution-disabled");
            if (!prior.DefinitiveSingleFailure) blockers.Add("prior-result-not-definitive-single-failure");
            if (prior.Profile != plan.Profile.Id || prior.Mode != plan.Mode.Id ||
                prior.Results.Length != 1 || prior.Results[0].Id != plan.Scenario.Id) blockers.Add("prior-candidate-identity-mismatch");
            if (latest is not Run run || run.Task is not { IsCompleted: true } || run.State != "fail"
                || !string.Equals(prior.Path, Path.GetRelativePath(workspace.Root, Path.Combine(run.Folder, "result", "result.json")), StringComparison.OrdinalIgnoreCase)
                || prior.Fingerprint is null || run.EvidenceFingerprint != prior.Fingerprint)
                blockers.Add("prior-not-verified-latest-session-run");
            if (plan.Visible.Any(i => plan.KindOf(i) == StepKind.Manual)) blockers.Add("candidate-manual-check");
            return [.. blockers.Distinct(StringComparer.Ordinal)];
        }

        private static bool HasGroupArguments(JsonObject args) =>
            args.ContainsKey("group") || args.ContainsKey("ungrouped") || args.ContainsKey("skipScenarioIds");

        private static ScenarioGroupSelector GroupSelector(JsonObject args)
        {
            bool named = args.ContainsKey("group"), ungrouped = args.ContainsKey("ungrouped");
            if (named == ungrouped) throw new ArgumentException("Choose one named group or ungrouped:true.");
            if (named) return ScenarioGroupSelector.Named(Need(args, "group"));
            if (args["ungrouped"] is not JsonValue v || !v.TryGetValue<bool>(out bool value) || !value)
                throw new ArgumentException("ungrouped must be true.");
            return ScenarioGroupSelector.WithoutGroup();
        }

        private static string[] SkipIds(JsonObject args)
        {
            if (!args.ContainsKey("skipScenarioIds")) return [];
            if (args["skipScenarioIds"] is not JsonArray array || array.Count > 128 ||
                array.Any(node => node is not JsonValue v || !v.TryGetValue<string>(out string? id) || string.IsNullOrWhiteSpace(id)))
                throw new ArgumentException("skipScenarioIds must be an array of exact nonempty scenario IDs (up to 128).");
            return array.Select(node => (string)node!).ToArray();
        }

        private (string Path, string Mode) GroupKey(JsonObject args, string mode) =>
            (workspace.File(Need(args, "profile")).ToUpperInvariant(), mode);

        private object GroupPlan(JsonObject args, CancellationToken stop)
        {
            if (args.ContainsKey("scenario")) throw new ArgumentException("Choose one scenario OR one group, not both.");
            var profile = Profile(args);
            var mode = Mode(profile, args);
            var selector = GroupSelector(args);
            var preview = ScenarioGroupPreview.Build(profile, mode, selector, SkipIds(args));
            object view = preview.View();
            // Do not remember a preview the client cannot receive in full.
            if (JsonSerializer.Serialize(view, Json).Length > MaxResult)
                throw new ArgumentException("Group plan exceeds the bounded MCP result. Select a smaller named group.");
            var key = GroupKey(args, mode.Id);
            lock (gate)
            {
                stop.ThrowIfCancellationRequested();
                if (!groups.ContainsKey(key) && groups.Count >= 32)
                    throw new ArgumentException("Too many active group previews in this session. Reopen the session for a different project set.");
                groups[key] = new GroupBinding(selector, preview.SkippedIds, preview.Fingerprint);
            }
            return view;
        }

        // Must run under gate, before output directory creation or socket activity. The same guard also
        // blocks the explicit retest path from accidentally bypassing a newer group preview.
        private string? GroupAdmissionProblem(JsonObject args, ScenarioPlan plan, bool requireReset, out ScenarioGroupPreview? bound)
        {
            bound = null;
            bool claimed = HasGroupArguments(args) || args.ContainsKey("planFingerprint");
            if (!groups.TryGetValue(GroupKey(args, plan.Mode.Id), out GroupBinding? binding))
                return claimed ? "No matching group preview in this MCP session." : null;
            if (!string.Equals(Text(args, "planFingerprint"), binding.Fingerprint, StringComparison.Ordinal))
                return "A matching group planFingerprint is required for this profile/mode.";
            ScenarioGroupSelector selector;
            try { selector = GroupSelector(args); }
            catch (ArgumentException) { return "Specify the exact named group or ungrouped:true from the preview."; }
            if (selector != binding.Selector) return "Group selection differs from the remembered preview.";
            if (args.ContainsKey("skipScenarioIds"))
            {
                try
                {
                    string[] supplied = SkipIds(args);
                    if (supplied.Length != binding.Skipped.Length || supplied.Distinct(StringComparer.Ordinal).Count() != supplied.Length
                        || !supplied.ToHashSet(StringComparer.Ordinal).SetEquals(binding.Skipped))
                        return "Skip selection differs from the remembered preview.";
                }
                catch (ArgumentException) { return "Invalid group skip selection."; }
            }
            if (requireReset && (args["resetConfirmed"] is not JsonValue reset || !reset.TryGetValue<bool>(out bool confirmed) || !confirmed))
                return "Explicit resetConfirmed:true for this individual case is required.";
            try
            {
                Profile? current = workspace.ReadProfile(Need(args, "profile")).Profile;
                if (current is null || current.Written != plan.Profile.Written || current.Modes.SingleOrDefault(m => m.Id == plan.Mode.Id) is not TestMode mode)
                    return "Current profile changed before group admission; preview the group again.";
                var fresh = ScenarioGroupPreview.Build(current, mode, binding.Selector, binding.Skipped);
                if (fresh.Fingerprint != binding.Fingerprint) return "Group plan/profile revision has drifted; preview again.";
                if (!fresh.EligibleIds.Contains(plan.Scenario.Id, StringComparer.Ordinal))
                    return "This scenario is skipped, blocked or not a member of the selected group.";
                bound = fresh;
                return null;
            }
            catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
            { return "Group plan could not be revalidated; preview again."; }
        }

        private object RetestPlan(JsonObject args, CancellationToken stop)
        {
            var prior = McpDiagnosis.Read(workspace, Need(args, "priorResult"), stop);
            var plan = Plan(args);
            ValidateWorkflow(plan, stop);
            lock (gate)
            {
                string[] blockers = RetestBlockers(prior, plan);
                if (GroupAdmissionProblem(args, plan, requireReset: false, out _) is not null)
                    blockers = [.. blockers, "group-preview-binding-required"];
                string revision = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(plan.Profile.Written))).ToLowerInvariant();
                return new
                {
                    eligible = blockers.Length == 0, blockers, priorRecordStatus = prior.RecordStatus,
                    candidateRevisionChanged = prior.ProfileRevision is not null && prior.ProfileRevision != revision,
                    requiresOwnerApproval = true, requiresVerifiedSimulatorReset = true,
                    freshRun = true, automaticRetry = false, resend = false, overwritesPrior = false,
                    recommendation = blockers.Length == 0 ? "Obtain explicit owner approval and confirm isolated simulator reset before tb_run_retest."
                        : "Do not retry. Reconcile prior evidence and local test state first."
                };
            }
        }

        private ScenarioPlan ExecutionPlan(JsonObject args, CancellationToken stop, McpDiagnosis? prior = null)
        {
            var source = Plan(args);
            if (!args.ContainsKey("candidateJson")) return source;
            var sourceRevision = Revision(source);
            if (Need(args,"sourceRevision") != sourceRevision ||
                (prior != null && prior.ProfileRevision != sourceRevision))
                throw new ArgumentException("The source must match the approved revision and prior evidence.");
            if (args["resetConfirmed"]?.GetValue<bool>() != true || args.ContainsKey("breakpoints"))
                throw new ArgumentException("A candidate run requires an isolated reset and no debugger.");
            string json = Need(args,"candidateJson");
            ValidateEntireDraft(json,stop);
            var candidate = SelectPlan(ProfileFile.Read(json).Profile!,args);
            if (Revision(candidate) != Need(args,"profileRevision"))
                throw new ArgumentException("Candidate revision mismatch.");

            // Only step schedule changes are supported. Keep inputs, link settings and checks intact.
            var original = JsonNode.Parse(source.Profile.Written)!;
            var proposed = JsonNode.Parse(json)!;
            var scenarios = proposed["scenarios"]!.AsArray();
            var originals = original["scenarios"]!.AsArray();
            if (scenarios.Count != originals.Count) throw new ArgumentException("Scenario set changed.");
            for (int i = 0; i < scenarios.Count; i++)
            {
                var steps = scenarios[i]!["steps"]!.AsArray();
                var before = originals[i]!["steps"]!.AsArray();
                if (steps.Count != before.Count) throw new ArgumentException("Step set changed.");
                for (int j = 0; j < steps.Count; j++)
                {
                    if (steps[j]!["t"] is not JsonValue time || !time.TryGetValue<decimal>(out var t) || t < 0)
                        throw new ArgumentException("Invalid candidate time.");
                    steps[j]!["t"] = before[j]!["t"]?.DeepClone();
                }
            }
            if (!JsonNode.DeepEquals(original,proposed))
                throw new ArgumentException("Only scheduling changes are allowed.");
            return candidate;
        }

        private object RetestRun(JsonObject args, CancellationToken request)
        {
            Confirm(args);
            if (args["resetConfirmed"] is not JsonValue reset || !reset.TryGetValue<bool>(out bool confirmed) || !confirmed)
                throw new ArgumentException("Explicit owner confirmation of the isolated simulator reset is required.");
            var prior = McpDiagnosis.Read(workspace, Need(args, "priorResult"), request);
            var plan = ExecutionPlan(args,request,prior);
            ValidateWorkflow(plan, request);
            return StartPlan(args, plan, request, prior);
        }

        private object StartRun(JsonObject args, CancellationToken request)
        {
            Confirm(args);
            var plan = ExecutionPlan(args,request);
            if (args.ContainsKey("profileRevision"))
            {
                if (!string.Equals(Need(args,"profileRevision"), Revision(plan), StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Profile changed after validation. Reopen and revalidate before running.");
                ValidateWorkflow(plan, request);
            }
            return StartPlan(args, plan, request);
        }

        private static string Revision(ScenarioPlan plan) => Convert.ToHexString(
            System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(plan.Profile.Written))).ToLowerInvariant();

        private object StartPlan(JsonObject args, ScenarioPlan plan, CancellationToken request, McpDiagnosis? prior = null)
        {
            if (plan.Mode.Caution is not null || plan.Scenario.Replay)
                throw new ArgumentException("Caution and replay scenarios are not executable by MCP.");
            foreach (var setup in LinkSetup.For(plan.Profile, plan.Mode)) McpWorkspace.Guard(setup);
            if (ScenarioGroupPreview.DevicesFor(plan).Conflicts.FirstOrDefault() is string conflict)
                throw new ArgumentException(conflict);
            HashSet<int>? breakpoints = null;
            Dictionary<int,DebugCondition> conditions = [];
            HashSet<string> dataPoints = [];
            if (args.ContainsKey("breakpoints"))
            {
                if (!args.ContainsKey("profileRevision")) throw new ArgumentException("Debugging requires profileRevision.");
                breakpoints = ReadBreakpoints(args,plan.Visible,out conditions,out dataPoints);
            }
            int seconds = 60;
            if (args["timeoutSeconds"] is not null && (args["timeoutSeconds"] is not JsonValue timeout || !timeout.TryGetValue<int>(out seconds) || seconds is < 1 or > 300))
                throw new ArgumentException("timeoutSeconds must be between 1 and 300.");
            lock (gate)
            {
                if (latest?.Task is { IsCompleted: false }) throw new ArgumentException("A local run is already active.");
                request.ThrowIfCancellationRequested();
                if (GroupAdmissionProblem(args, plan, requireReset: true, out ScenarioGroupPreview? boundGroup) is string groupProblem)
                    throw new ArgumentException(groupProblem);
                string? priorRunId = null;
                if (prior is not null)
                {
                    // Re-read after entering the admission gate; refusal on any mutation or competing run.
                    var freshEvidence = McpDiagnosis.Read(workspace, prior.Path, request);
                    string[] blockers = RetestBlockers(freshEvidence, plan);
                    if (freshEvidence.Fingerprint != prior.Fingerprint || blockers.Length != 0)
                        throw new ArgumentException("Retest refused: prior evidence or isolated state is not verified. " + string.Join(", ", blockers));
                    priorRunId = latest?.Id;
                }
                latest?.Stop.Dispose();
                string id = Guid.NewGuid().ToString("N");
                string folder = workspace.NewRunFolder(id);
                // Snapshot validated profile. No mutable project source or PC links.json can affect execution.
                string snapshot = Path.Combine(folder, "profile.json");
                File.WriteAllText(snapshot, plan.Profile.Written, new UTF8Encoding(false));
                if (boundGroup is not null)
                {
                    string receipt = Path.Combine(folder, "group-plan.json");
                    using var stream = new FileStream(receipt, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    JsonSerializer.Serialize(stream, new { planFingerprint = boundGroup.Fingerprint, boundGroup.ProfileRevision,
                        group = boundGroup.Selector, scenario = plan.Scenario.Id, boundGroup.SelectedIds, boundGroup.SkippedIds, resetConfirmed = true }, Json);
                }
                var run = new Run(id, folder, CancellationTokenSource.CreateLinkedTokenSource(lifetime)) { DataPoints = dataPoints, Conditions = conditions, Visible = [.. plan.Visible], Breakpoints = breakpoints, Revision = Revision(plan), PriorRunId = priorRunId, PlanFingerprint = boundGroup?.Fingerprint, ScenarioId = plan.Scenario.Id };
                run.Stop.CancelAfter(TimeSpan.FromSeconds(seconds));
                latest = run;
                run.Task = Task.Run(() =>
                {
                    try
                    {
                        string resultFolder = Path.Combine(folder, "result");
                        int code = new CliRun(TextWriter.Null, TextWriter.Null, Path.Combine(folder, "unused-links.json"), run.Stop.Token, mcpLocalOnly: true,
                            valueChanged: breakpoints == null ? null : (index,target,origin,before,after) =>
                            {
                                lock (gate) run.Track(index,target,origin,before,after);
                            },
                            watch: breakpoints == null ? null : values => { lock (gate) run.Observe(values); },
                            beforeStep: breakpoints == null ? null : (engine,index) => BeforeStep(run,engine,index),
                            progress: (position, step) =>
                            {
                                lock (gate)
                                {
                                    run.Current = position;
                                    if (step != null)
                                    {
                                        run.Results[step.Index] = step.Mark == "SKIP" ? "SKIP" : step.Result.ToString();
                                        if (step.Result == StepResult.Fail && step.Mark != "SKIP")
                                        {
                                            run.Failure = new
                                            {
                                                index = step.Index, elapsedSeconds = step.Used,
                                                missed = step.Missed, slow = step.Slow,
                                                checks = step.Checks.Take(64).Select(c => c.State.ToString()).ToArray(),
                                                checkCount = step.Checks.Count,
                                                watch = run.Watch?.Take(128).ToDictionary(p => p.Key,p => p.Value)
                                            };
                                        }
                                        if (run.Breakpoints != null) run.Trace("step",step.Index,result:run.Results[step.Index]);
                                    }
                                }
                            })
                            .Start([snapshot, "--mode", plan.Mode.Id, "--scenario", plan.Scenario.Id, "--out", resultFolder, "--wait", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                        string? fingerprint = null;
                        if (code == 1 && !run.Stop.IsCancellationRequested)
                        {
                            try
                            {
                                var evidence = McpDiagnosis.Read(workspace, Path.GetRelativePath(workspace.Root, Path.Combine(resultFolder, "result.json")), run.Stop.Token);
                                if (evidence.DefinitiveSingleFailure) fingerprint = evidence.Fingerprint;
                            }
                            catch (Exception) { /* Ordinary failed run remains diagnosable; retest is refused without proof. */ }
                        }
                        lock (gate)
                        {
                            run.EvidenceFingerprint = fingerprint;
                            run.ExitCode = code;
                            run.State = run.Stop.IsCancellationRequested ? (run.UserCancelled || lifetime.IsCancellationRequested ? "cancelled" : "timed-out") : code switch { 0 => "pass", 1 => "fail", 2 => "unresolved", 4 => "manual-pending", _ => "invalid" };
                        }
                    }
                    catch (Exception) { lock (gate) run.State = run.Stop.IsCancellationRequested ? (run.UserCancelled || lifetime.IsCancellationRequested ? "cancelled" : "timed-out") : "failed"; }
                });
                return new { runId = id, profileRevision = run.Revision, priorRunId, planFingerprint = boundGroup?.Fingerprint, scenario = plan.Scenario.Id, state = "running", output = Path.GetRelativePath(workspace.Root, Path.Combine(folder, "result", "result.json")) };
            }
        }

        private static HashSet<int> ReadBreakpoints(JsonObject args, IEnumerable<int> visible, out Dictionary<int,DebugCondition> conditions,out HashSet<string> dataPoints)
        {
            if (args["breakpoints"] is not JsonArray points || points.Count > 2064)
                throw new ArgumentException("Expected an array of zero-based step index strings.");
            conditions = [];
            dataPoints = [];
            var allowed = visible.ToHashSet();
            HashSet<int> result = [];
            foreach (var point in points)
            {
                if (point is not JsonValue value || !value.TryGetValue<string>(out var text))
                    throw new ArgumentException("Expected a breakpoint string.");
                if (text.StartsWith("change:",StringComparison.Ordinal))
                {
                    string name = text[7..];
                    if (!(name.StartsWith("var.",StringComparison.Ordinal) || name.StartsWith("tag.",StringComparison.Ordinal)) ||
                        !ScenarioRun.SafeWatchName(name[4..]) || dataPoints.Count >= 16 || !dataPoints.Add(name))
                        throw new ArgumentException("Expected up to 16 distinct watch targets.");
                    continue;
                }
                if (result.Count >= 2048) throw new ArgumentException("Too many step breakpoints.");
                string[] parts = text.Split(':',2);
                if (!int.TryParse(parts[0],System.Globalization.NumberStyles.None,System.Globalization.CultureInfo.InvariantCulture,out var index) ||
                    !allowed.Contains(index) || !result.Add(index)) throw new ArgumentException("Duplicate or invisible breakpoint.");
                if (parts.Length == 2) conditions[index] = new DebugCondition(parts[1]);
            }
            return result;
        }

        private object WriteDebug(JsonObject args)
        {
            Confirm(args);
            int Number(string key) => args[key] is JsonValue n && n.TryGetValue<int>(out int v) ? v : throw new ArgumentException("Invalid " + key);
            string id = Need(args,"requestId"), target = Need(args,"target");
            int version = Number("version"), value = Number("value");
            lock (gate)
            {
                if (latest is not Run run || run.Id != Need(args,"runId") || run.Revision != Need(args,"profileRevision") ||
                    run.State != "running" || run.Breakpoints == null || run.Stop.IsCancellationRequested ||
                    !Guid.TryParseExact(id,"N",out _)) throw new ArgumentException("Invalid debug run or request.");
                if (run.Requests.TryGetValue(id,out var previous))
                {
                    if (previous.Target != target || previous.Version != version || previous.Value != value)
                        throw new ArgumentException("Request ID already used.");
                    return Status(args,false);
                }
                if (run.Barrier == null && run.Current == run.Visible.LastOrDefault())
                    throw new ArgumentException("No remaining step boundary.");
                if (run.Requests.Count >= 256 || run.Pending != null ||
                    Number("pauseId") != (run.Barrier == null ? 0 : run.PauseId) ||
                    !run.Writable.TryGetValue(target,out var type) || run.Watch == null ||
                    !run.Watch.TryGetValue(target,out var before) || run.Versions[target] != version ||
                    value < 0 || (type == "bool" ? value > 1 : value.ToString(System.Globalization.CultureInfo.InvariantCulture).Length > type[^1]-'0'))
                    throw new ArgumentException("Stale, busy, read-only or out-of-range debug value.");
                var edit = new DebugEdit(id,target,version,before,value);
                run.Requests.Add(id,edit);
                run.Pending = edit;
                run.EditReady.TrySetResult();
                return Status(args,false);
            }
        }

        private static void ApplyEdit(Run run, ScenarioRun engine)
        {
            if (run.Pending is not DebugEdit edit) return;
            run.Pending = null;
            run.EditReady = new(TaskCreationOptions.RunContinuationsAsynchronously);
            bool applied = run.Watch != null && run.Versions.GetValueOrDefault(edit.Target) == edit.Version &&
                engine.TryDebugSet(edit.Target,edit.Before,edit.Value);
            if (applied)
            {
                run.Watch = new Dictionary<string,decimal>(run.Watch!) { [edit.Target] = edit.Value };
                run.Versions[edit.Target]++;
                run.Edited = true;
                run.Track(run.Current,edit.Target,"debugger",edit.Before,edit.Value);
            }
            run.LastEdit = new { edit.RequestId, edit.Target, edit.Before, after = applied ? edit.Value : run.Watch?.GetValueOrDefault(edit.Target),
                applied, sequence = run.Requests.Count, index = run.Current };
        }

        private async Task BeforeStep(Run run, ScenarioRun engine, int index)
        {
            lock (gate)
            {
                run.Stop.Token.ThrowIfCancellationRequested();
                run.Writable.Clear();
                if (run.Watch != null)
                    foreach (string key in run.Watch.Keys)
                        if (engine.WritableType(key) is string type) run.Writable[key] = type;
                ApplyEdit(run,engine);
                bool hit = run.Breakpoints!.Contains(index);
                if (hit && run.Conditions.TryGetValue(index,out var condition))
                {
                    string? error = null;
                    var snapshot = run.Watch ?? new Dictionary<string,decimal>();
                    try { hit = condition.Matches(snapshot); }
                    catch (KeyNotFoundException ex) { hit = false; error = ex.Message; }
                    run.Evaluation = new { sequence = ++run.EvaluationId, index, condition = condition.Text, hit, error, snapshot };
                }
                if (!run.PauseNext && run.RunTo != index && !hit && run.PendingChanges.Count == 0) return;
                run.DataHits = run.PendingChanges.Values.ToArray();
                run.PendingChanges.Clear();
                run.RunTo = null;
                run.PauseNext = false;
                run.PauseId++;
                run.Barrier = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            }
            while (true)
            {
                Task wake;
                lock (gate)
                {
                    run.Stop.Token.ThrowIfCancellationRequested();
                    if (run.Barrier == null)
                    {
                        if (run.Redirect is int target)
                        {
                            engine.RedirectAtBoundary(target);
                            run.Trace("move",target,index);
                            run.Redirect = null;
                        }
                        return;
                    }
                    ApplyEdit(run,engine);
                    wake = Task.WhenAny(run.Barrier.Task,run.EditReady.Task);
                }
                await wake.WaitAsync(run.Stop.Token);
            }
        }

        private object Control(JsonObject args)
        {
            lock (gate)
            {
                if (latest is not Run run || run.Id != Need(args,"runId") || run.State != "running" ||
                    run.Stop.IsCancellationRequested || run.Breakpoints == null)
                    throw new ArgumentException("No matching active debug run.");
                string action = Need(args,"action");
                if (action == "breakpoints")
                {
                    var replacement = ReadBreakpoints(args, run.Visible,out var conditions,out var dataPoints);
                    run.DataPoints = dataPoints;
                    foreach (var key in run.PendingChanges.Keys.Where(k => !dataPoints.Contains(k)).ToArray())
                        run.PendingChanges.Remove(key);
                    run.Conditions = conditions;
                    run.Breakpoints.Clear();
                    run.Breakpoints.UnionWith(replacement);
                }
                else if (action == "pause")
                {
                    if (run.Barrier == null) run.PauseNext = true;
                }
                else
                {
                    if (run.Pending != null) throw new ArgumentException("Wait for pending edit.");
                    if (action is not ("continue" or "step" or "runTo" or "move") || run.Barrier == null ||
                        args["pauseId"] is not JsonValue value || !value.TryGetValue<int>(out var pauseId) || pauseId != run.PauseId)
                        throw new ArgumentException("Expected step, continue or runTo with the current pauseId.");
                    if (action == "runTo")
                    {
                        if (args["targetIndex"] is not JsonValue target || !target.TryGetValue<int>(out int index) ||
                            run.Current is not int current || Array.IndexOf(run.Visible,index) <= Array.IndexOf(run.Visible,current))
                            throw new ArgumentException("Choose a later visible step.");
                        run.RunTo = index;
                    }
                    if (action == "move")
                    {
                        if (Need(args,"profileRevision") != run.Revision || run.Moves >= 100 ||
                            args["targetIndex"] is not JsonValue destination || !destination.TryGetValue<int>(out int next) ||
                            !run.Visible.Contains(next) || next == run.Current)
                            throw new ArgumentException("Expected current revision and a different visible step in this scenario (100 moves maximum).");
                        run.Moves++;
                        run.Redirect = next;
                    }
                    run.PauseNext = action is "step" or "move";
                    var barrier = run.Barrier;
                    run.Barrier = null;
                    barrier.SetResult();
                }
                return Status(args,false);
            }
        }

        private object Status(JsonObject args, bool cancel)
        {
            lock (gate)
            {
                if (latest is not Run run || run.Id != Need(args, "runId")) throw new ArgumentException("Unknown run ID.");
                if (cancel && run.Task is { IsCompleted: false }) { run.UserCancelled = true; run.Stop.Cancel(); }
                return new { runId = run.Id, profileRevision = run.Revision,
                    coveragePlan = run.State == "running" ? null : new { indices = run.Visible, modified = run.Edited || run.Moves > 0 },
                    failure = run.State == "fail" ? run.Failure : null, history = run.History.ToArray(), moves = run.Moves, cleanupComplete = run.Task?.IsCompleted == true,
                    currentStepIndex = run.State == "running" ? run.Current : null,
                    writable = new Dictionary<string,string>(run.Writable), versions = new Dictionary<string,int>(run.Versions), pendingEdit = run.State == "running" ? run.Pending?.RequestId : null, lastEdit = run.LastEdit,
                    unappliedEdit = run.State == "running" ? null : run.Pending?.RequestId,
                    changes = run.Changes.ToArray(), watch = run.Watch, evaluation = run.Evaluation, conditions = run.Conditions.ToDictionary(p => p.Key,p => p.Value.Text),
                    dataPoints = run.DataPoints.Order().ToArray(), dataHits = run.Barrier == null ? null : run.DataHits,
                    breakpoints = run.Breakpoints?.Order().ToArray(), runTo = run.RunTo,
                    pauseId = run.PauseId, paused = run.State == "running" && run.Barrier != null && !run.Stop.IsCancellationRequested,
                    steps = run.Results.Select(pair => new { index = pair.Key, result = pair.Value }).ToArray(), priorRunId = run.PriorRunId, planFingerprint = run.PlanFingerprint, scenario = run.ScenarioId, state = cancel && run.Task is { IsCompleted: false } ? "cancelling" : run.State, exitCode = run.ExitCode,
                    output = Path.GetRelativePath(workspace.Root, Path.Combine(run.Folder, "result", "result.json")) };
            }
        }

        public async Task StopAsync()
        {
            Run? run;
            lock (gate) { run = latest; run?.Stop.Cancel(); }
            if (run?.Task is not null) await run.Task.ConfigureAwait(false);
        }
        public void Dispose() { latest?.Stop.Dispose(); }
    }
}
