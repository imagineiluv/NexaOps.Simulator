using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    /// <summary>로그로 만든 시나리오를 실제 통신으로 끝까지 시험하고, 그때 남긴 기록을 원래 로그와 비교한다. CIM은 다른 테스터가 흉내 낸다.</summary>
    public sealed class PlayTests : IDisposable
    {
        private readonly Lab _lab = new();
        private string _log = string.Empty;

        public void Dispose() => _lab.Dispose();

        /// <summary>글라스 두 장. 재생이 금방 끝나도록 간격을 줄였다.</summary>
        private static Tape Work() => new Tape()
            .Command(0, "RGET", "FLD-0007|L|P01:03|ARM:L|LOT-7|GLS-0103").Answer(0.1, "RGET", "FLD-0007|ACK")
            .Signal(0.3, "SendAble", true, "Indexer").Signal(0.5, "ReceiveAble", true)
            .Report(0.9, 1, "FLD-0007", "GLS-0103", "LOT-7", data: 9).Message(1, false, "S6F14", 1, "<U1[1] 0>")
            .Signal(1.2, "SendAble", false, "Indexer").Signal(1.4, "ReceiveAble", false)
            .Command(1.6, "RGET", "FLD-0008|L|P01:04|ARM:L|LOT-7|GLS-0104").Answer(1.7, "RGET", "FLD-0008|ACK")
            .Report(2, 2, "FLD-0008", "GLS-0104", "LOT-7", data: 10).Message(2.1, false, "S6F14", 2, "<U1[1] 0>")
            .Message(1.1, false, "S1F1 W", 90, string.Empty).Message(1.11, true, "S1F2", 90, "<L[2] <A \"IDX\"> <A \"1\">>");

        [Fact]
        public void 로그로_만든_시나리오가_끝까지_OK이고_남긴_기록도_로그와_같다()
        {
            (RunRecord run, TraceComparison result) = Play(Work(), product => product);
            Assert.True(run.Verdict == RunVerdict.Pass, Told(run));
            Assert.True(result.Verdict == TraceVerdict.Same, string.Join("\n", TraceReport.Lines(result, TimeZoneInfo.Utc, 30)));
            Assert.Equal(12, result.Rows.Count + result.Rows.Count(row => row.Base?.Reply is not null));
            // 번호는 시험마다 새로 붙는다. 같은 번호가 다시 나왔으면 비교가 쉬운 시험이 된다.
            Assert.DoesNotContain(result.Test.Events, one => one.Raw.Contains("FLD-0007", StringComparison.Ordinal));
        }

        [Fact]
        public void 엔진이_OK로_본_시험에서_로그에_없던_명령을_비교가_찾는다()
        {
            // 엔진은 기다리던 것만 판정하므로 그 밖에 온 명령이 있어도 끝까지 간다.
            (RunRecord run, TraceComparison result) = Play(Work(), product =>
            {
                JsonArray steps = product["scenarios"]!.AsArray()[^1]!["steps"]!.AsArray();
                int report = steps.Index().First(step => (string?)step.Item!["msg"] == "S6F14").Index;
                steps.Insert(report + 1, new JsonObject
                {
                    ["t"] = steps[report]!["t"]!.GetValue<double>(), ["from"] = "cim", ["to"] = "eqp", ["msg"] = "RCAN", ["text"] = "로그에 없던 취소", ["expect"] = "없음",
                    ["frame"] = new JsonObject { ["dir"] = "REQ", ["result"] = 0, ["body"] = "FLD-0007|CANCEL" },
                });
                return product;
            });
            Assert.True(run.Verdict == RunVerdict.Pass, Told(run));
            TraceDifference extra = Assert.Single(result.Rows.SelectMany(row => row.Differences), one => one.Verdict == TraceVerdict.Different);
            Assert.Equal(DifferenceKind.Extra, extra.Kind);
            Assert.Contains("RCAN", extra.Text, StringComparison.Ordinal);
        }

        [Fact]
        public void 다른_글라스를_보고하면_엔진과_비교가_같은_곳을_짚는다()
        {
            (RunRecord run, TraceComparison result) = Play(Work(), product => JsonNode.Parse(product.ToJsonString().Replace("GLS-0104\"]", "GLS-0103\"]", StringComparison.Ordinal))!);
            Assert.True(run.Verdict == RunVerdict.Fail, Told(run));
            Assert.Equal(TraceVerdict.Different, result.Verdict);
            Assert.Contains("S6F13", result.FirstDifferent!.Any.Name, StringComparison.Ordinal);
        }

        /// <summary>실패하면 보일 단계와 연결의 기록. 연결이 끊겨 시험이 중단되면 단계에는 까닭이 없고 연결의 기록에만 있다.</summary>
        private string Told(RunRecord run) => string.Join("\n", run.Steps.Select(step => $"{step.Index} {StepText.NameOf(run.Plan.Scenario.Steps[step.Index], run.Plan.Profile)} {step.Result} {step.Time:0.00} {step.Mark} {step.Why} {string.Join(" ", step.Checks)}")) + "\n" + _log;

        private (RunRecord Run, TraceComparison Result) Play(Tape tape, Func<JsonNode, JsonNode> edit)
        {
            string log = _lab.Write("base", tape), path = Path.Combine(_lab.Root, "wire-R01.jsonl");
            Trace inBase = Lab.Reader().Read(new[] { log });
            ReplayDraft draft = ReplayDraft.Of(inBase, Lab.Profile, Lab.Mode, new());
            Assert.True(draft.Json is not null, draft.Problem);

            // 같은 시나리오를 뒤집어, 나머지를 모두 시험 대상으로 두면 테스터가 CIM이 된다.
            JsonNode mirror = JsonNode.Parse(draft.Json!)!;
            JsonNode all = mirror["modes"]![0]!.DeepClone();
            (all["id"], all["name"], all["target"]) = ("cim", "CIM 흉내", new JsonArray("mes", "tc", "idx", "eqp", "plc"));
            mirror["modes"] = new JsonArray(all);
            foreach (JsonNode? link in mirror["links"]!.AsArray())
            {
                if (link!["address"] is not JsonObject address) continue;
                link["address"] = new JsonObject { ["cim"] = address["all"]!.DeepClone() };
                // 세션 번호는 양쪽이 같아야 접속된다.
                JsonNode? options = link["options"]?["all"]?.DeepClone();
                link.AsObject().Remove("options");
                if (options is not null) link["options"] = new JsonObject { ["cim"] = options };
                link.AsObject().Remove("match");
            }

            JsonNode scenario = mirror["scenarios"]!.AsArray()[^1]!.DeepClone();
            scenario["modes"] = new JsonArray("cim");
            scenario.AsObject().Remove("prep");
            // 테스터가 준비하는 단계와 사람이 할 단계는 CIM의 일이 아니다. CIM은 연결되면 조금 뒤에 시작한다.
            scenario["steps"] = new JsonArray(scenario["steps"]!.AsArray().Where(step => step!["msg"] is not null || step["sig"] is not null).Select(step => step!.DeepClone()).ToArray());
            foreach (JsonNode? step in scenario["steps"]!.AsArray())
            {
                step!.AsObject().Remove("since");
                step.AsObject().Remove("early");
                (step["t"], step["expect"]) = (step["t"]!.GetValue<double>() + 0.5, "로그와 같은 내용");
                if ((string?)step["from"] != "cim") step["early"] = true;
            }

            mirror["scenarios"] = new JsonArray(scenario);
            ProfileReadResult read = ProfileFile.Read(edit(mirror).ToJsonString());
            Assert.True(read.Profile is not null, string.Join("\n", read.Problems));

            Profile tested = ProfileFile.Read(draft.Json!).Profile!;
            Dictionary<string, string> ports = tested.Links.ToDictionary(link => link.Id, _ => FreePort());
            var pump = new Pump();
            LinkDesk desk = Desk("one"), other = Desk("two");
            RunRecord run = pump.Run(async () =>
            {
                // 기다리는 쪽이 포트를 연 다음에 접속한다. HSMS는 한 번 어긋나면 10초 뒤에야 다시 접속한다.
                foreach (var group in Items(desk, tested, "all").Concat(Items(other, read.Profile!, "cim")).GroupBy(item => item.Setup.Role).OrderBy(group => group.Key != LinkRole.Listen))
                {
                    foreach (LinkItem item in group) (item.Setup.Mode.Id == "all" ? desk : other).Connect(item);
                    await Task.Delay(500);
                }

                var one = new ScenarioRun(desk, PlanOf(tested, "all"));
                var two = new ScenarioRun(other, PlanOf(read.Profile!, "cim"));
                using var wire = new WireRecord(path, desk, one);
                Task<RunRecord> first = one.RunAsync(), second = two.RunAsync();
                RunRecord done = await first;
                two.Stop();
                await second;
                Assert.Null(wire.Problem);
                await Task.WhenAll(desk.DisposeAsync().AsTask(), other.DisposeAsync().AsTask());
                return done;
            }, Log);
            _log = Log();
            return (run, TraceComparison.Run(inBase, Lab.Reader().Read(new[] { path }), CompareRules.Of(Lab.Profile)));

            string Log() => string.Join("\n", LogOf("테스터", desk, tested).Concat(LogOf("CIM 흉내", other, read.Profile!)).OrderBy(line => line.At).Select(line => $"{line.At:HH:mm:ss.fff} {line.Text}")
                .Append($"가장 오래 멈춘 시간 {pump.Longest} ms"));

            LinkDesk Desk(string name) => new(new LinkChanges(Path.Combine(_lab.Root, $"{name}.json")), action => pump.Post(_ => action(), null));

            IReadOnlyList<LinkItem> Items(LinkDesk of, Profile profile, string mode)
            {
                IReadOnlyList<LinkItem> items = of.ItemsOf(profile, profile.Modes.Single(item => item.Id == mode));
                foreach (LinkItem item in items.Where(item => item.Setup.Role != LinkRole.None)) item.Setup.Set(LinkSetup.PortField, ports[item.Setup.Link.Id]);
                return items.Where(item => item.Setup.Role != LinkRole.None).ToArray();
            }

            // 연결의 기록은 최근 것이 앞이다.
            static IEnumerable<(DateTime At, string Text)> LogOf(string side, LinkDesk of, Profile profile) => of.LogOf(profile).Reverse().Select(entry => (entry.At, $"{side} {entry.Who} {entry.Text}"));

            static ScenarioPlan PlanOf(Profile profile, string mode) => new(profile, profile.Modes.Single(item => item.Id == mode), profile.Scenarios[^1]);
        }

        private static string FreePort()
        {
            using var probe = new TestListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        /// <summary>화면 스레드처럼 일을 하나씩 차례로 한다.</summary>
        /// <remarks>연결과 감시는 시험이 끝난 뒤에도 마지막 일을 보낼 수 있다. 그때 받지 못하면 시험 프로그램이 통째로 죽으므로 줄을 닫지 않는다. 늦게 온 일은 아무도 꺼내지 않는다.</remarks>
        private sealed class Pump : SynchronizationContext
        {
            private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> _queue = new();

            /// <summary>다음 일을 꺼내기까지 가장 오래 걸린 시간(ms). 길면 시험 프로그램이 그만큼 느려졌던 것이다.</summary>
            public long Longest { get; private set; }

            public T Run<T>(Func<Task<T>> work, Func<string> log)
            {
                SynchronizationContext? before = Current;
                SetSynchronizationContext(this);
                try
                {
                    Task<T> task = work();
                    long start = Bcl.TickCount64, last = start;
                    while (!task.IsCompleted)
                    {
                        long now = Bcl.TickCount64;
                        (Longest, last) = (Math.Max(Longest, now - last), now);
                        Assert.True(now - start < 30_000, $"30초 안에 끝나지 않았습니다.\n{log()}");
                        if (_queue.TryTake(out (SendOrPostCallback Work, object? State) next, 20)) next.Work(next.State);
                    }

                    return task.GetAwaiter().GetResult();
                }
                finally
                {
                    SetSynchronizationContext(before);
                }
            }

            public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
        }
    }
}
