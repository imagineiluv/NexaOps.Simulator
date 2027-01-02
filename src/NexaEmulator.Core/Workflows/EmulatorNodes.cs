using NexaOps.Common.Labels;
using NexaOps.Common.Tcp;
using NexaEmulator.Configuration;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaFramework.Workflow.Definitions;
using NexaFramework.Workflow.Nodes;
using NexaFramework.Workflow.Runtime;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaOps.Common;

namespace NexaEmulator.Workflows
{
    public enum NodePropertyKind
    {
        /// <summary>글자(JSON 문자열로 저장).</summary>
        Text,
        /// <summary>0 이상의 정수(JSON 숫자로 저장).</summary>
        Integer,
        /// <summary>비교 연산자(eq, ne, gt, ge, lt, le).</summary>
        Operator,
        /// <summary>조건 묶기(all 모두, any 하나라도). 비우면 all.</summary>
        Match,
        /// <summary>태그(블록 이름이나 IOName). 글자처럼 저장하고, 편집 화면이 고르는 목록을 보인다.</summary>
        Tag,
        /// <summary>블록의 항목. 어느 태그 칸의 항목인지는 <see cref="NodePropertyInfo.TagProperty"/>.</summary>
        Item,
        /// <summary>함께 볼 조건 목록(<see cref="ConditionList"/>).</summary>
        Conditions,
        /// <summary>쓸 값 목록(<see cref="WriteList"/>). 한 줄에 하나.</summary>
        Writes,
        /// <summary>변수로 읽을 값 목록(<see cref="ReadList"/>). 한 줄에 하나.</summary>
        Reads,
        /// <summary>부르기 전에 정할 변수 목록(<see cref="ArgumentList"/>). 한 줄에 하나.</summary>
        Args,
        /// <summary>기다릴 값의 범위(now 지금 값부터, written 클라이언트가 새로 쓴 값만). 비우면 now.</summary>
        Freshness,
    }

    /// <summary>노드 속성 하나의 설명. 편집 화면이 이것으로 입력 칸을 만든다.</summary>
    public sealed class NodePropertyInfo
    {
        public NodePropertyInfo(string name, string displayName, NodePropertyKind kind, bool required, string? defaultValue = null, string? tagProperty = null)
        {
            TagProperty = tagProperty;
            Name = name;
            DisplayName = displayName;
            Kind = kind;
            Required = required;
            DefaultValue = defaultValue;
        }

        public string Name { get; }

        public string DisplayName { get; }

        public NodePropertyKind Kind { get; }

        public bool Required { get; }

        public string? DefaultValue { get; }

        /// <summary>쓰거나 비교할 값을 적는 칸인지. 자리표시와 계산식을 쓸 수 있고, 파일에는 글자·숫자·참거짓이 모두 올 수 있다.</summary>
        public bool IsValue => Kind == NodePropertyKind.Text && ValueNames.Contains(Name);

        private static readonly HashSet<string> ValueNames = new HashSet<string>(StringComparer.Ordinal)
        {
            "value", ValueStep.By, ValueStep.Min, ValueStep.Max, "on", "off", "from", "to", "case1", "case2", "case3", "case4"
        };

        /// <summary>항목 속성이면 그 항목이 든 블록을 적는 속성 이름(item → tag, fromItem → fromTag).</summary>
        public string? TagProperty { get; }
    }

    /// <summary>에뮬레이터가 제공하는 노드 종류 하나.</summary>
    public sealed class NodeTypeInfo
    {
        public NodeTypeInfo(string typeId, string displayName, string description, Type implementation, string[] outputPorts, NodePropertyInfo[] properties)
        {
            TypeId = typeId;
            DisplayName = displayName;
            Description = description;
            Implementation = implementation;
            OutputPorts = outputPorts;
            Properties = properties;
        }

        public string TypeId { get; }

        public string DisplayName { get; }

        public string Description { get; }

        public Type Implementation { get; }

        /// <summary>출력 포트. 입력 포트는 모두 "in" 하나다.</summary>
        public IReadOnlyList<string> OutputPorts { get; }

        public IReadOnlyList<NodePropertyInfo> Properties { get; }

        public override string ToString() => DisplayName + " (" + TypeId + ")";
    }

    /// <summary>에뮬레이터 노드 목록과 NexaFramework.Workflow 노드 카탈로그.</summary>
    public static class EmulatorNodeTypes
    {
        public const string InputPort = "in";

        private static readonly NodePropertyInfo Tag = new NodePropertyInfo("tag", "태그(블록)", NodePropertyKind.Tag, true);
        private static readonly NodePropertyInfo Item = new NodePropertyInfo("item", "항목(하나뿐이면 비워도 됨)", NodePropertyKind.Item, false, null, "tag");
        private static readonly NodePropertyInfo Op = new NodePropertyInfo("op", "비교", NodePropertyKind.Operator, true, "eq");
        private static readonly NodePropertyInfo Value = new NodePropertyInfo("value", "값({태그.항목}은 그 값)", NodePropertyKind.Text, true);
        private static readonly NodePropertyInfo Also = new NodePropertyInfo("also", "함께 볼 조건(;로 나눔. 예: EQ_STATUS.MODE = 1; EQ_SIGNAL.READY ≠ 0)", NodePropertyKind.Conditions, false);
        private static readonly NodePropertyInfo Match = new NodePropertyInfo("match", "조건 묶기(모두 또는 하나라도)", NodePropertyKind.Match, false);
        private static readonly NodePropertyInfo VariableName = new NodePropertyInfo("name", "변수 이름(예: count. {$count}로 사용)", NodePropertyKind.Text, true);
        private static readonly NodePropertyInfo Args = new NodePropertyInfo("args", "넘길 값(부르기 전에 정할 변수, 한 줄에 하나. 예: port = 02)", NodePropertyKind.Args, false);

        private static readonly NodePropertyInfo By = new NodePropertyInfo(ValueStep.By, "더할 수(빼기는 -1)", NodePropertyKind.Text, false, "1");
        private static readonly NodePropertyInfo StepMin = new NodePropertyInfo(ValueStep.Min, "처음 값(최대를 넘으면 돌아갈 값, 비우면 0)", NodePropertyKind.Text, false);

        private static readonly NodePropertyInfo Workflow = new NodePropertyInfo("workflow", "부를 워크플로우(id나 이름)", NodePropertyKind.Text, true);

