using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;
using YamlDotNet.RepresentationModel;

namespace NexaTestBench.Core
{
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
        private const string Reference = "설정 YAML이 있는 폴더를 기준으로 한 참고 경로. 파일을 열거나 적용하지 않음";
        private const string NotImported = "TestBench에 없는 동작. 설정을 적용하지 않음";
        private const string Preserve = "고르지 않은 항목. 읽기만 하고 TestBench 설정으로 쓰지 않음";
        private const int MaxText = 1_048_576, MaxEvents = 25_000, MaxDepth = 32;
        private static readonly string[] PlcFields =
            new[]{"name","listenAddress","port","mapFile","ioConfigFile","ioDriverName","workflowFolder","enabled","writeInitValues","snapshotFile"};
        private static readonly string[] HsmsFields =
            new[]{"name","role","mode","address","port","deviceId","smdFile","autoReply","scenarioFolder","t3","t5","t6","t7","t8","linkTest","sendS1F13","enabled"};

        public static NativeConfigInspection Inspect(string emulatorYaml, string simulatorYaml, string deviceName, string linkName)
        {
            var inspect = new Inspector();
            return inspect.Read(emulatorYaml, simulatorYaml, deviceName, linkName);
        }

        /// <summary>Independent native configuration import. Offline draft only: no connection or artifact reads.</summary>
        public static NativeConfigInspection InspectSingle(string yaml, bool plc, string name)
            => new Inspector(import:true).Read(plc ? yaml : null, plc ? null : yaml, plc ? name : "", plc ? "" : name);

        public static IReadOnlyList<string> SourceNames(string yaml, bool plc)
            => new Inspector(import:true).Names(yaml, plc);

        private sealed class Inspector
        {
            private readonly bool _import;
            internal Inspector(bool import=false) => _import=import;
            private readonly List<NativeSetting> _settings = new();
            private readonly List<NativeConfigDiagnostic> _diagnostics = new();
            private bool Failed => _diagnostics.Any(d => d.Severity != NativeConfigSeverity.Warning);

            internal IReadOnlyList<string> Names(string yaml, bool plc)
            {
                string source=plc?PlcSource:SecsSource;
                var root=Parse(yaml,source);
                if(root is null) return Array.Empty<string>();
                var entries=Entries(root,source,plc?"devices":"secs",plc?"PLC":"SECS",plc?PlcFields:HsmsFields);
                return Failed?Array.Empty<string>():entries.Select(e=>e.Name).ToArray();
            }

            public NativeConfigInspection Read(string? emulator, string? simulator, string device, string link)
            {
                YamlMappingNode? plcRoot = emulator is null?null:Parse(emulator, PlcSource), secsRoot = simulator is null?null:Parse(simulator, SecsSource);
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
                    Problem("endpoint-port-collision", "selected endpoints", "고른 PLC와 SECS가 같은 포트를 사용함", NativeConfigSeverity.Blocker);
                if (Failed) (plc, hsms) = (null, null);
                var blockedPaths = _diagnostics.Where(d => d.Severity != NativeConfigSeverity.Warning)
                    .Select(d => d.Path).ToHashSet(StringComparer.Ordinal);
                var audited = _settings.Select(setting => blockedPaths.Contains(setting.Path)
                    ? setting with { Status = NativeSettingStatus.Invalid, Detail = "잘못된 값이라 사용하지 않음. 사유는 문제 목록에 표시" }
                    : setting).ToArray();
                return new(plc, hsms, Array.AsReadOnly(audited), Array.AsReadOnly(_diagnostics.ToArray()));
            }

            private sealed record Entry(YamlMappingNode Node, string Path, string Name);

            private Entry[] Entries(YamlMappingNode root, string source, string key, string fallback, string[] fields)
            {
                if (Get(root, key) is not YamlSequenceNode sequence)
                {
                    Problem("invalid-list", source + "." + key, "이름이 있는 항목의 목록 필요");
                    return Array.Empty<Entry>();
                }
                var entries = new List<Entry>();
                for (int i = 0; i < sequence.Children.Count; i++)
                {
                    string path = $"{source}.{key}[{i}]";
                    if (sequence.Children[i] is not YamlMappingNode node)
                    {
                        Problem("invalid-entry", path, "항목은 '이름: 값' 형식이어야 함");
                        continue;
                    }
                    Known(node, path, fields);
                    string name = Scalar(node, "name", path, fallback, required: true) ?? "";
                    if (name.Trim().Length == 0) Problem("invalid-name", path + ".name", "이름 필요");
                    if (key == "secs" && name.Any(c => c < ' ' || "<>:\"/\\|?*".Contains(c)))
                        Problem("invalid-name", path + ".name", "파일 이름에 쓸 수 없는 글자가 SECS 링크 이름에 있음");
                    entries.Add(new(node, path, name.Trim()));
                }
                foreach (var duplicate in entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
                    Problem("ambiguous-name", source + "." + key, "같은 이름이 둘 이상 있음 (대소문자와 앞뒤 공백은 구분하지 않음)");
                return entries.ToArray();
            }

            private Entry? Choose(Entry[] entries, string name, string path)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    Problem("selection-required", path, "PLC 장치나 SECS 링크의 이름 필요");
                    return null;
                }
                Entry[] matches = entries.Where(e => e.Name.Equals(name.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 1) return matches[0];
                Problem(matches.Length == 0 ? "selection-not-found" : "ambiguous-selection", path, "입력한 이름과 같은 항목이 정확히 하나 있어야 함");
                return null;
            }

