using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;

namespace NexaEmulator.Logs
{
    /// <summary>로그 한 줄을 MAP의 블록과 항목 값으로 푼 것.</summary>
    public sealed class LogStep
    {
        internal LogStep(PlcLogEntry entry, bool byClient, PlcBlock block, IReadOnlyList<KeyValuePair<PlcItem, string>> values)
        {
            Entry = entry;
            ByClient = byClient;
            Block = block;
            Values = values;
        }

        public PlcLogEntry Entry { get; }

        /// <summary>클라이언트가 쓴 값인지. 거짓이면 설비가 바꾼 값이다.</summary>
        public bool ByClient { get; }

        public PlcBlock Block { get; }

        public IReadOnlyList<KeyValuePair<PlcItem, string>> Values { get; }

        /// <summary>"REQ = 1, LOT_ID = LOT-0001".</summary>
        public string ValuesText => string.Join(", ", Values.Select(v => v.Key.Name + " = " + (v.Value.Length == 0 ? "(빈 값)" : v.Value)));
    }

    /// <summary>쓰지 못한 로그 줄과 까닭.</summary>
    public sealed class ExcludedLine
    {
        internal ExcludedLine(PlcLogEntry entry, string reason)
        {
            Entry = entry;
            Reason = reason;
        }

        public PlcLogEntry Entry { get; }

        public string Reason { get; }

        public override string ToString() => Entry.Line.ToString(CultureInfo.InvariantCulture) + "번 줄 " + Entry.Tag + " · " + Reason;
    }

    /// <summary>로그를 MAP에 맞춰 본 결과.</summary>
    public sealed class LogSteps
    {
        internal LogSteps(IReadOnlyList<LogStep> steps, IReadOnlyList<ExcludedLine> excluded)
        {
            Steps = steps;
            Excluded = excluded;
        }

        public IReadOnlyList<LogStep> Steps { get; }

        public IReadOnlyList<ExcludedLine> Excluded { get; }
    }

    /// <summary>
    /// 로그를 실행하지 않고 설비 쪽 워크플로우 하나를 준비한다. 설비가 바꾼 값은 값 쓰기, 클라이언트가 쓴 값은 값 기다리기(새로 쓴 값만)가 되고,
    /// 값 쓰기 앞에 비었던 시간은 기다리기로 적는다. 규칙(100ms 미만은 적지 않음, 받는 것은 30초까지)은 SECS 시뮬레이터의 로그 재현과 같다.
    /// </summary>
    public sealed class WorkflowFromLog
    {
        /// <summary>이보다 짧은 사이는 적지 않는다. 그 사이의 설비 값은 쓰기 노드 하나로 묶는다.</summary>
        internal static readonly TimeSpan ShortestDelay = TimeSpan.FromMilliseconds(100);

        /// <summary>클라이언트가 쓰기를 기다리는 시간.</summary>
        public const int WaitMs = 30000;

        /// <summary>노드가 이보다 많으면 만들지 않는다(화면에서 다룰 수 없다).</summary>
        public const int MaxNodes = 1000;

        /// <summary>한 줄에 놓을 노드 수.</summary>
        private const int NodesPerRow = 8;

        private WorkflowFromLog(WorkflowModel model) => Model = model;

        public WorkflowModel Model { get; }

        /// <summary>설비가 쓰는 값(로그 줄) 수.</summary>
        public int WriteCount { get; private set; }

        /// <summary>클라이언트의 쓰기를 기다리는 노드 수.</summary>
        public int WaitCount { get; private set; }

        public int DelayCount { get; private set; }

        /// <summary>
        /// 값이 앞과 같아 노드로 만들지 않은 설비 쪽 줄. 클라이언트가 읽기만 한 값(READ-EQ, Dr)과, 자기가 쓴 값을 다시 읽은 것이 여기 든다.
        /// </summary>
        public IReadOnlyCollection<LogStep> Unchanged { get; private set; } = Array.Empty<LogStep>();

        /// <summary>
        /// 로그에서 이 장치의 줄: 드라이버 이름이 장치 이름과 같은 줄. 이름을 적지 않는 로그이거나 드라이버가 하나뿐이면 모두다.
        /// 드라이버가 여럿인데 같은 이름이 없으면 null(사람이 골라야 한다).
        /// </summary>
        public static IReadOnlyList<PlcLogEntry>? EntriesOf(PlcLogFile log, string device)
        {
            if (log is null) throw new ArgumentNullException(nameof(log));
            var devices = log.Devices;
            if (devices.Contains(device, StringComparer.OrdinalIgnoreCase))
                return log.Entries.Where(e => e.Device.Length == 0 || string.Equals(e.Device, device, StringComparison.OrdinalIgnoreCase)).ToList();
            return devices.Count <= 1 ? log.Entries : null;
        }