        public static IReadOnlyList<NodeTypeInfo> All { get; } = new[]
        {
            new NodeTypeInfo("plc.write", "값 쓰기", "항목에 값 쓰기. 항목을 비우면 블록 전체에 쉼표로 이은 값을 항목 순서대로 쓰기. 값을 비우면 빈 글자 쓰기(글자 항목 지우기). " +
                "여러 항목은 \"쓸 값 목록\"에 한 줄씩 입력. 블록마다 한 번에, 입력한 순서대로 쓰기. 데이터를 먼저, 요청·완료 비트는 마지막에 입력. " +
                "값에 넣은 {태그.항목}은 그 항목의 지금 값, {태그.항목+1}은 1을 더한 값. {태그.항목+1%}는 항목 폭을 넘으면 0부터 다시(65535+1은 0). 중괄호 글자는 {{ }}.",
                typeof(PlcWriteNode), new[] { "out" },
                new[] { new NodePropertyInfo("tag", "태그(블록)", NodePropertyKind.Tag, false), new NodePropertyInfo("item", "항목(비우면 블록 전체)", NodePropertyKind.Item, false, null, "tag"),
                    new NodePropertyInfo("value", "값(비우면 빈 글자, {태그.항목}은 그 값)", NodePropertyKind.Text, false),
                    new NodePropertyInfo("writes", "쓸 값 목록(한 줄에 하나. 예: LOT_START_REPLY.RESULT = 1. 태그를 정했으면 RESULT = 1)", NodePropertyKind.Writes, false) }),
            new NodeTypeInfo("plc.wait", "값 기다리기", "항목 값이 조건을 만족할 때까지 대기. 시간이 지나면 timeout 포트로 나감. " +
                "함께 볼 조건이 있으면 그 조건들과 묶어서(모두 또는 하나라도) 같은 순간에 만족할 때까지 대기. " +
                "인정할 값이 written이면 실행을 시작한 뒤 클라이언트가 새로 쓴 값만 차례대로 인정(이미 들어 있던 같은 값은 무시, 함께 볼 조건과 같이 쓸 수 없음).",
                typeof(PlcWaitNode), new[] { "matched", "timeout" },
                new[] { Tag, Item, Op, Value, new NodePropertyInfo("timeoutMs", "제한 시간(ms)", NodePropertyKind.Integer, true, "5000"), Also, Match,
                    new NodePropertyInfo("accept", "인정할 값(지금 값부터 또는 새로 쓴 값만)", NodePropertyKind.Freshness, false) }),
            new NodeTypeInfo("plc.check", "값 확인", "항목 값을 한 번 보고 조건에 따라 true 또는 false 포트로 나감. " +
                "함께 볼 조건이 있으면 그 조건들과 묶어서(모두 또는 하나라도) 확인.",
                typeof(PlcCheckNode), new[] { "true", "false" },
                new[] { Tag, Item, Op, Value, Also, Match }),
            new NodeTypeInfo("plc.copy", "값 복사", "읽을 항목의 지금 값을 쓸 항목에 그대로 쓰기. 클라이언트가 쓴 ID를 다른 항목으로 되돌려 줄 때 사용.",
                typeof(PlcCopyNode), new[] { "out" },
                new[]
                {
                    new NodePropertyInfo("fromTag", "읽을 태그", NodePropertyKind.Tag, true),
                    new NodePropertyInfo("fromItem", "읽을 항목(하나뿐이면 비워도 됨)", NodePropertyKind.Item, false, null, "fromTag"),
                    new NodePropertyInfo("tag", "쓸 태그", NodePropertyKind.Tag, true),
                    new NodePropertyInfo("item", "쓸 항목(하나뿐이면 비워도 됨)", NodePropertyKind.Item, false, null, "tag"),
                }),
            new NodeTypeInfo("plc.add", "값 증가(++)", "항목의 지금 값에 더할 수(기본 1)를 더해 그 항목에 쓰기. 빼기는 -1. " +
                "최대를 넘으면 처음 값부터 다시(1~999 순번), 최대를 비우면 정수 항목은 폭을 넘을 때 0부터 다시(65535 다음은 0). " +
                "0007 같은 글자 순번은 자리를 맞춰 0008. 정수(I·SI)와 글자(A) 항목만 가능. 다음 실행에도 이어서 셀 값에 사용.",
                typeof(PlcAddNode), new[] { "out" },
                new[] { Tag, Item, By, StepMin, new NodePropertyInfo(ValueStep.Max, "최대(비우면 항목 폭까지)", NodePropertyKind.Text, false) }),
            new NodeTypeInfo("plc.toggle", "비트 반전", "항목이 0이면 1, 0이 아니면 0 쓰기. 살아 있음 신호처럼 켰다 껐다 할 때 간격 트리거와 함께 사용. 비트 하나나 정수(I·SI) 항목만 가능.",
                typeof(PlcToggleNode), new[] { "out" },
                new[] { Tag, Item }),
            new NodeTypeInfo("plc.pulse", "펄스", "켤 값을 쓰고, 정한 시간이 지나면 끌 값을 쓴 뒤 다음으로 나감. 실행을 멈춰도 끌 값을 쓰므로 켜진 채 남지 않음.",
                typeof(PlcPulseNode), new[] { "out" },
                new[] { Tag, Item, new NodePropertyInfo("on", "켤 값(비우면 1)", NodePropertyKind.Text, false, "1"), new NodePropertyInfo("ms", "켜 둘 시간(ms)", NodePropertyKind.Integer, true, "500"),
                    new NodePropertyInfo("off", "끌 값(비우면 0)", NodePropertyKind.Text, false, "0") }),
            new NodeTypeInfo("plc.ramp", "서서히 변경", "정수(I·SI) 항목의 값을 목표 값까지 정한 시간 동안 조금씩 바꾸기. 온도·압력·수량이 오르내리는 모습 흉내. 목표 값을 쓰면 다음으로 나감.",
                typeof(PlcRampNode), new[] { "out" },
                new[] { Tag, Item, new NodePropertyInfo("from", "시작 값(비우면 지금 값)", NodePropertyKind.Text, false), new NodePropertyInfo("to", "목표 값({태그.항목}은 그 값)", NodePropertyKind.Text, true),
                    new NodePropertyInfo("ms", "걸리는 시간(ms)", NodePropertyKind.Integer, true, "5000"), new NodePropertyInfo("stepMs", "쓰는 간격(ms)", NodePropertyKind.Integer, true, "500") }),
            new NodeTypeInfo("plc.read", "값 읽기", "항목 여러 개의 지금 값을 실행 변수에 넣기. 한 줄에 하나씩 변수 = 태그.항목, 블록 전체는 앞글_ = 태그.*로 입력" +
                "(req_ = LOT_START_REQ.* → {$req_LOT_ID}, {$req_QTY}). 같은 블록의 값은 한 번에 읽은 같은 순간의 값. 뒤에서 {$변수}나 조건 $변수 = 값으로 사용.",
                typeof(PlcReadNode), new[] { "out" },
                new[] { new NodePropertyInfo("reads", "읽을 값 목록(한 줄에 하나. 예: lot = LOT_START_REQ.LOT_ID)", NodePropertyKind.Reads, true) }),
            new NodeTypeInfo("label.print", "Label print", "Parse one framed ZPL job; no implicit ACK.", typeof(LabelPrintNode), new[]{"out"}, Array.Empty<NodePropertyInfo>()),
            new NodeTypeInfo("label.read", "Label reader", "Match configured trigger and reply from the station FIFO.", typeof(LabelReadNode), new[]{"out"}, Array.Empty<NodePropertyInfo>()),
            new NodeTypeInfo("tcp.reply", "TCP Reply", "Send one framed text or HEX payload to the originating session.",
                typeof(TcpReplyNode), new[] { "out" },
                new[] { new NodePropertyInfo("value", "Payload", NodePropertyKind.Text, false),
                    new NodePropertyInfo("format", "text or hex", NodePropertyKind.Text, false, "text") }),
            new NodeTypeInfo("tcp.disconnect", "TCP Disconnect", "Close the originating TCP session; do not redirect.",
                typeof(TcpDisconnectNode), new[] { "out" }, Array.Empty<NodePropertyInfo>()),
            new NodeTypeInfo("delay", "기다리기", "정한 시간만큼 대기. 최대 시간을 적으면 그 사이의 무작위 시간만큼 대기(장비마다 다른 응답 시간 흉내).",
                typeof(DelayNode), new[] { "out" },
                new[] { new NodePropertyInfo("ms", "시간(ms)", NodePropertyKind.Integer, true, "500"),
                    new NodePropertyInfo("maxMs", "최대 시간(ms, 적으면 무작위)", NodePropertyKind.Integer, false) }),
            new NodeTypeInfo("log", "기록", "진행 기록에 글 남기기.",
                typeof(LogNode), new[] { "out" },
                new[] { new NodePropertyInfo("message", "내용({태그.항목}은 그 값, {$변수}는 변수 값)", NodePropertyKind.Text, true) }),
            new NodeTypeInfo("var.set", "변수 정하기", "실행 변수에 값 넣기. 값에 넣은 {태그.항목}·{$변수}·{$변수+1}은 그 값으로 바뀜. " +
                "변수는 이 실행과 이 실행이 부른 워크플로우에서 {$이름}으로, 조건에서는 $이름 = 값으로 사용.",
                typeof(VarSetNode), new[] { "out" },
                new[] { VariableName, new NodePropertyInfo("value", "값({$변수+1}도 가능)", NodePropertyKind.Text, false) }),
            new NodeTypeInfo("var.add", "변수 증가(++)", "실행 변수의 지금 값에 더할 수(기본 1)를 더하기. 빼기는 -1. 아직 없는 변수는 0부터. " +
                "최대를 넘으면 처음 값부터 다시. 변수는 실행이 끝나면 사라지므로 다음 실행에도 이어서 셀 값은 \"값 증가(++)\" 사용.",
                typeof(VarAddNode), new[] { "out" },
                new[] { VariableName, By, StepMin, new NodePropertyInfo(ValueStep.Max, "최대(비우면 제한 없음)", NodePropertyKind.Text, false) }),
            new NodeTypeInfo("var.random", "무작위 수", "최소~최대(둘 다 포함) 사이의 정수 하나를 골라 변수에 넣기.",
                typeof(VarRandomNode), new[] { "out" },
                new[] { VariableName, new NodePropertyInfo("min", "최소", NodePropertyKind.Integer, true, "1"), new NodePropertyInfo("max", "최대", NodePropertyKind.Integer, true, "100") }),
            new NodeTypeInfo("var.check", "변수 확인", "변수 값을 한 번 보고 조건에 따라 true 또는 false 포트로 나감. 수끼리는 수로 비교.",
                typeof(VarCheckNode), new[] { "true", "false" },
                new[] { VariableName, Op, new NodePropertyInfo("value", "값({태그.항목}·{$변수}는 그 값)", NodePropertyKind.Text, true) }),
            new NodeTypeInfo("flow.chance", "확률 갈림", "정한 확률(%)로 yes, 아니면 no 포트로 나감. 가끔 나는 알람·불량 흉내.",
                typeof(FlowChanceNode), new[] { "yes", "no" },
                new[] { new NodePropertyInfo("percent", "yes로 갈 확률(0~100%)", NodePropertyKind.Integer, true, "50") }),
            new NodeTypeInfo("flow.switch", "여러 갈래", "값을 보고 맞는 첫 경우의 포트(case1~case4)로 나감. 맞는 것이 없으면 else. " +
                "경우에는 값 하나, 쉼표로 나눈 여러 값(1,3,5), 수의 범위(10~20) 입력. 비운 경우는 건너뜀.",
                typeof(FlowSwitchNode), FlowSwitchNode.Cases.Concat(new[] { "else" }).ToArray(),
                new[] { new NodePropertyInfo("value", "볼 값(예: {EQ_STATUS.MODE}, {$count})", NodePropertyKind.Text, true) }
                    .Concat(FlowSwitchNode.Cases.Select((name, i) => new NodePropertyInfo(name, "경우 " + (i + 1) + "(예: 1 또는 1,3 또는 10~20)", NodePropertyKind.Text, i == 0))).ToArray()),
            new NodeTypeInfo("flow.call", "워크플로우 호출", "같은 장치의 다른 워크플로우(id나 이름)를 실행하고 끝날 때까지 대기. 성공하면 out, 아니면 failed. " +
                "부른 워크플로우는 이 실행의 변수를 같이 사용(트리거·정지와 관계없이 실행). 호출은 " + WorkflowEngine.MaxCallDepth + "단계까지.",
                typeof(FlowCallNode), new[] { "out", "failed" },
                new[] { Workflow, Args }),
            new NodeTypeInfo("flow.repeat", "반복", "다른 워크플로우를 정한 횟수만큼(또는 조건이 참인 동안) 차례로 부르기. 연결선은 되돌아갈 수 없으므로 반복할 부분은 따로 두기. " +
                "차례(1부터)는 변수에 저장. \"돌 값\"이 있으면 횟수 대신 그 값들을 차례로 변수에 저장(포트 01, 02를 돌 때). 다 돌면 done, 한 번이라도 실패하면 failed.",
                typeof(FlowRepeatNode), new[] { "done", "failed" },
                new[]
                {
                    Workflow,
                    new NodePropertyInfo("count", "횟수(0이면 조건이 참인 동안, 최대 " + FlowRepeatNode.MaxIterations + "번)", NodePropertyKind.Integer, false, "3"),
                    new NodePropertyInfo("items", "돌 값(쉼표로 나눔. 예: 01,02,03. 입력하면 횟수 무시)", NodePropertyKind.Text, false),
                    new NodePropertyInfo("while", "돌 때마다 먼저 볼 조건(;로 나눔. 예: $index <= 10; EQ_STATUS.MODE = 1)", NodePropertyKind.Conditions, false),
                    Match,
                    new NodePropertyInfo("index", "차례나 돌 값을 넣을 변수(비우면 index)", NodePropertyKind.Text, false),
                    Args,
                }),
        };

