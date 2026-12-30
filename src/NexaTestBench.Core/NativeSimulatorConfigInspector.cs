using System.Globalization;
using System.Net;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace NexaTestBench.Core;

public enum NativeSettingStatus { MappedTransport, ReferenceOnly, Unsupported, ReadOnly, Invalid }
public enum NativeConfigSeverity { Error, Blocker, Warning }
public sealed record NativeSetting(string Path, string? Value, bool Explicit, NativeSettingStatus Status, string Detail);
public sealed record NativeConfigDiagnostic(string Code, string Path, NativeConfigSeverity Severity, string Message);

/// <summary>Candidate only: native MAP/IOConfig/workflow/snapshot references are not loaded.</summary>
public sealed record NativePlcMapping(string Name, string Address, int Port, LinkRole Role, string Protocol,
    string MapFile, string? IoConfigFile, string? IoDriverName, string WorkflowFolder, bool WriteInitValues, string? SnapshotFile)
{
    public string Frame => "binary-3E";
}

/// <summary>Candidate only: role is the side TestBench replaces, not the client's role.</summary>
public sealed record NativeHsmsMapping(string Name, string Address, int Port, LinkRole Role, string EquipmentRole,
    int DeviceId, IReadOnlyList<LinkOption> Options, string? SmdFile, string? ScenarioFolder,
    string AutoReply, int LinkTest, bool SendS1F13);

public sealed record NativeConfigInspection(NativePlcMapping? Plc, NativeHsmsMapping? Hsms,
    IReadOnlyList<NativeSetting> Settings, IReadOnlyList<NativeConfigDiagnostic> Diagnostics)
{
    /// <summary>Only the selected connection endpoints/roles/options can be represented; not a runtime guarantee.</summary>
    public bool CanMapTransport => Plc is not null && Hsms is not null &&
        !Diagnostics.Any(d => d.Severity is NativeConfigSeverity.Error or NativeConfigSeverity.Blocker);
    public bool HasUnrepresentedBehavior => Settings.Any(s => s.Status is NativeSettingStatus.ReferenceOnly or NativeSettingStatus.Unsupported);
}

/// <summary>
/// Strict offline preflight for the native emulator.yaml and simulator.yaml. No disk access, path expansion,
/// environment lookup, network probing, configuration application or profile mutation occurs here.
/// </summary>
public static class NativeSimulatorConfigInspector
{
    private const string PlcSource = "emulator.yaml", SecsSource = "simulator.yaml";
    private const string Reference = "Reference only, relative to the supplied native YAML's own folder. Not opened or applied.";
    private const string NotImported = "Native behavior is not represented by TestBench; settings are not applied.";
    private const string Preserve = "Nonselected native source; read-only, not a TestBench setting.";
    private const int MaxText = 1_048_576, MaxEvents = 25_000, MaxDepth = 32;
    private static readonly string[] PlcFields =
        ["name","listenAddress","port","mapFile","ioConfigFile","ioDriverName","workflowFolder","enabled","writeInitValues","snapshotFile"];
    private static readonly string[] HsmsFields =
        ["name","role","mode","address","port","deviceId","smdFile","autoReply","scenarioFolder","t3","t5","t6","t7","t8","linkTest","sendS1F13","enabled"];

    public static NativeConfigInspection Inspect(string emulatorYaml, string simulatorYaml, string deviceName, string linkName)
    {
        var inspect = new Inspector();
        return inspect.Read(emulatorYaml, simulatorYaml, deviceName, linkName);
    }

    private sealed class Inspector
    {
        private readonly List<NativeSetting> _settings = [];
        private readonly List<NativeConfigDiagnostic> _diagnostics = [];
        private bool Failed => _diagnostics.Any(d => d.Severity != NativeConfigSeverity.Warning);