        /// <summary>로그 줄을 블록·항목 값으로 푼다.</summary>
        /// <param name="writerIsEquipment">로그를 남긴 쪽이 설비인지(보냄·받음의 뜻이 뒤집힌다). 에뮬레이터 통신 기록에는 쓰지 않는다.</param>
        public static LogSteps Resolve(IEnumerable<PlcLogEntry> entries, TagCatalog catalog, bool writerIsEquipment = false, CancellationToken cancellationToken = default)
        {
            if (entries is null) throw new ArgumentNullException(nameof(entries));
            if (catalog is null) throw new ArgumentNullException(nameof(catalog));
            var steps = new List<LogStep>();
            var excluded = new List<ExcludedLine>();
            foreach (var entry in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var byClient = (entry.Direction == PlcLogDirection.Sent) != (writerIsEquipment && entry.Raw is null);
                var reason = entry.Problem;
                if (reason is null && entry.Direction == PlcLogDirection.Unknown) reason = "보낸 쪽을 알 수 없음";
                if (reason is null)
                {
                    try
                    {
                        if (entry.Raw is null) steps.Add(OfText(entry, byClient, catalog));
                        else steps.AddRange(OfWrite(entry, byClient, catalog));
                    }
                    catch (FormatException ex)
                    {
                        reason = ex.Message;
                    }
                }

                if (reason != null) excluded.Add(new ExcludedLine(entry, reason));
            }

            return new LogSteps(steps, excluded);
        }

        /// <summary>풀어 놓은 줄(고른 것만, 로그 순서)로 수동 워크플로우를 만든다.</summary>
        public static WorkflowFromLog Build(IReadOnlyList<LogStep> steps, string id, string name)
        {
            if (steps is null) throw new ArgumentNullException(nameof(steps));
            var plan = new WorkflowFromLog(new WorkflowModel(id, name)
            {
                Description = "로그에서 만든 재현. 설비가 바꾼 값을 쓰고 클라이언트의 쓰기를 대기.",
                Trigger = new TriggerSpec { Kind = TriggerKind.Manual, Written = true },
            });
            var last = new Dictionary<PlcItem, string>();
            var group = new List<LogStep>();
            NodeModel? tail = null;
            string? before = null;
            var unchanged = new HashSet<LogStep>();

            NodeModel Add(string type)
            {
                var model = plan.Model;
                if (model.Nodes.Count >= MaxNodes)
                    throw new FormatException("노드가 " + MaxNodes.ToString(CultureInfo.InvariantCulture) + "개를 넘음. 태그나 시간을 골라 범위 축소 필요.");
                var at = model.Nodes.Count;
                var node = model.AddNode(EmulatorNodeTypes.Find(type)!,
                    WorkflowModel.LayoutMargin + at % NodesPerRow * WorkflowModel.LayoutColumnStep, WorkflowModel.LayoutMargin + at / NodesPerRow * WorkflowModel.LayoutRowStep);
                if (tail != null) model.Edges.Add(new EdgeModel(model.NewEdgeId(), tail.Id, tail.TypeId == "plc.wait" ? "matched" : "out", node.Id));
                tail = node;
                return node;
            }

            void WriteGroup()
            {
                if (group.Count == 0) return;
                var writes = group.SelectMany(s => s.Values.Select(v => new WriteEntry(s.Block.Name, v.Key.Name, Escape(v.Value)))).ToList();
                var node = Add("plc.write");
                if (writes.Count == 1)
                {
                    Set(node, "tag", writes[0].Tag!);
                    Set(node, "item", writes[0].Item!);
                    Set(node, "value", writes[0].Value);
                }
                else
                {
                    Set(node, "writes", WriteList.Format(writes));
                }

                plan.WriteCount += group.Count;
                group.Clear();
            }

            foreach (var step in steps)
            {
                if (!step.ByClient && step.Values.All(v => last.TryGetValue(v.Key, out var old) && old == v.Value))
                {
                    unchanged.Add(step);
                    continue;
                }

                var gap = PlcLog.Between(before, step.Entry.Time);
                if (step.ByClient)
                {
                    WriteGroup();
                    var (item, value) = Signal(step, last);
                    var node = Add("plc.wait");
                    Set(node, "tag", step.Block.Name);
                    Set(node, "item", item.Name);
                    if (item.Representation == ItemRepresentation.A)
                    {
                        // 글자는 회차마다 다르다. 무엇이든 쓰면 지나가고, 로그에서 지웠으면 지울 때 지나간다.
                        Set(node, "op", string.IsNullOrWhiteSpace(value) ? "eq" : "ne");
                        node.Properties["value"] = JsonValues.String(string.Empty);
                    }
                    else
                    {
                        node.Properties["value"] = JsonValues.String(Escape(PlcDevice.NormalizeValue(step.Block, item, value)));
                    }

                    Set(node, "timeoutMs", WaitMs.ToString(CultureInfo.InvariantCulture));
                    Set(node, "accept", ClientWriteJournal.Written);
                    plan.WaitCount++;
                }
                else
                {
                    if (group.Count > 0 && !(gap < ShortestDelay && Joins(group, step))) WriteGroup();
                    if (group.Count == 0 && gap >= ShortestDelay)
                    {
                        Set(Add("delay"), "ms", (Math.Round(gap.Value.TotalMilliseconds / 100) * 100).ToString("0", CultureInfo.InvariantCulture));
                        plan.DelayCount++;
                    }

                    group.Add(step);
                }

                foreach (var pair in step.Values) last[pair.Key] = pair.Value;
                before = step.Entry.Time ?? before;
            }

            WriteGroup();
            plan.Unchanged = unchanged;
            return plan;
        }