        private static readonly Lazy<INodeCatalog> LazyCatalog = new Lazy<INodeCatalog>(BuildCatalog);

        public static INodeCatalog Catalog => LazyCatalog.Value;

        public static NodeTypeInfo? Find(string? typeId) =>
            All.FirstOrDefault(t => string.Equals(t.TypeId, typeId, StringComparison.Ordinal));

        private static INodeCatalog BuildCatalog()
        {
            var builder = new NodeCatalogBuilder();
            foreach (var type in All)
            {
                var ports = new List<NodePortDescriptor> { new NodePortDescriptor(InputPort, PortDirection.Input, "입력", null) };
                ports.AddRange(type.OutputPorts.Select(p => new NodePortDescriptor(p, PortDirection.Output, p, null)));
                builder.Add(new NodeDescriptor(type.TypeId, type.Implementation, ports, Schema(type)));
            }

            return builder.Build();
        }

        private static JsonElement Schema(NodeTypeInfo type) => JsonValues.Build(w =>
        {
            w.WriteStartObject();
            w.WriteString("type", "object");
            w.WritePropertyName("properties");
            w.WriteStartObject();
            foreach (var property in type.Properties)
            {
                w.WritePropertyName(property.Name);
                w.WriteStartObject();
                switch (property.Kind)
                {
                    case NodePropertyKind.Integer:
                        w.WriteString("type", "integer");
                        w.WriteNumber("minimum", 0);
                        break;
                    case NodePropertyKind.Operator:
                        w.WritePropertyName("enum");
                        w.WriteStartArray();
                        foreach (var op in Condition.Operators) w.WriteStringValue(op);
                        w.WriteEndArray();
                        break;
                    case NodePropertyKind.Match:
                        w.WritePropertyName("enum");
                        w.WriteStartArray();
                        foreach (var match in ConditionList.Matches) w.WriteStringValue(match);
                        w.WriteEndArray();
                        break;
                    case NodePropertyKind.Freshness:
                        w.WritePropertyName("enum");
                        w.WriteStartArray();
                        foreach (var accept in ClientWriteJournal.Accepts) w.WriteStringValue(accept);
                        w.WriteEndArray();
                        break;
                    default:
                        // 값 칸은 글자·숫자·참거짓을 모두 받는다.
                        if (!property.IsValue) w.WriteString("type", "string");
                        break;
                }

                w.WriteEndObject();
            }

            w.WriteEndObject();
            w.WritePropertyName("required");
            w.WriteStartArray();
            foreach (var property in type.Properties.Where(p => p.Required)) w.WriteStringValue(property.Name);
            w.WriteEndArray();
            w.WriteBoolean("additionalProperties", false);
            w.WriteEndObject();
        });
    }