        public NativeConfigInspection Read(string emulator, string simulator, string device, string link)
        {
            YamlMappingNode? plcRoot = Parse(emulator, PlcSource), secsRoot = Parse(simulator, SecsSource);
            NativePlcMapping? plc = null;
            NativeHsmsMapping? hsms = null;
            if (plcRoot is not null)
            {
                var entries = Entries(plcRoot, PlcSource, "devices", "PLC", PlcFields);
                var selected = Choose(entries, device, PlcSource + ".devices");
                foreach (var entry in entries)
                {
                    var value = Plc(entry, entry == selected);
                    if (entry == selected) plc = value;
                }
                RootSettings(plcRoot, PlcSource, true);
            }
            if (secsRoot is not null)
            {
                var entries = Entries(secsRoot, SecsSource, "secs", "SECS", HsmsFields);
                var selected = Choose(entries, link, SecsSource + ".secs");
                foreach (var entry in entries)
                {
                    var value = Hsms(entry, entry == selected);
                    if (entry == selected) hsms = value;
                }
                RootSettings(secsRoot, SecsSource, false);
            }
            if (plc is not null && hsms is not null && plc.Port == hsms.Port)
                Problem("endpoint-port-collision", "selected endpoints", "Selected PLC listener and HSMS endpoint share a TCP port.", NativeConfigSeverity.Blocker);
            if (Failed) (plc, hsms) = (null, null);
            var blockedPaths = _diagnostics.Where(d => d.Severity != NativeConfigSeverity.Warning)
                .Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
            var audited = _settings.Select(setting => blockedPaths.Contains(setting.Path)
                ? setting with { Status = NativeSettingStatus.Invalid, Detail = "Rejected: see diagnostics. Value is not a valid applied setting." }
                : setting).ToArray();
            return new(plc, hsms, Array.AsReadOnly(audited), Array.AsReadOnly(_diagnostics.ToArray()));
        }

        private sealed record Entry(YamlMappingNode Node, string Path, string Name);

        private Entry[] Entries(YamlMappingNode root, string source, string key, string fallback, string[] fields)
        {
            if (Get(root, key) is not YamlSequenceNode sequence)
            {
                Problem("invalid-list", source + "." + key, "A sequence of named native entries is required.");
                return [];
            }
            var entries = new List<Entry>();
            for (int i = 0; i < sequence.Children.Count; i++)
            {
                string path = $"{source}.{key}[{i}]";
                if (sequence.Children[i] is not YamlMappingNode node)
                {
                    Problem("invalid-entry", path, "Native entry must be a mapping.");
                    continue;
                }
                Known(node, path, fields);
                string name = Scalar(node, "name", path, fallback, required: true) ?? "";
                if (name.Trim().Length == 0) Problem("invalid-name", path + ".name", "Name is required.");
                if (key == "secs" && name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c)))
                    Problem("invalid-name", path + ".name", "Native HSMS name cannot be used as a file name.");
                entries.Add(new(node, path, name.Trim()));
            }
            foreach (var duplicate in entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                Problem("ambiguous-name", source + "." + key, "Native names are duplicated ignoring case and surrounding whitespace.");
            return entries.ToArray();
        }