        /// <summary>폴더에 아직 없는 이름 "로그 재현 N"과 id "log-N".</summary>
        public static (string Id, string Name, string Path) NextName(string folder, IEnumerable<string> usedIds)
        {
            var used = new HashSet<string>(usedIds ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            for (var number = 1; ; number++)
            {
                var id = "log-" + number.ToString(CultureInfo.InvariantCulture);
                var path = Path.Combine(folder, id + ".workflow");
                if (!used.Contains(id) && !File.Exists(path)) return (id, "로그 재현 " + number.ToString(CultureInfo.InvariantCulture), path);
            }
        }

        /// <summary>
        /// 만든 워크플로우와 같은 블록에 저절로 쓰는 워크플로우 이름들. 같이 돌면 값이 겹친다. 시작할 때 한 번 도는 것은 이미 끝났으므로 뺀다.
        /// </summary>
        public static IReadOnlyList<string> WritersOfSame(WorkflowModel made, IEnumerable<WorkflowModel?> others, TagCatalog catalog)
        {
            var mine = Blocks(made, catalog);
            return others.Where(m => m != null && m.Trigger.Kind != TriggerKind.Manual && m.Trigger.Kind != TriggerKind.Startup && Blocks(m, catalog).Overlaps(mine)).Select(m => m!.Name).ToList();
        }

        private static HashSet<PlcBlock> Blocks(WorkflowModel model, TagCatalog catalog)
        {
            var blocks = new HashSet<PlcBlock>();
            void Add(string? tag)
            {
                if (catalog.FindBlock(tag) is PlcBlock block) blocks.Add(block);
            }

            foreach (var node in model.Nodes)
            {
                if (node.TypeId == "plc.copy" || node.TypeId == "plc.write") Add(node.GetText("tag"));
                if (node.TypeId != "plc.write") continue;
                try
                {
                    foreach (var write in WriteList.Parse(node.GetText("writes"), node.GetText("tag"))) Add(write.Tag);
                }
                catch (FormatException)
                {
                    // 읽을 수 없는 목록은 돌지도 않는다.
                }
            }

            return blocks;
        }

        /// <summary>
        /// 기다릴 항목: 클라이언트가 앞과 다르게 쓴 수·비트 항목. 요청 번호나 비트가 여기 든다. 없으면 첫 수·비트 항목.
        /// 글자 항목(LOT ID 등)은 회차마다 달라, 글자만 쓴 줄에서만 고른다(값은 따지지 않는다).
        /// </summary>
        private static (PlcItem Item, string Value) Signal(LogStep step, IReadOnlyDictionary<PlcItem, string> last)
        {
            var signals = step.Values.Where(v => v.Key.Representation != ItemRepresentation.A).ToList();
            if (signals.Count == 0) signals = step.Values.ToList();
            var changed = signals.Where(v => last.TryGetValue(v.Key, out var old) ? old != v.Value : v.Value.Trim('0').Length > 0).ToList();
            var chosen = changed.Count > 0 ? changed[0] : signals[0];
            return (chosen.Key, chosen.Value);
        }

        /// <summary>
        /// 쓰기 노드 하나로 묶을 수 있는지. 노드는 블록마다 한 번에 쓰므로, 같은 항목을 두 번 쓰거나 다른 블록을 쓴 뒤 앞 블록으로 돌아오면 로그의 순서가 바뀐다.
        /// </summary>
        private static bool Joins(IReadOnlyList<LogStep> group, LogStep step)
        {
            var same = group.Where(s => ReferenceEquals(s.Block, step.Block)).ToList();
            if (same.Count == 0) return true;
            return ReferenceEquals(group[group.Count - 1].Block, step.Block) &&
                   !same.SelectMany(s => s.Values).Any(v => step.Values.Any(o => ReferenceEquals(o.Key, v.Key)));
        }

        private static LogStep OfText(PlcLogEntry entry, bool byClient, TagCatalog catalog)
        {
            var itemName = entry.Item;
            var block = Find(entry.Tag, catalog);
            var dot = entry.Tag.LastIndexOf('.');
            if (block is null && itemName is null && dot > 0)
            {
                block = Find(entry.Tag.Substring(0, dot), catalog);
                itemName = entry.Tag.Substring(dot + 1);
            }

            if (block is null) throw new FormatException("MAP에 없는 태그");
            List<KeyValuePair<PlcItem, string>> values;
            if (itemName != null)
            {
                var item = block.FindItem(itemName) ?? throw new FormatException("블록 " + block.Name + "에 없는 항목 " + itemName);
                values = new List<KeyValuePair<PlcItem, string>> { new KeyValuePair<PlcItem, string>(item, entry.Value) };
            }
            else
            {
                // 항목이 하나면 값의 쉼표도 값이다.
                var parts = block.Items.Count == 1 ? new[] { entry.Value } : entry.Value.Split(',');
                if (parts.Length > block.Items.Count)
                    throw new FormatException("값 " + parts.Length + "개, 블록 " + block.Name + "의 항목 " + block.Items.Count + "개");
                values = parts.Select((p, i) => new KeyValuePair<PlcItem, string>(block.Items[i], p.Trim())).ToList();
            }

            foreach (var pair in values)
            {
                try
                {
                    PlcDevice.NormalizeValue(block, pair.Key, pair.Value);
                }
                catch (Exception ex) when (ex is FormatException || ex is ArgumentException || ex is OverflowException)
                {
                    throw new FormatException(pair.Key.Name + " 값 '" + pair.Value + "': " + ex.Message, ex);
                }
            }

            return new LogStep(entry, byClient, block, values);
        }

        /// <summary>IOName, 블록 이름, "_BLOCK"을 붙이거나 뗀 이름 순서로 찾는다(클라이언트 로그는 읽은 태그에서 _BLOCK을 떼고 적기도 한다).</summary>
        private static PlcBlock? Find(string tag, TagCatalog catalog)
        {
            const string suffix = "_BLOCK";
            return catalog.FindBlock(tag) ?? catalog.FindBlock(tag.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) ? tag.Substring(0, tag.Length - suffix.Length) : tag + suffix);
        }