    /// <summary>실행 하나의 정보. 노드가 장치에 접근하고 진행을 알리는 통로.</summary>
    /// <summary>
    /// 맨 위 실행 하나가 쓴 단계(노드 실행) 수. 부른 워크플로우까지 함께 센다.
    /// 반복 횟수와 호출 깊이를 따로 막아도 겹치면 곱해져 끝나지 않으므로 전체를 막는다.
    /// </summary>
    internal sealed class RunSteps
    {
        private readonly int _limit;
        private int _used;

        public RunSteps(int limit) => _limit = limit;

        public bool Exceeded => Volatile.Read(ref _used) > _limit;

        /// <summary>한 단계를 쓴다. 상한을 넘으면 던진다.</summary>
        public void Use()
        {
            // 넘은 뒤에는 더 세지 않는다(넘친 수가 돌아가지 않게).
            if (!Exceeded) Interlocked.Increment(ref _used);
            ThrowIfExceeded();
        }

        public void ThrowIfExceeded()
        {
            if (Exceeded)
                throw new InvalidOperationException("한 실행에서 노드를 " + _limit.ToString(CultureInfo.InvariantCulture) + "번 넘게 실행해 멈춤(부른 워크플로우 포함). 반복이 겹치거나 끝나지 않는지 확인 필요.");
        }
    }

    internal sealed class RunContext
    {
        internal WorkflowDebugSession? DebugSession { get; set; }
        internal RunContext? Parent { get; set; }
        private readonly Action<RunEvent> _sink;

        public RunContext(int runId, string workflowId, string workflowName, PlcDevice? device, Action<RunEvent> sink,
            ConcurrentDictionary<string, string>? variables = null, int depth = 0, Func<string, RunContext, CancellationToken, Task<RunSummary>>? call = null, string lane = "", RunSteps? steps = null, ClientWriteJournal? writes = null, string? deviceName = null, TcpEvent? tcpEvent = null, TcpEventHost? tcpHost = null, System.Text.Encoding? tcpEncoding = null, Action<TcpWorkflowTrace>? tcpTrace = null, LabelStationEngine? label=null, string? labelRole=null)
        {
            WritesOrNull = writes ?? (device == null ? null : new ClientWriteJournal(device));
            DeviceName = deviceName ?? device?.Name ?? throw new ArgumentNullException(nameof(deviceName));
            TcpEvent = tcpEvent; TcpHost = tcpHost; TcpEncoding = tcpEncoding; TcpTrace = tcpTrace; Label=label; LabelRole=labelRole;
            RunId = runId;
            WorkflowId = workflowId;
            WorkflowName = workflowName;
            DeviceOrNull = device;
            _sink = sink;
            Variables = variables ?? RunVariables.Create();
            Depth = depth;
            Call = call;
            Lane = lane;
            Steps = steps ?? new RunSteps(WorkflowEngine.DefaultMaxRunSteps);
        }

        /// <summary>이 실행을 시작한 뒤의 클라이언트 쓰기. 부른 워크플로우와 같이 쓴다.</summary>
        public ClientWriteJournal? WritesOrNull { get; }
        public ClientWriteJournal Writes => WritesOrNull ?? throw new InvalidOperationException("PLC journal unavailable in TCP workflow.");

        /// <summary>맨 위 실행부터 부른 실행까지 같이 쓰는 단계 수.</summary>
        public RunSteps Steps { get; }

        /// <summary>실행 변수. 부른 워크플로우와 같이 쓴다.</summary>
        public NexaFramework.Workflow.Compilation.CompiledWorkflow? NextSegment { get; set; }
        public CancellationTokenSource? SegmentStop { get; set; }
        public ConcurrentDictionary<string, string> Variables { get; }

        /// <summary>호출 깊이(맨 위 실행은 0).</summary>
        public int Depth { get; }

        /// <summary>다른 워크플로우를 부른다(엔진이 넣는다).</summary>
        public Func<string, RunContext, CancellationToken, Task<RunSummary>>? Call { get; }

        /// <summary>트리거 태그의 변수에 들어간 값(<c>port=02</c>). 없으면 빈 글.</summary>
        public string Lane { get; }

        public int RunId { get; }

        public string WorkflowId { get; }

        public string WorkflowName { get; }

        public PlcDevice? DeviceOrNull { get; }
        public PlcDevice Device => DeviceOrNull ?? throw new InvalidOperationException("PLC context unavailable in TCP workflow.");
        public string DeviceName { get; }
        public TcpEvent? TcpEvent { get; }
        public LabelStationEngine? Label {get;}
        public string? LabelRole {get;}
        public TcpEventHost? TcpHost { get; }
        public System.Text.Encoding? TcpEncoding { get; }
        public Action<TcpWorkflowTrace>? TcpTrace { get; }

        public void Emit(RunEventKind kind, string? nodeId, string? status, string message, IReadOnlyList<ResolvedName>? names = null) =>
            _sink(new RunEvent(RunId, DeviceName, WorkflowId, WorkflowName, kind, nodeId, status, message, DateTimeOffset.Now, names, Lane));
    }

    internal sealed class EmulatorScopeFactory : IWorkflowRunScopeFactory
    {
        private readonly RunContext _run;

        public EmulatorScopeFactory(RunContext run)
        {
            _run = run;
        }

        public IWorkflowRunScope CreateScope() => new Scope(_run);

        private sealed class Scope : IWorkflowRunScope
        {
            private readonly RunContext _run;

            public Scope(RunContext run)
            {
                _run = run;
            }

            public IWorkflowNode Create(NodeActivationMetadata activation)
            {
                var type = activation.ImplementationType;
                if (type == typeof(PlcWriteNode)) return new PlcWriteNode(_run);
                if (type == typeof(PlcWaitNode)) return new PlcWaitNode(_run);
                if (type == typeof(PlcCheckNode)) return new PlcCheckNode(_run);
                if (type == typeof(PlcCopyNode)) return new PlcCopyNode(_run);
                if (type == typeof(PlcReadNode)) return new PlcReadNode(_run);
                if (type == typeof(LabelPrintNode)) return new LabelPrintNode(_run);
                if (type == typeof(LabelReadNode)) return new LabelReadNode(_run);
                if (type == typeof(TcpReplyNode)) return new TcpReplyNode(_run);
                if (type == typeof(TcpDisconnectNode)) return new TcpDisconnectNode(_run);
                if (type == typeof(DelayNode)) return new DelayNode(_run);
                if (type == typeof(LogNode)) return new LogNode(_run);
                if (type == typeof(VarSetNode)) return new VarSetNode(_run);
                if (type == typeof(VarAddNode)) return new VarAddNode(_run);
                if (type == typeof(PlcAddNode)) return new PlcAddNode(_run);
                if (type == typeof(PlcToggleNode)) return new PlcToggleNode(_run);
                if (type == typeof(PlcPulseNode)) return new PlcPulseNode(_run);
                if (type == typeof(PlcRampNode)) return new PlcRampNode(_run);
                if (type == typeof(FlowSwitchNode)) return new FlowSwitchNode(_run);
                if (type == typeof(VarRandomNode)) return new VarRandomNode(_run);
                if (type == typeof(VarCheckNode)) return new VarCheckNode(_run);
                if (type == typeof(FlowChanceNode)) return new FlowChanceNode(_run);
                if (type == typeof(FlowCallNode)) return new FlowCallNode(_run);
                if (type == typeof(FlowRepeatNode)) return new FlowRepeatNode(_run);
                throw new InvalidOperationException("에뮬레이터가 만들 수 없는 노드 형식: " + type);
            }

            public ValueTask DisposeAsync() => default;
        }
    }

