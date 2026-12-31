using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using Xunit;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>테스터 둘이 이 PC 안에서 실제 통신으로 서로를 시험한다. 한쪽은 A를, 한쪽은 B를 맡는다.</summary>
    public sealed class MirrorTests
    {
        [Fact]
        public void Two_testers_that_play_each_other_both_get_ok()
        {
            Profile profile = ProfileFile.Read(File.ReadAllText("mirror.json")).Profile!;
            var pump = new Pump();
            var ports = profile.Links.ToDictionary(link => link.Id, _ => FreePort());
            LinkDesk ofA = Desk(), ofB = Desk();
            RunRecord[] records = pump.Run(async () =>
            {
                Task<RunRecord> first = Start(ofA, "of-a"), second = Start(ofB, "of-b");
                RunRecord[] done = await Task.WhenAll(first, second);
                await Task.WhenAll(ofA.DisposeAsync().AsTask(), ofB.DisposeAsync().AsTask());
                return done;
            });

            foreach ((RunRecord record, LinkDesk desk) in records.Zip(new[] { ofA, ofB }))
            {
                Assert.True(record.Verdict == RunVerdict.Pass, string.Join('\n', record.Steps.Select(step => $"{step.Index} {step.Result} {step.Time:0.00} {step.Mark} {step.Why} {string.Join(' ', step.Checks)}").Concat(desk.LogOf(profile).Select(entry => $"{entry.Who} {entry.Text}"))));
                Assert.Empty(record.Others);
                Assert.Empty(record.LeftOn);
            }

            // 한쪽이 보낸 번호를 다른 쪽이 받아 끝까지 썼다.
            Assert.Equal(records[1].Of(6)!.Content!.Rows, records[0].Of(6)!.Content!.Rows);
            Assert.NotEqual("C-0001", records[0].Of(6)!.Checks[0].Actual);

            LinkDesk Desk() => new(new LinkChanges(Path.Combine(Path.GetTempPath(), $"mirror-{Guid.NewGuid():N}.json")), action => pump.Post(_ => action(), null));

            Task<RunRecord> Start(LinkDesk desk, string mode)
            {
                TestMode of = profile.Modes.Single(item => item.Id == mode);
                foreach (LinkItem item in desk.ItemsOf(profile, of)) item.Setup.Set(LinkSetup.PortField, ports[item.Setup.Link.Id].ToString());
                return new ScenarioRun(desk, new ScenarioPlan(profile, of, profile.Scenarios[0])) { IsConfirmed = true }.RunAsync();
            }
        }

        internal static int FreePort()
        {
            using var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }
    }

    /// <summary>화면 스레드처럼 일을 하나씩 차례로 한다.</summary>
    /// <remarks>연결과 감시는 시험이 끝난 뒤에도 마지막 일을 보낼 수 있다. 그때 받지 못하면 시험 프로그램이 통째로 죽으므로 줄을 닫지 않는다. 늦게 온 일은 아무도 꺼내지 않는다.</remarks>
    internal sealed class Pump : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> _queue = new();

        public T Run<T>(Func<Task<T>> work)
        {
            SynchronizationContext? before = Current;
            SetSynchronizationContext(this);
            try
            {
                Task<T> task = work();
                long start = Environment.TickCount64;
                while (!task.IsCompleted)
                {
                    Assert.True(Environment.TickCount64 - start < 60_000, "60초 안에 끝나지 않았습니다.");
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