            private NativePlcMapping Plc(Entry e, bool selected)
            {
                var n = e.Node;
                string p = e.Path;
                string address = Scalar(n,"listenAddress",p,"0.0.0.0",required:true) ?? "";
                if (!IPAddress.TryParse(address.Trim(), out _))
                    Problem("invalid-address", p + ".listenAddress", "PLC 대기 주소는 IP 주소여야 함");
                int port = Integer(n,"port",p,5000,0,65535);
                string map = Scalar(n,"mapFile",p,null,required:true) ?? "";
                if (string.IsNullOrWhiteSpace(map)) Problem("map-required",p+".mapFile","MAP 파일 경로 필요");
                string? io = Scalar(n,"ioConfigFile",p), driver = Scalar(n,"ioDriverName",p), snapshot = Scalar(n,"snapshotFile",p);
                string? rawWorkflow = Scalar(n,"workflowFolder",p,"workflows");
                string workflow = string.IsNullOrWhiteSpace(rawWorkflow) ? "workflows" : rawWorkflow!;
                bool enabled = Boolean(n,"enabled",p,true), init = Boolean(n,"writeInitValues",p,false);
                if (selected) Endpoint(address,port,enabled,p,"listenAddress");
                var mapped = NativeSettingStatus.MappedTransport;
                var reference = NativeSettingStatus.ReferenceOnly;
                var unsupported = NativeSettingStatus.Unsupported;
                Add(e,selected,"name",e.Name,mapped,"항목을 고를 때만 쓰는 이름");
                Add(e,selected,"listenAddress",address,mapped,"이 PC(127.0.0.1)만 가능");
                Add(e,selected,"port",Num(port),mapped,"정해진 포트만 가능. 빈 포트를 자동으로 고르지 않음");
                Add(e,selected,"enabled",Bool(enabled),mapped,"사용 안 함으로 둔 항목은 연결에 사용 불가");
                Add(e,selected,"mapFile",map,reference,Reference);
                Add(e,selected,"ioConfigFile",io,reference,Reference);
                Add(e,selected,"ioDriverName",driver,reference,"IOConfig 드라이버 선택은 적용하지 않음");
                Add(e,selected,"workflowFolder",workflow,reference,Reference);
                Add(e,selected,"writeInitValues",Bool(init),init?unsupported:NativeSettingStatus.ReadOnly,NotImported);
                Add(e,selected,"snapshotFile",snapshot,unsupported,Reference + ". 시작할 때 메모리 값을 되돌리는 동작은 지원하지 않음");
                // Native Emulator supports both binary and ASCII, with no selector in emulator.yaml.
                if (selected)
                {
                    _settings.Add(new(p+".runtimeProtocol","MC3E binary only",false,unsupported,
                        "에뮬레이터는 바이너리와 ASCII를 모두 받지만 TestBench는 바이너리 일괄 읽기와 쓰기만 지원함. 클라이언트가 실제로 쓰는 형식은 YAML로 알 수 없음"));
                    Warning("mc3e-subset",p,"TestBench의 MC 3E는 바이너리 일괄 읽기와 쓰기만 지원함. ASCII, MAP의 의미, 임의의 워크플로우 조건, 메모리 스냅샷과 초기값, 오류 주입은 재현하지 않음");
                }
                return new(e.Name,address,port,LinkRole.Listen,"mc3e",map,io,driver,workflow,init,snapshot);
            }