    /// <summary>시작·끝을 진행 기록에 남기고, 예외를 노드 실패로 바꾼다.</summary>
    internal abstract class EmulatorNode : IWorkflowNode
    {
        protected EmulatorNode(RunContext run)
        {
            Run = run;
        }

        protected RunContext Run { get; }

        public async ValueTask<WorkflowNodeResult> ExecuteAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            if (Run.DebugSession!=null) await Run.DebugSession.BeforeAsync(Run,context.NodeId,cancellationToken).ConfigureAwait(false);
            Run.Emit(RunEventKind.NodeStarted, context.NodeId, null, context.NodeTypeId);
            try
            {
                Run.Steps.Use();
                var (port, message) = await ExecuteCoreAsync(context, cancellationToken).ConfigureAwait(false);
                Run.DebugSession?.RecordOutput(Run, context.NodeId, port ?? "out");
                Run.Emit(RunEventKind.NodeFinished, context.NodeId, port ?? "out", message + ShownNames(), Resolved);
                return port is null
                    ? new WorkflowNodeResult(WorkflowNodeStatus.Succeeded)
                    : new WorkflowNodeResult(WorkflowNodeStatus.Succeeded, null, new[] { port });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Run.Emit(RunEventKind.NodeFinished, context.NodeId, "취소", "실행이 취소됨");
                throw;
            }
            catch (Exception ex)
            {
                Run.Emit(RunEventKind.NodeFinished, context.NodeId, "실패", ErrorText.Of(ex), Resolved);
                Run.DebugSession?.RecordFailure(Run,context.NodeId,ErrorText.Of(ex));
                return WorkflowNodeResult.Failed(ErrorText.Of(ex));
            }
        }

