using System.Net;
using System.Net.Sockets;
using System.Text;
using Xunit;

namespace NexaTestBench.Links.Tests;

public sealed class LabelStationTests
{
    private const string First = "^XA^FDtitle^FS^FO30,30^BCN,80,Y,N,N^FD001AbC^FS^PQ2^XZ";
    private const string Second = "^XA^BC^FDLOT-007^FS^XZ";

    [Theory]
    [InlineData("^XA^FDtext^FS^XZ")]
    [InlineData("^XA^BC^FDtest^XZ")]
    [InlineData("^XA^BC^FDtest^FS^PQ0^XZ")]
    [InlineData("^XA^BC^FDtest^FS^PQ10000^XZ")]
    [InlineData("^XA^BC^FDtest^FS^BC^FDtwo^FS^XZ")]
    [InlineData("^XA^BC^FDtest^FS")]
    public void Invalid_jobs_never_enter_the_queue(string input)
    {
        var station = new LabelStation();
        Assert.Throws<FormatException>(() => station.Print(input));
        Assert.Equal(0, station.Remaining);
    }

    [Fact]
    public async Task Paper_recovery_and_failed_reads_preserve_the_original_copy()
    {
        var station = new LabelStation { Delay = TimeSpan.Zero };
        var history = new List<LabelEvent>();
        station.Changed += history.Add;
        station.SetPaperOut(true);
        station.Print(First);
        Assert.Equal(0, station.Remaining);
        station.SetPaperOut(false);
        station.SetPaperOut(false);
        Assert.Equal(2, station.Remaining);
        await Assert.ThrowsAsync<IOException>(() => station.TriggerAsync(_ => throw new IOException(), default));
        station.Mode = ReadMode.Silent;
        await station.TriggerAsync(_ => throw new Exception(), default);
        station.Mode = ReadMode.NoRead;
        await station.TriggerAsync(value => { Assert.Equal("NO READ", value); return Task.CompletedTask; }, default);
        Assert.Equal(2, station.Remaining);
        station.Mode = ReadMode.Normal;
        await station.TriggerAsync(_ => Task.CompletedTask, default);
        Assert.Equal(1, station.Remaining);
        Assert.Equal(4, history.Last().Attempt);
        Assert.All(history, item => Assert.Equal(new PrintedLabel(1,"001AbC",2), item.Label));
    }

    [Fact]
    public async Task Real_sessions_split_and_coalesce_jobs_and_return_one_copy_per_trigger()
    {
        int p = Lab.FreePort(), r = Lab.FreePort();
        while (p == r) r = Lab.FreePort();
        var station = new LabelStation { Delay = TimeSpan.Zero };
        await using var printer = station.Printer(Lab.Setup(Lab.Pair, "wait", "frame", p));
        await using var reader = station.Reader(Lab.Setup(Lab.Pair, "wait", "frame", r));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var token = timeout.Token;
        async Task<TcpClient> Connect(ILinkConnection endpoint, int port)
        {
            var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            endpoint.StatusChanged += s => { if (s.State == ConnectionState.Waiting) ready.TrySetResult(); };
            endpoint.Start();
            await ready.Task.WaitAsync(token);
            var socket = new TcpClient();
            await socket.ConnectAsync(IPAddress.Loopback, port, token);
            return socket;
        }
        using var sender = await Connect(printer,p);
        using var scanner = await Connect(reader,r);
        var input = sender.GetStream();
        var output = scanner.GetStream();
        async Task Read(string expected)
        {
            await output.WriteAsync("||>TRIGGER ON\r\n"u8.ToArray(),token);
            byte[] bytes = new byte[expected.Length + 2];
            await output.ReadExactlyAsync(bytes,token);
            Assert.Equal(expected + "\r\n",Encoding.ASCII.GetString(bytes));
        }
        await Read("NO READ");
        await input.WriteAsync(Encoding.ASCII.GetBytes(First[..^1]),token);
        await Read("NO READ");
        await input.WriteAsync(Encoding.ASCII.GetBytes(First[^1..] + Second),token);
        await Lab.UntilAsync(() => station.Remaining == 3,"print",3);
        Assert.False(input.DataAvailable);
        await Read("001AbC");
        await Read("001AbC");
        await Read("LOT-007");
        await Read("NO READ");
    }
}