            private NativeHsmsMapping Hsms(Entry e, bool selected)
            {
                var n = e.Node;
                string p = e.Path;
                var native = new SecsSessionSettings();
                string role = Choice(n,"role",p,"equipment",new[]{"equipment","host"});
                string mode = Choice(n,"mode",p,"passive",new[]{"passive","active"});
                string address = Scalar(n,"address",p,native.Address,required:true) ?? "";
                if (string.IsNullOrWhiteSpace(address)) Problem("invalid-address",p+".address","SECS 주소 필요");
                int port = Integer(n,"port",p,native.Port,1,65535), id = Integer(n,"deviceId",p,native.DeviceId,0,SecsSessionSettings.MaxDeviceId);
                string? smd = Scalar(n,"smdFile",p), scenario = Scalar(n,"scenarioFolder",p);
                string auto = Choice(n,"autoReply",p,"all",new[]{"all","marked","off"});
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
                options.Add(new(LinkOptionNames.SecsRole,role,null));
                var mapped = NativeSettingStatus.MappedTransport;
                var reference = NativeSettingStatus.ReferenceOnly;
                var unsupported = NativeSettingStatus.Unsupported;
                Add(e,selected,"name",e.Name,mapped,"항목을 고를 때만 쓰는 이름");
                Add(e,selected,"role",role,mapped,"Host/Equipment 역할을 Active/Passive와 독립적으로 사용");
                Add(e,selected,"mode",mode,mapped,"역할이 맞을 때만 TestBench의 대기(Passive)나 접속(Active)으로 사용");
                Add(e,selected,"address",address,mapped,"이 PC(127.0.0.1)만 가능");
                Add(e,selected,"port",Num(port),mapped,"정해진 포트만 가능");
                Add(e,selected,"deviceId",Num(id),mapped,$"TestBench의 {LinkOptionNames.Session} 설정으로 사용");
                Add(e,selected,"enabled",Bool(enabled),mapped,"사용 안 함으로 둔 항목은 연결에 사용 불가");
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
                    Add(e,selected,field,Num(timer),mapped,"TestBench의 타이머(초)로 사용");
                    options.Add(new(field.ToUpperInvariant(),Num(timer),"초"));
                }
                // Native validator is the final compatibility gate; the per-field checks above retain
                // exact audit locations and the tighter TestBench literal-loopback policy.
                if (native.Problem() is string nativeProblem)
                    Problem("native-hsms-setting",p,nativeProblem);
                Add(e,selected,"smdFile",smd,reference,Reference);
                Add(e,selected,"scenarioFolder",scenario,reference,Reference);
                Add(e,selected,"autoReply",auto,unsupported,"TestBench는 S1F1과 S1F13에만 자동으로 응답하고 나머지는 프로필에 적은 응답을 사용함. 시뮬레이터의 자동 응답 설정은 재현하지 않음");
                Add(e,selected,"linkTest",Num(test),unsupported,"Linktest 주기는 끔을 포함해 TestBench에서 설정할 수 없음");
                Add(e,selected,"sendS1F13",Bool(first),unsupported,"TestBench는 상대를 먼저 기다린 뒤 S1F13으로 통신을 시작함. 먼저 보내는 설정은 반영하지 않음");
                if (selected)
                {
                    Endpoint(address,port,enabled,p,"address");
                    Warning("hsms-behavior-subset",p,"SMD와 시나리오는 참고로만 표시함. 자동 응답, Linktest 주기, 먼저 보내는 S1F13, 오류 동작은 가져오지 않음");
                }
                return new(e.Name,address,port,mode=="passive"?LinkRole.Listen:LinkRole.Dial,role,id,
                    Array.AsReadOnly(options.ToArray()),smd,scenario,auto,test,first);
            }

            private void Endpoint(string address,int port,bool enabled,string path,string addressField)
            {
                // Match the existing guarded MCP run's exact endpoint policy, not DNS resolution / broad loopback aliases.
                if (_import ? !(IPAddress.TryParse(address,out var literal) && literal.AddressFamily==System.Net.Sockets.AddressFamily.InterNetwork && literal.ToString()==address) : !string.Equals(address,"127.0.0.1",StringComparison.Ordinal))
                    Problem(_import?"endpoint-invalid-ipv4":"endpoint-not-literal-loopback",path+"."+addressField,_import?"Select a literal IPv4 address for import.":"주소가 127.0.0.1인 항목만 사용 가능",NativeConfigSeverity.Blocker);
                if (port < 1 || port > 65535)
                    Problem("endpoint-port-not-fixed",path+".port","1~65535 사이의 정해진 포트 필요",NativeConfigSeverity.Blocker);
                if (!enabled) Problem("selection-disabled",path+".enabled","고른 항목이 사용 안 함 상태",NativeConfigSeverity.Blocker);
            }