        /// <summary>고른 출력 포트(출력이 하나뿐이면 null)와 기록할 글.</summary>
        protected abstract Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken);

        protected static string Text(WorkflowNodeContext context, string name, string? fallback = null)
        {
            if (context.Properties.TryGetValue(name, out var value)) return Condition.ToText(value);
            if (fallback != null) return fallback;
            throw new InvalidOperationException("노드 " + context.NodeId + "에 속성 '" + name + "' 없음.");
        }

        protected static string? OptionalText(WorkflowNodeContext context, string name)
        {
            if (!context.Properties.TryGetValue(name, out var value)) return null;
            var text = Condition.ToText(value);
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        /// <summary>값 글의 자리표시({태그.항목}, {태그.항목+1})를 지금 값으로 바꾼다(<see cref="ValueTemplate"/>).</summary>
        protected string Expand(string text) => ValueTemplate.Expand(text, Run.DeviceOrNull, Run.Variables, Resolved);

        /// <summary>태그·항목 이름의 변수를 푼다(<see cref="NameTemplate"/>). 풀린 이름이 장치에 없으면 실패한다.</summary>
        protected (string Tag, string? Item) Names(string tag, string? item) => NameTemplate.Expand(tag, item, Run.Device.Catalog, Run.Variables, Resolved);

        /// <summary>값 증가 노드의 더할 수·처음 값·최대.</summary>
        protected ValueStep Step(WorkflowNodeContext context) =>
            ValueStep.Parse(Expand(OptionalText(context, ValueStep.By) ?? string.Empty), Expand(OptionalText(context, ValueStep.Min) ?? string.Empty),
                Expand(OptionalText(context, ValueStep.Max) ?? string.Empty));

        /// <summary>이 노드가 이름 안의 변수를 푼 것(진행 기록에 붙인다).</summary>
        protected List<ResolvedName> Resolved { get; } = new List<ResolvedName>();

        /// <summary>풀어 쓴 이름의 원래 글. 값의 자리표시는 값의 원래 글에 이미 있다(<see cref="Shown"/>).</summary>
        private string ShownNames()
        {
            var templates = Resolved.Where(n => !n.InValue).Select(n => n.Template).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return templates.Count == 0 ? string.Empty : " (이름: " + string.Join(", ", templates) + ")";
        }

        /// <summary>기록에 쓸 값. 자리표시를 바꿨으면 원래 글을 괄호에 붙인다.</summary>
        protected static string Shown(string value, string template) =>
            (value.Length == 0 ? "(빈 값)" : value) + (value == template ? string.Empty : " (" + template + ")");

        /// <summary>기록에 쓸 "태그.항목"(항목을 비웠으면 태그만).</summary>
        protected static string Target(string tag, string? item) => item is null ? tag : tag + "." + item;

        protected static int Integer(WorkflowNodeContext context, string name)
        {
            var text = Text(context, name);
            if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) || value < 0)
                throw new InvalidOperationException("노드 " + context.NodeId + "의 " + name + " '" + text + "' 사용 불가. 0 이상의 정수 필요.");
            return value;
        }
    }

    internal sealed class PlcWriteNode : EmulatorNode
    {
        public PlcWriteNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var tag = OptionalText(context, "tag");
            var item = OptionalText(context, "item");
            var template = OptionalText(context, "value") ?? string.Empty;
            var writes = OptionalText(context, "writes");
            if (writes != null)
                return Task.FromResult<(string?, string)>((null, WriteList.Write(Run.Device, tag, WriteList.Combine(tag, item, template, writes), Run.Variables, Resolved)));
            if (tag is null) throw new InvalidOperationException("쓸 태그나 쓸 값 목록 없음.");
            (tag, item) = Names(tag, item);
            var value = Expand(template);
            var shown = Shown(value, template);
            var block = Run.Device.RequireBlock(tag);
            if (item is null)
            {
                Run.Device.WriteBlock(block, value);
                return Task.FromResult<(string?, string)>((null, block.Name + " ← " + shown));
            }

            Run.Device.WriteItem(block, PlcDevice.RequireItem(block, item), value);
            return Task.FromResult<(string?, string)>((null, tag + "." + item + " ← " + shown));
        }
    }

    internal sealed class PlcCheckNode : EmulatorNode
    {
        public PlcCheckNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (tag, item) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var op = Text(context, "op", "eq");
            var expected = Expand(Text(context, "value"));
            var also = OptionalText(context, "also");
            if (also != null)
            {
                var match = OptionalText(context, "match");
                var conditions = new List<TagCondition> { new TagCondition(tag, item, op, expected) };
                conditions.AddRange(ConditionList.Expand(ConditionList.Parse(also), Run.Device, Run.Variables, Resolved));
                var (all, text) = ConditionList.Evaluate(conditions, match, Run.Device, Run.Variables);
                return Task.FromResult<(string?, string)>((all ? "true" : "false",
                    text + " → " + ConditionList.DescribeMatch(match) + " " + (all ? "참" : "거짓")));
            }

            var actual = Run.Device.ReadItem(tag, item);
            var result = Condition.Evaluate(actual, op, expected);
            return Task.FromResult<(string?, string)>((result ? "true" : "false",
                Target(tag, item) + " = " + actual + " (" + Condition.Describe(op, expected) + " → " + (result ? "참" : "거짓") + ")"));
        }
    }

    internal sealed class PlcCopyNode : EmulatorNode
    {
        public PlcCopyNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (fromTag, fromItem) = Names(Text(context, "fromTag"), OptionalText(context, "fromItem"));
            var (tag, item) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var device = Run.Device;
            var source = device.RequireBlock(fromTag);
            var block = device.RequireBlock(tag);

            // 같은 모양(표현·점수·배율)끼리는 워드를 그대로 옮긴다. 글자로 옮기면 DBL의 "4464.10"처럼 다시 쓸 때 바뀌는 값이 있다.
            var value = device.CopyItem(source, PlcDevice.RequireItem(source, fromItem), block, PlcDevice.RequireItem(block, item));
            return Task.FromResult<(string?, string)>((null, Target(tag, item) + " ← " + Target(fromTag, fromItem) + " (" + value + ")"));
        }
    }

    internal sealed class PlcWaitNode : EmulatorNode
    {
        public PlcWaitNode(RunContext run) : base(run)
        {
        }

        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (tag, itemName) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var op = Text(context, "op", "eq");
            var expected = Expand(Text(context, "value")); // 기다리기 시작할 때 한 번 바꾼다
            var timeout = Integer(context, "timeoutMs");
            var device = Run.Device;
            var block = device.RequireBlock(tag);
            var item = PlcDevice.RequireItem(block, itemName);
            Condition.Normalize(op);

            // 함께 볼 조건이 있으면 그 블록들도 지켜보고, 묶은 조건이 같은 순간에 맞을 때 끝낸다.
            var also = OptionalText(context, "also");
            if (ClientWriteJournal.OnlyWritten(OptionalText(context, "accept")))
            {
                if (also != null) throw new InvalidOperationException(ClientWriteJournal.AlsoProblem);
                var taken = await Run.Writes.WaitAsync(block, item, actual => Condition.Evaluate(actual, op, expected), timeout, cancellationToken).ConfigureAwait(false);
                var written = Target(tag, itemName) + " " + Condition.Describe(op, expected);
                return taken != null
                    ? ("matched", written + " (클라이언트가 쓴 값 " + taken + ")")
                    : ("timeout", written + " 를 클라이언트가 " + timeout + "ms 동안 새로 쓰지 않음(지금 값 " + device.ReadItem(block, item) + ").");
            }

            if (also != null) return await WaitAllAsync(tag, itemName, op, expected, also, OptionalText(context, "match"), timeout, cancellationToken).ConfigureAwait(false);

            var matched = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check()
            {
                try
                {
                    var actual = device.ReadItem(block, item);
                    if (Condition.Evaluate(actual, op, expected)) matched.TrySetResult(actual);
                }
                catch (Exception ex)
                {
                    matched.TrySetException(ex);
                }
            }

            EventHandler<BlockWrittenEventArgs> handler = (s, e) =>
            {
                if (ReferenceEquals(e.Block, block)) Check();
            };

            device.BlockWritten += handler;
            try
            {
                Check();
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var delay = Task.Delay(timeout, timer.Token);
                var done = await Task.WhenAny(matched.Task, delay).ConfigureAwait(false);
                timer.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                var condition = Target(tag, itemName) + " " + Condition.Describe(op, expected);
                if (done == matched.Task) return ("matched", condition + " (값 " + await matched.Task.ConfigureAwait(false) + ")");
                return ("timeout", condition + " 를 " + timeout + "ms 동안 기다렸지만 오지 않음(지금 값 " + device.ReadItem(block, item) + ").");
            }
            finally
            {
                device.BlockWritten -= handler;
            }
        }

        private async Task<(string? Port, string Message)> WaitAllAsync(string tag, string? item, string op, string expected, string also, string? match, int timeout,
            CancellationToken cancellationToken)
        {
            var device = Run.Device;
            var conditions = new List<TagCondition> { new TagCondition(tag, item, op, expected) };
            conditions.AddRange(ConditionList.Expand(ConditionList.Parse(also), device, Run.Variables, Resolved)); // 기다리기 시작할 때 한 번 바꾼다
            foreach (var condition in conditions.Where(c => !ValueTemplate.IsVariable(c.Tag))) PlcDevice.RequireItem(device.RequireBlock(condition.Tag), condition.Item);
            var blocks = ConditionList.Blocks(conditions, device.Catalog);
            var joined = ConditionList.DescribeMatch(match);

            var matched = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check()
            {
                try
                {
                    var (result, text) = ConditionList.Evaluate(conditions, match, device, Run.Variables);
                    if (result) matched.TrySetResult(text);
                }
                catch (Exception ex)
                {
                    matched.TrySetException(ex);
                }
            }

            EventHandler<BlockWrittenEventArgs> handler = (s, e) =>
            {
                if (blocks.Contains(e.Block)) Check();
            };

            device.BlockWritten += handler;
            try
            {
                Check();
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var delay = Task.Delay(timeout, timer.Token);
                var done = await Task.WhenAny(matched.Task, delay).ConfigureAwait(false);
                timer.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                if (done == matched.Task) return ("matched", await matched.Task.ConfigureAwait(false) + " → " + joined + " 참");
                return ("timeout", "조건(" + joined + ")을 " + timeout + "ms 동안 기다렸지만 오지 않음. 지금: " + ConditionList.Evaluate(conditions, match, device, Run.Variables).Text);
            }
            finally
            {
                device.BlockWritten -= handler;
            }
        }
    }

    internal sealed class DelayNode : EmulatorNode
    {
        public DelayNode(RunContext run) : base(run)
        {
        }

        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var ms = Integer(context, "ms");
            if (OptionalText(context, "maxMs") is null)
            {
                await Task.Delay(ms, cancellationToken).ConfigureAwait(false);
                return (null, ms + "ms");
            }

            var max = Integer(context, "maxMs");
            if (max < ms) throw new InvalidOperationException("노드 " + context.NodeId + "의 최대 시간 " + max + "ms가 시간 " + ms + "ms보다 짧음.");
            var chosen = WorkflowRandom.Next(ms, max);
            await Task.Delay(chosen, cancellationToken).ConfigureAwait(false);
            return (null, chosen + "ms (" + ms + "~" + max + "ms 중)");
        }
    }

    internal sealed class LogNode : EmulatorNode
    {
        public LogNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken) =>
            Task.FromResult<(string?, string)>((null, Expand(Text(context, "message"))));
    }

    /// <summary>무작위 수·확률 갈림이 쓰는 수. 시험이 바꾼다.</summary>
    internal static class WorkflowRandom
    {
        private static readonly Random Shared = new Random();

        private static readonly AsyncLocal<Func<int, int, int>?> Custom = new AsyncLocal<Func<int, int, int>?>();

        /// <summary>min 이상 max 이하를 주는 함수. 넣은 비동기 흐름(그 흐름이 돌린 실행)에서만 쓴다. null이면 공유 <see cref="Random"/>.</summary>
        internal static Func<int, int, int>? Override
        {
            get => Custom.Value;
            set => Custom.Value = value;
        }

        public static int Next(int min, int max)
        {
            var custom = Override;
            if (custom != null) return custom(min, max);
            lock (Shared) return (int)(min + (long)Math.Floor(Shared.NextDouble() * ((long)max - min + 1)));
        }
    }

    internal sealed class PlcReadNode : EmulatorNode
    {
        public PlcReadNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken) =>
            Task.FromResult<(string?, string)>((null, ReadList.Read(Run.Device, ReadList.Parse(Text(context, "reads")), Run.Variables, Resolved)));
    }

    internal sealed class VarSetNode : EmulatorNode
    {
        public VarSetNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var name = RunVariables.RequireName(Text(context, "name"), "노드 " + context.NodeId);
            var template = Text(context, "value", string.Empty);
            var value = Expand(template);
            Run.Variables[name] = value;
            return Task.FromResult<(string?, string)>((null, "$" + name + " = " + Shown(value, template)));
        }
    }

    internal sealed class PlcAddNode : EmulatorNode
    {
        public PlcAddNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (tag, itemName) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var step = Step(context);
            var device = Run.Device;
            var block = device.RequireBlock(tag);
            var item = PlcDevice.RequireItem(block, itemName);
            if (!ValueStep.Supports(item)) throw new InvalidOperationException(tag + "." + item.Name + ": 정수(I·SI)나 글자(A) 항목이 아니라 증가 불가.");
            var shown = string.Empty;
            var value = device.UpdateItem(block, item, current =>
            {
                string next;
                (next, shown) = step.Next(current, ValueTemplate.RangeOf(block, item));
                return next;
            });
            return Task.FromResult<(string?, string)>((null, tag + "." + item.Name + " ← " + value + " (" + shown + ")"));
        }
    }

    internal sealed class PlcToggleNode : EmulatorNode
    {
        public PlcToggleNode(RunContext run) : base(run)
        {
        }

        /// <summary>0과 1만 쓰면 되는 항목인지: 한 점 비트나 정수.</summary>
        public static bool Supports(PlcItem item) =>
            item.Representation == ItemRepresentation.BIT ? item.Points == 1 : item.Representation == ItemRepresentation.I || item.Representation == ItemRepresentation.SI;

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (tag, itemName) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var block = Run.Device.RequireBlock(tag);
            var item = PlcDevice.RequireItem(block, itemName);
            if (!Supports(item)) throw new InvalidOperationException(tag + "." + item.Name + ": 비트 하나나 정수(I·SI) 항목이 아니라 반전 불가.");
            var before = string.Empty;
            var value = Run.Device.UpdateItem(block, item, current =>
            {
                before = current;
                return Condition.Evaluate(current, "eq", "0") ? "1" : "0";
            });
            return Task.FromResult<(string?, string)>((null, tag + "." + item.Name + " ← " + value + " (" + before + " 반전)"));
        }
    }

    internal sealed class PlcPulseNode : EmulatorNode
    {
        public PlcPulseNode(RunContext run) : base(run)
        {
        }

        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (tag, itemName) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var block = Run.Device.RequireBlock(tag);
            var item = PlcDevice.RequireItem(block, itemName);
            var on = Expand(OptionalText(context, "on") ?? "1");
            var off = Expand(OptionalText(context, "off") ?? "0");
            var ms = Integer(context, "ms");

            // 끌 값이 틀렸으면 켜기 전에 알린다.
            PlcDevice.CheckValue(block, item, off);
            Run.Device.WriteItem(block, item, on);
            try
            {
                await Task.Delay(ms, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Run.Device.WriteItem(block, item, off);
            }

            return (null, tag + "." + item.Name + " ← " + on + ", " + ms + "ms 뒤 " + off);
        }
    }

    internal sealed class PlcRampNode : EmulatorNode
    {
        public PlcRampNode(RunContext run) : base(run)
        {
        }

        public static bool Supports(PlcItem item) => item.Representation == ItemRepresentation.I || item.Representation == ItemRepresentation.SI;

        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var (tag, itemName) = Names(Text(context, "tag"), OptionalText(context, "item"));
            var device = Run.Device;
            var block = device.RequireBlock(tag);
            var item = PlcDevice.RequireItem(block, itemName);
            if (!Supports(item)) throw new InvalidOperationException(tag + "." + item.Name + ": 정수(I·SI) 항목이 아니라 서서히 변경 불가.");
            var from = OptionalText(context, "from") is string start ? Number(Expand(start), "시작 값") : Number(device.ReadItem(block, item), "지금 값");
            var to = Number(Expand(Text(context, "to")), "목표 값");
            var ms = Integer(context, "ms");
            var step = Math.Max(10, Integer(context, "stepMs"));
            string Shown(decimal value) => PlcDevice.NormalizeValue(block, item, value.ToString(CultureInfo.InvariantCulture));

            // 두 끝이 항목에 들어가면 사이의 값도 들어간다. 쓰기 전에 본다.
            var last = Shown(from);
            var target = Shown(to);
            device.WriteItem(block, item, last);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (var at = (long)step; at < ms; at += step)
            {
                await Wait(at - watch.ElapsedMilliseconds, cancellationToken).ConfigureAwait(false);
                var value = Shown(from + (to - from) * at / ms);
                if (value == last) continue;
                device.WriteItem(block, item, value);
                last = value;
            }

            await Wait(ms - watch.ElapsedMilliseconds, cancellationToken).ConfigureAwait(false);
            device.WriteItem(block, item, target);
            return (null, tag + "." + item.Name + " ← " + target + " (" + Shown(from) + "부터 " + ms + "ms 동안)");
        }

        private static Task Wait(long ms, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return ms <= 0 ? Task.CompletedTask : Task.Delay((int)ms, cancellationToken);
        }

        private static decimal Number(string text, string label) =>
            decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : throw new FormatException(label + " '" + text + "'이 수가 아님.");
    }

    internal sealed class FlowSwitchNode : EmulatorNode
    {
        public static readonly string[] Cases = { "case1", "case2", "case3", "case4" };

        public FlowSwitchNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var template = Text(context, "value");
            var value = Expand(template);
            foreach (var port in Cases)
                if (OptionalText(context, port) is string text && Matches(value, Expand(text)))
                    return Task.FromResult<(string?, string)>((port, Shown(value, template) + " → " + text.Trim()));
            return Task.FromResult<(string?, string)>(("else", Shown(value, template) + " → 맞는 경우 없음"));
        }

        /// <summary>쉼표로 나눈 값 중 하나와 같거나, <c>10~20</c> 범위에 드는지.</summary>
        internal static bool Matches(string value, string cases) => cases.Split(',').Any(part =>
        {
            var range = part.Split('~');
            if (range.Length == 2 && TryNumber(range[0], out var min) && TryNumber(range[1], out var max))
                return TryNumber(value, out var number) && number >= min && number <= max;
            return Condition.Evaluate(value, "eq", part);
        });

        private static bool TryNumber(string text, out decimal number) => decimal.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out number);
    }

    internal sealed class VarAddNode : EmulatorNode
    {
        public VarAddNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var name = RunVariables.RequireName(Text(context, "name"), "노드 " + context.NodeId);
            var step = Step(context);
            string value, shown;

            // 나란히 도는 갈래가 같은 변수를 올려도 하나도 빠지지 않게 한다.
            lock (Run.Variables)
            {
                (value, shown) = step.Next(Run.Variables.TryGetValue(name, out var current) ? current : string.Empty, null);
                Run.Variables[name] = value;
            }

            return Task.FromResult<(string?, string)>((null, "$" + name + " = " + value + " (" + shown + ")"));
        }
    }

    internal sealed class VarRandomNode : EmulatorNode
    {
        public VarRandomNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var name = RunVariables.RequireName(Text(context, "name"), "노드 " + context.NodeId);
            var min = Integer(context, "min");
            var max = Integer(context, "max");
            if (min > max) throw new InvalidOperationException("노드 " + context.NodeId + "의 최소 " + min + "가 최대 " + max + "보다 큼.");
            var value = WorkflowRandom.Next(min, max);
            Run.Variables[name] = value.ToString(CultureInfo.InvariantCulture);
            return Task.FromResult<(string?, string)>((null, "$" + name + " = " + value.ToString(CultureInfo.InvariantCulture) + " (" + min + "~" + max + ")"));
        }
    }

    internal sealed class VarCheckNode : EmulatorNode
    {
        public VarCheckNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var name = RunVariables.RequireName(Text(context, "name"), "노드 " + context.NodeId);
            var op = Text(context, "op", "eq");
            var expected = Expand(Text(context, "value"));
            var actual = ValueTemplate.Variable(Run.Variables, "$" + name);
            var result = Condition.Evaluate(actual, op, expected);
            return Task.FromResult<(string?, string)>((result ? "true" : "false",
                "$" + name + " = " + actual + " (" + Condition.Describe(op) + " " + expected + " → " + (result ? "참" : "거짓") + ")"));
        }
    }

    internal sealed class FlowChanceNode : EmulatorNode
    {
        public FlowChanceNode(RunContext run) : base(run)
        {
        }

        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var percent = Integer(context, "percent");
            if (percent > 100) throw new InvalidOperationException("노드 " + context.NodeId + "의 확률 " + percent + " 사용 불가. 0~100% 필요.");
            var roll = WorkflowRandom.Next(0, 99);
            var yes = roll < percent;
            return Task.FromResult<(string?, string)>((yes ? "yes" : "no", "뽑은 수 " + roll + (yes ? " < " : " ≥ ") + percent + "% → " + (yes ? "yes" : "no")));
        }
    }

    internal sealed class FlowCallNode : EmulatorNode
    {
        public FlowCallNode(RunContext run) : base(run)
        {
        }

        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var workflow = Text(context, "workflow").Trim();
            var call = Run.Call ?? throw new InvalidOperationException("이 실행에서는 다른 워크플로우 호출 불가.");
            var passed = ArgumentList.Apply(ArgumentList.Parse(OptionalText(context, "args")), Expand, Run.Variables);
            var summary = await call(workflow, Run, cancellationToken).ConfigureAwait(false);
            var text = workflow + (passed.Length == 0 ? string.Empty : " (" + passed + ")") + " #" + summary.RunId.ToString(CultureInfo.InvariantCulture) + ": " + summary.Status + (summary.Fault is null ? string.Empty : " — " + summary.Fault);
            return (summary.Status == WorkflowRunStatus.Succeeded ? "out" : "failed", text);
        }
    }

    internal sealed class FlowRepeatNode : EmulatorNode
    {
        public const int MaxIterations = 100000;

        public FlowRepeatNode(RunContext run) : base(run)
        {
        }

        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var workflow = Text(context, "workflow").Trim();
            var itemsText = OptionalText(context, "items");
            var items = itemsText is null ? null : Expand(itemsText).Split(',').Select(v => v.Trim()).Where(v => v.Length > 0).ToList();
            var count = items is null ? Integer(context, "count") : items.Count;
            var arguments = ArgumentList.Parse(OptionalText(context, "args"));
            var whileText = OptionalText(context, "while");
            var match = OptionalText(context, "match");
            var index = RunVariables.RequireName(OptionalText(context, "index") ?? "index", "노드 " + context.NodeId);
            if (count > MaxIterations) throw new InvalidOperationException("노드 " + context.NodeId + "의 횟수 " + count + "는 " + MaxIterations + "번을 넘음.");
            if (count == 0 && items is null && whileText is null) throw new InvalidOperationException("노드 " + context.NodeId + ": 횟수가 0이면 돌 때마다 볼 조건(while) 필요.");
            var conditions = whileText is null ? null : ConditionList.Parse(whileText);
            var call = Run.Call ?? throw new InvalidOperationException("이 실행에서는 다른 워크플로우 호출 불가.");
            var done = 0;
            var ending = items is null ? "횟수만큼 완료" : "값 모두 완료";
            for (var i = 1; (count == 0 && items is null) || i <= count; i++)
            {
                if (i > MaxIterations) throw new InvalidOperationException("노드 " + context.NodeId + ": 반복이 " + MaxIterations + "번을 넘음. 조건(while)이 거짓이 되는지 확인 필요.");
                cancellationToken.ThrowIfCancellationRequested();
                Run.Variables[index] = items is null ? i.ToString(CultureInfo.InvariantCulture) : items[i - 1];
                if (conditions != null)
                {
                    var (ok, text) = ConditionList.Evaluate(ConditionList.Expand(conditions, Run.Device, Run.Variables), match, Run.Device, Run.Variables);
                    if (!ok)
                    {
                        ending = "조건이 거짓이 됨: " + text;
                        break;
                    }
                }

                ArgumentList.Apply(arguments, Expand, Run.Variables);
                var summary = await call(workflow, Run, cancellationToken).ConfigureAwait(false);
                if (summary.Status != WorkflowRunStatus.Succeeded)
                    return ("failed", workflow + " " + i + "번째" + (items is null ? string.Empty : "(" + items[i - 1] + ")") + " #" + summary.RunId.ToString(CultureInfo.InvariantCulture) + ": " + summary.Status +
                                      (summary.Fault is null ? string.Empty : " — " + summary.Fault) + " (앞의 " + done + "번은 성공)");
                done++;
            }

            return ("done", workflow + " " + done + "번 실행함(" + ending + ").");
        }
    }
    internal sealed class LabelPrintNode : EmulatorNode
    {
        public LabelPrintNode(RunContext run):base(run){}
        protected override Task<(string? Port,string Message)> ExecuteCoreAsync(WorkflowNodeContext context,CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            var message=Run.TcpEvent ?? throw new InvalidOperationException("Label request unavailable.");
            if(Run.LabelRole!="Printer" || message.Kind!=TcpEventKind.Received || Run.Label==null) throw new InvalidOperationException("Printer context required.");
            var receipt=Run.Label.Print(Run.TcpEncoding!.GetString(message.WireBytes));
            return Task.FromResult<(string?,string)>(("out","Print job "+receipt.Job+" accepted."));
        }
    }
    internal sealed class LabelReadNode : EmulatorNode
    {
        public LabelReadNode(RunContext run):base(run){}
        protected override async Task<(string? Port,string Message)> ExecuteCoreAsync(WorkflowNodeContext context,CancellationToken token)
        {
            var message=Run.TcpEvent ?? throw new InvalidOperationException("Label request unavailable.");
            if(Run.LabelRole!="Reader" || message.Kind!=TcpEventKind.Received || Run.Label==null) throw new InvalidOperationException("Reader context required.");
            if(message.Text!=Run.Label.Trigger) return ("out","Trigger ignored.");
            var receipt=await Run.Label.TriggerAsync(async value=>{
                byte[] wire=await Run.TcpHost!.ReplyAsync(message.SessionId,Run.TcpEncoding!.GetBytes(value),token).ConfigureAwait(false);
                Run.TcpTrace?.Invoke(new TcpWorkflowTrace(DateTimeOffset.UtcNow,Run.DeviceName,message.SessionId,Run.RunId,"TX",value,wire));
            },token).ConfigureAwait(false);
            return ("out","Label read "+receipt.Outcome);
        }
    }
    internal sealed class TcpReplyNode : EmulatorNode
    {
        public TcpReplyNode(RunContext run) : base(run) { }
        protected override async Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            var request = Run.TcpEvent ?? throw new InvalidOperationException("TCP reply requires a request session.");
            var host = Run.TcpHost ?? throw new InvalidOperationException("TCP host unavailable.");
            string value = Expand(OptionalText(context, "value") ?? "");
            string format = OptionalText(context, "format") ?? "text";
            byte[] bytes = format == "hex" ? TcpDeviceSettings.ParseHex(value) : format == "text"
                ? (Run.TcpEncoding ?? throw new InvalidOperationException("TCP encoding unavailable.")).GetBytes(value)
                : throw new InvalidOperationException("TCP reply format must be text or hex.");
            byte[] wire = await host.ReplyAsync(request.SessionId, bytes, cancellationToken).ConfigureAwait(false);
            Run.TcpTrace?.Invoke(new TcpWorkflowTrace(DateTimeOffset.UtcNow, Run.DeviceName, request.SessionId, Run.RunId, "TX", value, wire));
            return ("out", "TCP reply written to originating session.");
        }
    }

    internal sealed class TcpDisconnectNode : EmulatorNode
    {
        public TcpDisconnectNode(RunContext run) : base(run) { }
        protected override Task<(string? Port, string Message)> ExecuteCoreAsync(WorkflowNodeContext context, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var request = Run.TcpEvent ?? throw new InvalidOperationException("TCP disconnect requires a request session.");
            (Run.TcpHost ?? throw new InvalidOperationException("TCP host unavailable.")).Disconnect(request.SessionId);
            return Task.FromResult<(string?, string)>(("out", "TCP session closed."));
        }
    }
}