        private Entry? Choose(Entry[] entries, string name, string path)
        {
            if (string.IsNullOrWhiteSpace(name))
            {
                Problem("selection-required", path, "Select a device/link by name explicitly.");
                return null;
            }
            Entry[] matches = entries.Where(e => e.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
            if (matches.Length == 1) return matches[0];
            Problem(matches.Length == 0 ? "selection-not-found" : "ambiguous-selection", path, "Selected name must identify exactly one entry.");
            return null;
        }

        private NativePlcMapping Plc(Entry e, bool selected)
        {
            var n = e.Node;
            string p = e.Path;
            string address = Scalar(n,"listenAddress",p,"0.0.0.0",required:true) ?? "";
            if (!IPAddress.TryParse(address.Trim(), out _))
                Problem("invalid-address", p + ".listenAddress", "Native PLC listenAddress must be an IP address.");
            int port = Integer(n,"port",p,5000,0,65535);
            string map = Scalar(n,"mapFile",p,null,required:true) ?? "";
            if (string.IsNullOrWhiteSpace(map)) Problem("map-required",p+".mapFile","Native MAP reference is required.");
            string? io = Scalar(n,"ioConfigFile",p), driver = Scalar(n,"ioDriverName",p), snapshot = Scalar(n,"snapshotFile",p);
            string? rawWorkflow = Scalar(n,"workflowFolder",p,"workflows");
            string workflow = string.IsNullOrWhiteSpace(rawWorkflow) ? "workflows" : rawWorkflow;
            bool enabled = Boolean(n,"enabled",p,true), init = Boolean(n,"writeInitValues",p,false);
            if (selected) Endpoint(address,port,enabled,p,"listenAddress");
            var mapped = NativeSettingStatus.MappedTransport;
            var reference = NativeSettingStatus.ReferenceOnly;
            var unsupported = NativeSettingStatus.Unsupported;
            Add(e,selected,"name",e.Name,mapped,"Identifier for explicit selection only.");
            Add(e,selected,"listenAddress",address,mapped,"Literal loopback required.");
            Add(e,selected,"port",Num(port),mapped,"Fixed port; no ephemeral port selection.");
            Add(e,selected,"enabled",Bool(enabled),mapped,"Disabled source cannot map to an active replacement.");
            Add(e,selected,"mapFile",map,reference,Reference);
            Add(e,selected,"ioConfigFile",io,reference,Reference);
            Add(e,selected,"ioDriverName",driver,reference,"Native IOConfig selection is not applied.");
            Add(e,selected,"workflowFolder",workflow,reference,Reference);
            Add(e,selected,"writeInitValues",Bool(init),init?unsupported:NativeSettingStatus.ReadOnly,NotImported);
            Add(e,selected,"snapshotFile",snapshot,unsupported,Reference + " Native startup memory restoration is unsupported.");
            // Native Emulator supports both binary and ASCII, with no selector in emulator.yaml.
            if (selected)
            {
                _settings.Add(new(p+".runtimeProtocol","MC3E binary only",false,unsupported,
                    "Native Emulator accepts binary and ASCII; TestBench supports binary batch read/write only. Actual client framing cannot be inferred from YAML."));
                Warning("mc3e-subset",p,"MC3E mapping is binary batch read/write only; native ASCII, MAP semantics, arbitrary workflow triggers, memory snapshot/initialization, and fault injection are not reproduced.");
            }
            return new(e.Name,address,port,LinkRole.Listen,"mc3e",map,io,driver,workflow,init,snapshot);
        }

        private NativeHsmsMapping Hsms(Entry e, bool selected)
        {
            var n = e.Node;
            string p = e.Path;
            var native = new SecsSessionSettings();
            string role = Choice(n,"role",p,"equipment",["equipment","host"]);
            string mode = Choice(n,"mode",p,"passive",["passive","active"]);
            string address = Scalar(n,"address",p,native.Address,required:true) ?? "";
            if (string.IsNullOrWhiteSpace(address)) Problem("invalid-address",p+".address","Native HSMS address is required.");
            int port = Integer(n,"port",p,native.Port,1,65535), id = Integer(n,"deviceId",p,native.DeviceId,0,SecsSessionSettings.MaxDeviceId);
            string? smd = Scalar(n,"smdFile",p), scenario = Scalar(n,"scenarioFolder",p);
            string auto = Choice(n,"autoReply",p,"all",["all","marked","off"]);
            bool enabled = Boolean(n,"enabled",p,true), first = Boolean(n,"sendS1F13",p,native.SendS1F13);
            int test = Integer(n,"linkTest",p,native.LinkTest,0,SecsSessionSettings.MaxTimerSeconds);
            native.Role = role == "equipment" ? EquipmentRole.Equipment : EquipmentRole.Host;
            native.Mode = mode == "passive" ? ConnectionMode.Passive : ConnectionMode.Active;
            native.Address = address;
            native.Port = port;
            native.DeviceId = (ushort)id;
            native.LinkTest = test;
            native.SendS1F13 = first;
            var options = new List<LinkOption> { new(LinkOptionNames.Session,Num(id),null) };
            var mapped = NativeSettingStatus.MappedTransport;
            var reference = NativeSettingStatus.ReferenceOnly;
            var unsupported = NativeSettingStatus.Unsupported;
            Add(e,selected,"name",e.Name,mapped,"Identifier for explicit selection only.");
            Add(e,selected,"role",role,mapped,"TestBench uses HSMS passive=equipment identity, active=host identity.");
            Add(e,selected,"mode",mode,mapped,"Maps to TestBench Listen/Dial only with matching role.");
            Add(e,selected,"address",address,mapped,"Literal loopback required.");
            Add(e,selected,"port",Num(port),mapped,"Fixed port.");
            Add(e,selected,"deviceId",Num(id),mapped,$"Maps to {LinkOptionNames.Session}.");
            Add(e,selected,"enabled",Bool(enabled),mapped,"Disabled source cannot map to an active replacement.");
            foreach (var (field, fallback) in new[] { ("t3",native.T3),("t5",native.T5),("t6",native.T6),("t7",native.T7),("t8",native.T8) })
            {
                int timer = Integer(n,field,p,fallback,1,SecsSessionSettings.MaxTimerSeconds);
                switch (field)
                {
                    case "t3": native.T3 = timer; break;
                    case "t5": native.T5 = timer; break;
                    case "t6": native.T6 = timer; break;
                    case "t7": native.T7 = timer; break;
                    case "t8": native.T8 = timer; break;
                }
                Add(e,selected,field,Num(timer),mapped,"Maps to TestBench timer in seconds.");
                options.Add(new(field.ToUpperInvariant(),Num(timer),"초"));
            }
            // Native validator is the final compatibility gate; the per-field checks above retain
            // exact audit locations and the tighter TestBench literal-loopback policy.
            if (native.Problem() is string nativeProblem)
                Problem("native-hsms-setting",p,nativeProblem);
            Add(e,selected,"smdFile",smd,reference,Reference);
            Add(e,selected,"scenarioFolder",scenario,reference,Reference);
            Add(e,selected,"autoReply",auto,unsupported,"TestBench only automatically handles S1F1/S1F13 and uses profile-defined replies; native autoReply policy is not reproduced.");
            Add(e,selected,"linkTest",Num(test),unsupported,"Native interval (including disabled) is not a TestBench configuration option.");
            Add(e,selected,"sendS1F13",Bool(first),unsupported,"TestBench uses its own communication establishment (peer-first wait and S1F13); native send-first switch not represented.");
            if (selected)
            {
                Endpoint(address,port,enabled,p,"address");
                if ((role == "equipment") != (mode == "passive"))
                    Problem("hsms-role-mode-unsupported",p,"Native role and active/passive are independent; TestBench's handshake identity ties passive to equipment and active to host.",NativeConfigSeverity.Blocker);
                Warning("hsms-behavior-subset",p,"SMD definitions and native scenario execution are references only. Native automatic replies, link-test scheduling, send-first S1F13 and fault behavior are not imported.");
            }
            return new(e.Name,address,port,mode=="passive"?LinkRole.Listen:LinkRole.Dial,role,id,
                Array.AsReadOnly(options.ToArray()),smd,scenario,auto,test,first);
        }

        private void Endpoint(string address,int port,bool enabled,string path,string addressField)
        {
            // Match the existing guarded MCP run's exact endpoint policy, not DNS resolution / broad loopback aliases.
            if (!string.Equals(address,"127.0.0.1",StringComparison.Ordinal))
                Problem("endpoint-not-literal-loopback",path+"."+addressField,"Only literal 127.0.0.1 is eligible for offline transport mapping.",NativeConfigSeverity.Blocker);
            if (port < 1 || port > 65535)
                Problem("endpoint-port-not-fixed",path+".port","Selected endpoint requires fixed port 1–65535.",NativeConfigSeverity.Blocker);
            if (!enabled) Problem("selection-disabled",path+".enabled","Selected native entry is disabled.",NativeConfigSeverity.Blocker);
        }

        private void RootSettings(YamlMappingNode root,string source,bool emulator)
        {
            Known(root,source,[emulator?"devices":"secs","logs","remote"]);
            string logs = source+".logs", remote = source+".remote";
            if (Get(root,"logs") is { } logNode)
            {
                if (logNode is not YamlMappingNode log) Problem("invalid-object",logs,"logs must be a mapping.");
                else
                {
                    Known(log,logs,emulator?["enabled","folder","keepDays","intervalRuns","reads"]: ["enabled","folder","keepDays"]);
                    Global(log,logs,"enabled",Bool(Boolean(log,"enabled",logs,true)));
                    Global(log,logs,"folder",Scalar(log,"folder",logs));
                    Global(log,logs,"keepDays",Num(Integer(log,"keepDays",logs,14,0,3650)));
                    if (emulator)
                    {
                        Global(log,logs,"intervalRuns",Bool(Boolean(log,"intervalRuns",logs,false)));
                        Global(log,logs,"reads",Bool(Boolean(log,"reads",logs,false)));
                    }
                }
            }
            else _settings.Add(new(logs,"native default logging",false,NativeSettingStatus.Unsupported,NotImported));
            if (Get(root,"remote") is { } remoteNode)
            {
                if (remoteNode is not YamlMappingNode r) Problem("invalid-object",remote,"remote must be a mapping.");
                else
                {
                    Known(r,remote,["enabled","port","token"]);
                    Global(r,remote,"enabled",Bool(Boolean(r,"enabled",remote,true)));
                    Global(r,remote,"port",Num(Integer(r,"port",remote,emulator?8790:8791,0,65535)));
                    string? token = Scalar(r,"token",remote);
                    if (token is not null && (token.Length<16 || token.Any(c=>c<=' '||c>'~')))
                        Problem("invalid-remote-token",remote+".token","Native remote token format is invalid; contents withheld.");
                    Global(r,remote,"token",token is null?null:"[redacted]");
                }
            }
            else _settings.Add(new(remote,"disabled (native default)",false,NativeSettingStatus.ReadOnly,"No native remote endpoint is enabled."));
            Warning("global-settings-not-applied",source,"Native logs, remote HTTP APIs, runtime fault injection/control, snapshots and session policies are not embedded in TestBench.");
        }

        private void Global(YamlMappingNode node,string path,string field,string? value) =>
            _settings.Add(new(path+"."+field,value,Get(node,field) is not null,NativeSettingStatus.Unsupported,NotImported));

        private void Add(Entry e,bool selected,string field,string? value,NativeSettingStatus status,string detail)
        {
            _settings.Add(new(e.Path+"."+field,value,Get(e.Node,field)is not null,
                selected?status:NativeSettingStatus.ReadOnly,selected?detail:Preserve));
        }

        private static YamlNode? Get(YamlMappingNode node,string key) =>
            node.Children.TryGetValue(new YamlScalarNode(key),out YamlNode? result)?result:null;

        private void Known(YamlMappingNode node,string path,string[] allowed)
        {
            foreach (var pair in node.Children)
            {
                if (pair.Key is not YamlScalarNode { Value: { } key } || !allowed.Contains(key,StringComparer.Ordinal))
                {
                    string field=pair.Key is YamlScalarNode {Value:{ } name}?name:"<non-scalar-key>";
                    Problem("unknown-native-key",path+"."+field,"Unrecognized native setting; no mapping attempted.");
                    _settings.Add(new(path+"."+field,"[unrecognized value withheld]",true,NativeSettingStatus.Invalid,"Unknown setting rejected, not silently ignored."));
                }
            }
        }

        private string? Scalar(YamlMappingNode node,string field,string path,string? fallback=null,bool required=false)
        {
            YamlNode? value=Get(node,field);
            if (value is null) return fallback;
            if (value is YamlScalarNode scalar)
            {
                bool isNull=scalar.Style==ScalarStyle.Plain && (string.IsNullOrEmpty(scalar.Value)||scalar.Value is "~"||string.Equals(scalar.Value,"null",StringComparison.OrdinalIgnoreCase));
                if (!isNull && scalar.Value is { } text) return text;
                if (!required) return null;
            }
            Problem("invalid-scalar",path+"."+field,"Expected a scalar value.");
            return fallback;
        }

        private int Integer(YamlMappingNode n,string f,string p,int fallback,int min,int max)
        {
            string? raw=Scalar(n,f,p,Num(fallback),required:true);
            if (int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out int value) && value>=min && value<=max) return value;
            Problem("invalid-integer",p+"."+f,$"Expected integer in range {min}–{max}.");
            return fallback;
        }