            private void RootSettings(YamlMappingNode root,string source,bool emulator)
            {
                Known(root,source,new string[]{emulator?"devices":"secs","logs","remote"});
                string logs = source+".logs", remote = source+".remote";
                if (Get(root,"logs") is { } logNode)
                {
                    if (logNode is not YamlMappingNode log) Problem("invalid-object",logs,"logs는 '이름: 값' 형식이어야 함");
                    else
                    {
                        Known(log,logs,emulator?new[]{"enabled","folder","keepDays","intervalRuns","reads"}: new[]{"enabled","folder","keepDays"});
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
                    if (remoteNode is not YamlMappingNode r) Problem("invalid-object",remote,"remote는 '이름: 값' 형식이어야 함");
                    else
                    {
                        Known(r,remote,new[]{"enabled","port","token"});
                        Global(r,remote,"enabled",Bool(Boolean(r,"enabled",remote,true)));
                        Global(r,remote,"port",Num(Integer(r,"port",remote,emulator?8790:8791,0,65535)));
                        string? token = Scalar(r,"token",remote);
                        if (token is not null && (token.Length<16 || token.Any(c=>c<=' '||c>'~')))
                            Problem("invalid-remote-token",remote+".token","원격 제어 토큰의 형식이 잘못됨. 내용은 표시하지 않음");
                        Global(r,remote,"token",token is null?null:"[redacted]");
                    }
                }
                else _settings.Add(new(remote,"disabled (native default)",false,NativeSettingStatus.ReadOnly,"켜 둔 원격 제어 없음"));
                Warning("global-settings-not-applied",source,"로그, 원격 제어, 실행 중 오류 주입과 제어, 스냅샷, 세션 정책은 TestBench에 없음");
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
                        Problem("unknown-native-key",path+"."+field,"알 수 없는 설정. 사용하지 않음");
                        _settings.Add(new(path+"."+field,"[unrecognized value withheld]",true,NativeSettingStatus.Invalid,"알 수 없는 설정이라 거절함. 모른 채 넘어가지 않음"));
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
                Problem("invalid-scalar",path+"."+field,"값 하나만 쓸 수 있음");
                return fallback;
            }

            private int Integer(YamlMappingNode n,string f,string p,int fallback,int min,int max)
            {
                string? raw=Scalar(n,f,p,Num(fallback),required:true);
                if (int.TryParse(raw,NumberStyles.None,CultureInfo.InvariantCulture,out int value) && value>=min && value<=max) return value;
                Problem("invalid-integer",p+"."+f,$"{min}~{max} 사이의 정수 필요");
                return fallback;
            }

            private bool Boolean(YamlMappingNode n,string f,string p,bool fallback)
            {
                string? raw=Scalar(n,f,p,Bool(fallback),required:true);
                if (bool.TryParse(raw,out bool value)) return value;
                Problem("invalid-boolean",p+"."+f,"true나 false 필요");
                return fallback;
            }

            private string Choice(YamlMappingNode n,string f,string p,string fallback,string[] choices)
            {
                string? text=Scalar(n,f,p,fallback,required:true)?.Trim().ToLowerInvariant();
                if (text is not null && choices.Contains(text,StringComparer.Ordinal)) return text;
                Problem("invalid-enum",p+"."+f,"다음 중 하나 필요: "+string.Join(", ",choices));
                return fallback;
            }

            private YamlMappingNode? Parse(string text,string source)
            {
                if (string.IsNullOrWhiteSpace(text)||text.Length>MaxText)
                {
                    Problem("yaml-size",source,"YAML이 비었거나 점검할 수 있는 크기를 넘음");
                    return null;
                }
                try
                {
                    // Bound depth and total nodes before constructing AST. Do not resolve aliases/anchors/tags.
                    var parser=new Parser(new StringReader(text));
                    int events=0,depth=0,documents=0;
                    while (parser.MoveNext())
                    {
                        if (++events>MaxEvents) { Problem("yaml-complexity",source,"YAML 항목 수가 점검 한도를 넘음"); return null; }
                        if (parser.Current is DocumentStart && ++documents>1) { Problem("yaml-document-count",source,"YAML 문서는 하나만 가능"); return null; }
                        if (parser.Current is AnchorAlias || parser.Current is NodeEvent node && (!node.Anchor.IsEmpty||!node.Tag.IsEmpty))
                        {
                            Problem("yaml-alias-tag",source,"YAML 별칭(*), 앵커(&), 태그(!)는 사용 불가");
                            return null;
                        }
                        if (parser.Current is MappingStart or SequenceStart)
                        {
                            if (++depth>MaxDepth) { Problem("yaml-complexity",source,"YAML의 단계 깊이가 점검 한도를 넘음"); return null; }
                        }
                        else if (parser.Current is MappingEnd or SequenceEnd) depth--;
                    }
                    var ast=new YamlStream();
                    ast.Load(new StringReader(text));
                    if (ast.Documents.Count==1 && ast.Documents[0].RootNode is YamlMappingNode root) return root;
                    Problem("yaml-root",source,"YAML의 맨 위는 '이름: 값' 형식이어야 함");
                }
                catch (YamlException error)
                {
                    // Parser messages may embed configuration secrets; report location only.
                    Problem("invalid-yaml",source,$"YAML 형식이 잘못되었거나 항목이 겹침 ({error.Start.Line}행 {error.Start.Column}열 근처)");
                }
                catch (ArgumentException)
                {
                    Problem("invalid-yaml",source,"YAML 형식이 잘못되었거나 항목이 겹침");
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
}
