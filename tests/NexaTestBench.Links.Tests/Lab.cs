using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Links.Tests
{
    /// <summary>이 PC 안에서만 통신하는 시험에 쓰는 도구.</summary>
    internal static class Lab
    {
        public static Profile Pair { get; } = Open("pair.json");

        public static Profile Indexer { get; } = Open(Path.Combine("profiles", "indexer.json"));

        public static Profile Open(string path)
        {
            ProfileReadResult result = ProfileFile.Read(File.ReadAllText(path));
            Assert.Empty(result.Problems);
            return result.Profile!;
        }

        public static int FreePort()
        {
            using var probe = new TestListener(IPAddress.Loopback, 0);
            probe.Start();
            return ((IPEndPoint)probe.LocalEndpoint).Port;
        }

        public static LinkSetup Setup(Profile profile, string mode, string link, int port)
        {
            LinkSetup setup = LinkSetup.For(profile, profile.Modes.Single(item => item.Id == mode)).Single(item => item.Link.Id == link);
            setup.Set(LinkSetup.HostField, LinkSetup.ThisComputer);
            setup.Set(LinkSetup.PortField, port.ToString());
            return setup;
        }

        public static async Task UntilAsync(Func<bool> done, string what, int seconds = 10)
        {
            long start = Stopwatch.GetTimestamp();
            while (!done())
            {
                Assert.True((Stopwatch.GetTimestamp() - start) / (double)Stopwatch.Frequency < seconds, $"{seconds}초 안에 되지 않았습니다: {what}");
                await Task.Delay(5);
            }
        }
    }

    /// <summary>연결 하나와, 그 연결이 알린 것.</summary>
    internal sealed class Watched : IAsyncDisposable
    {
        public Watched(LinkSetup setup)
        {
            Link = LinkConnections.Open(setup);
            Link.StatusChanged += States.Enqueue;
            Link.Noted += Notes.Enqueue;
            if (Link is IMessageLink messages) messages.Received += Received.Enqueue;
            if (Link is ISignalLink signals)
            {
                signals.SignalsChanged += Signals.Enqueue;
                signals.SignalsRead += Reads.Enqueue;
            }

            Link.Start();
        }

        public ILinkConnection Link { get; }
        public ConcurrentQueue<LinkStatus> States { get; } = new();
        public ConcurrentQueue<string> Notes { get; } = new();
        public ConcurrentQueue<LinkMessage> Received { get; } = new();
        public ConcurrentQueue<IReadOnlyDictionary<string, bool>> Signals { get; } = new();
        public ConcurrentQueue<IReadOnlyList<string>> Reads { get; } = new();
        public LinkStatus? Now => States.LastOrDefault();
        public IReadOnlyDictionary<string, bool>? Levels => Signals.LastOrDefault();

        public Task Until(ConnectionState state, int seconds = 10) => Lab.UntilAsync(() => Now?.State == state, $"{state}, 지금은 {Now}", seconds);

        public Task SendAsync(LinkMessage message) => ((IMessageLink)Link).SendAsync(message, CancellationToken.None);

        public Task SetAsync(string signal, bool on) => ((ISignalLink)Link).SetAsync(signal, on, CancellationToken.None);

        public Task<bool> ReadAsync(string signal) => ((ISignalLink)Link).ReadAsync(signal, CancellationToken.None);

        public ValueTask DisposeAsync() => Link.DisposeAsync();
    }
}
