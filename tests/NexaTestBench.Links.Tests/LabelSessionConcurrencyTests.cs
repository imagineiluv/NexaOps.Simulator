using System;
using System.Collections.Concurrent;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    public sealed class LabelSessionConcurrencyTests
    {
        [Fact]
        public async Task SecondRunCannotReplaceActivePrintOrReadReceipt()
        {
            var profile = ProfileFile.Read(LabelProject.Sample(LabelTemplate.Combined)).Profile!;
            var links = LinkSetup.For(profile, profile.Modes.Single()).ToArray();
            var ports = new System.Collections.Generic.HashSet<int>();
            foreach (var link in links)
            {
                int port;
                do { port = Lab.FreePort(); } while (!ports.Add(port));
                link.Set(LinkSetup.PortField, port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            await using var session = new LabelSession(links, "||>TRIGGER ON", null);
            var receipts = new ConcurrentQueue<LabelResult>();
            session.Updated += receipts.Enqueue;
            await session.StartAsync(limit.Token);
            using var release = new ManualResetEventSlim();
            var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            session.Wire = (direction, _) =>
            {
                if (direction == "ZPL TX" && entered.TrySetResult(true))
                    release.Wait(limit.Token);
            };
            Task first = Task.Run(() => session.RunAsync("^XA^BC^FD001ABC^FS^PQ1^XZ", false, limit.Token));
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
            try
            {
                // A second public run must not overwrite the active operation's single receipt slots.
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    session.RunAsync("^XA^BC^FD001ABD^FS^PQ1^XZ", false, limit.Token));
            }
            finally
            {
                release.Set();
                try { await first; } catch when (limit.IsCancellationRequested) { }
            }
            Assert.Equal("001ABC\r\n", receipts.Last().Raw);
            Assert.Equal("001ABC", receipts.Last().Label!.Code);
            Assert.Equal(0, session.Remaining);
        }
    }
}