        /// <summary>통신 기록의 쓰기를 항목 값으로 푼다. 같은 주소에 이름이 여럿이면 앞 블록만 쓰고, 일부만 쓴 항목은 뺀다.</summary>
        private static IEnumerable<LogStep> OfWrite(PlcLogEntry entry, bool byClient, TagCatalog catalog)
        {
            var write = entry.Raw!;
            var steps = new List<LogStep>();
            foreach (var decoded in WriteDecoder.Decode(catalog, write.Target, write.Start, write.IsBits ? null : write.Words, write.IsBits ? write.Bits : null)
                         .Where(d => d.IsComplete).GroupBy(d => d.Block))
            {
                var block = decoded.Key;
                if (steps.Any(s => s.Block.Overlaps(block.Device, block.HeadDevice, block.Points))) continue;
                steps.Add(new LogStep(entry, byClient, block, decoded.Select(d => new KeyValuePair<PlcItem, string>(d.Item, d.Value!)).ToList()));
            }

            if (steps.Count == 0) throw new FormatException("MAP에 없는 주소이거나 항목의 일부만 쓴 것");
            return steps;
        }

        private static string Escape(string value) => value.Replace("{", "{{").Replace("}", "}}");

        private static void Set(NodeModel node, string property, string value) => node.SetText(node.Type!.Properties.Single(p => p.Name == property), value);
    }
}