        private bool Boolean(YamlMappingNode n,string f,string p,bool fallback)
        {
            string? raw=Scalar(n,f,p,Bool(fallback),required:true);
            if (bool.TryParse(raw,out bool value)) return value;
            Problem("invalid-boolean",p+"."+f,"Expected true or false.");
            return fallback;
        }

        private string Choice(YamlMappingNode n,string f,string p,string fallback,string[] choices)
        {
            string? text=Scalar(n,f,p,fallback,required:true)?.Trim().ToLowerInvariant();
            if (text is not null && choices.Contains(text,StringComparer.Ordinal)) return text;
            Problem("invalid-enum",p+"."+f,"Expected one of: "+string.Join(", ",choices)+".");
            return fallback;
        }

        private YamlMappingNode? Parse(string text,string source)
        {
            if (string.IsNullOrWhiteSpace(text)||text.Length>MaxText)
            {
                Problem("yaml-size",source,"Supply nonempty YAML text within the inspection limit.");
                return null;
            }
            try
            {
                // Bound depth and total nodes before constructing AST. Do not resolve aliases/anchors/tags.
                var parser=new Parser(new StringReader(text));
                int events=0,depth=0,documents=0;
                while (parser.MoveNext())
                {
                    if (++events>MaxEvents) { Problem("yaml-complexity",source,"YAML event count exceeds inspection limit."); return null; }
                    if (parser.Current is DocumentStart && ++documents>1) { Problem("yaml-document-count",source,"Exactly one YAML document is allowed."); return null; }
                    if (parser.Current is AnchorAlias || parser.Current is NodeEvent node && (!node.Anchor.IsEmpty||!node.Tag.IsEmpty))
                    {
                        Problem("yaml-alias-tag",source,"YAML aliases, anchors and explicit tags are not accepted.");
                        return null;
                    }
                    if (parser.Current is MappingStart or SequenceStart)
                    {
                        if (++depth>MaxDepth) { Problem("yaml-complexity",source,"YAML nesting exceeds inspection limit."); return null; }
                    }
                    else if (parser.Current is MappingEnd or SequenceEnd) depth--;
                }
                var ast=new YamlStream();
                ast.Load(new StringReader(text));
                if (ast.Documents.Count==1 && ast.Documents[0].RootNode is YamlMappingNode root) return root;
                Problem("yaml-root",source,"Expected a single native YAML mapping document.");
            }
            catch (YamlException error)
            {
                // Parser messages may embed configuration secrets; report location only.
                Problem("invalid-yaml",source,$"Malformed or duplicate YAML entry near line {error.Start.Line}, column {error.Start.Column}.");
            }
            catch (ArgumentException)
            {
                Problem("invalid-yaml",source,"Malformed or duplicate YAML entry.");
            }
            return null;
        }

        private void Problem(string code,string path,string text,NativeConfigSeverity severity=NativeConfigSeverity.Error) =>
            _diagnostics.Add(new(code,path,severity,text));
        private void Warning(string code,string path,string text)=>Problem(code,path,text,NativeConfigSeverity.Warning);
        private static string Num(int value)=>value.ToString(CultureInfo.InvariantCulture);
        private static string Bool(bool value)=>value?"true":"false";
    }
}
