using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NexaTestBench.Core;



namespace NexaTestBench.Links {

public sealed class LabelStartException
    : IOException { public LabelStartException(string device,int port,Exception cause) : base($"Cannot start {device} on 127.0.0.1:{port}. Check TCP port availability.",cause) { } }

public sealed record LabelResult(string State, PrintedLabel? Label, string Raw, int Remaining, int Attempt);

public class LabelSession : IAsyncDisposable
{
    readonly IReadOnlyList<LinkSetup> setups;
    readonly string trigger;
    readonly LabelStation station;
    public LabelSession(IReadOnlyList<LinkSetup> setups,string trigger,string? fixedCode)
    {
        this.setups=setups;
        this.trigger=trigger;
        station=new LabelStation {Trigger=trigger,FixedResponse=fixedCode};
    }
    private readonly List<ILinkConnection> endpoints = new();
    private TcpClient? printer, reader;
    private TaskCompletionSource<bool> disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Action<string,string>? Wire { get; set; }
    internal bool ReconnectAfterPrint { get; set; }
    private TaskCompletionSource<PrintedLabel>? printed;
    private volatile LabelEvent? reading;
    private TaskCompletionSource<LabelEvent>? sent;
    public string? Misread { set => station.Misread = value; }
    internal Action<string>? StageCompleted { get; set; }
    public event Action<LabelResult>? Updated;
    public int Remaining => station.Remaining;
    public ReadMode Mode { set => station.Mode = value; }

    private readonly SemaphoreSlim lifecycle = new(1,1);
    private bool disposed;

    internal static void ValidatePorts(IReadOnlyList<LinkSetup> links)
    {
        var duplicate=links.GroupBy(s=>s.PortNumber).FirstOrDefault(g=>g.Count()>1);
        if (duplicate!=null)
            throw new ArgumentException($"TCP port {duplicate.Key} conflict: {string.Join(" / ",duplicate.Select(s=>s.Link.Id=="zpl"?"printer (zpl)":"reader (dmcc)"))}.");
        if (links.Select(s=>s.Link.Id).Distinct().Count()!=links.Count)
            throw new ArgumentException("A label station supports one ZPL printer and one DMCC reader.");
    }

    public async Task StartAsync(CancellationToken token)
    {
        await lifecycle.WaitAsync(token);
        try
        {
            if (disposed) throw new ObjectDisposedException(nameof(LabelSession));
            if (endpoints.Count!=0) throw new InvalidOperationException("Label station already started.");
            try { await OpenAsync(token); }
            catch { await ReleaseAsync(); throw; }
        }
        finally { lifecycle.Release(); }
    }

    private async Task OpenAsync(CancellationToken token)
    {
        if (setups.Count == 0 || setups.Any(s => s.Host != "127.0.0.1" || s.Role != LinkRole.Listen ||
            s.PortNumber == null || s.Link.Id is not ("zpl" or "dmcc")))
            throw new InvalidDataException("라벨 시험에는 127.0.0.1의 TCP 수신 대기 연결이 필요합니다.");
        ValidatePorts(setups);
        station.Changed += Change;
        foreach (var setup in setups)
        {
            bool print = setup.Link.Id == "zpl";
            var endpoint = print ? station.Printer(setup) : station.Reader(setup);
            endpoints.Add(endpoint);
            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            endpoint.StatusChanged += status =>
            {
                if (status.State == ConnectionState.Waiting && !ready.TrySetResult(true) && !print) disconnected.TrySetResult(true);
                if (status.State == ConnectionState.Failed) ready.TrySetException(new IOException(status.Reason));
            };
            endpoint.Noted += note => printed?.TrySetException(new InvalidDataException(note));
            try
            {
                endpoint.Start();
                await ready.Task.WaitAsync(token);
                var socket = new TcpClient();
                if (print) printer = socket;
                else reader = socket;
                await socket.ConnectAsync(IPAddress.Loopback, setup.PortNumber!.Value).WaitAsync(token);
            }
            catch (Exception ex) when (ex is IOException or SocketException)
            {
                throw new LabelStartException(print?"printer (zpl)":"reader (dmcc)",setup.PortNumber!.Value,ex);
            }
        }
    }

    private void Change(LabelEvent e)
    {
        if (e.State == "인쇄 완료" && e.Label != null)
        {
            Updated?.Invoke(new(reader == null ? "인쇄 완료" : "판독 대기", e.Label, "", e.Remaining, 0));
            printed?.TrySetResult(e.Label);
        }
        if (e.State is "송신 완료" or "미판독") sent?.TrySetResult(e);
        if (e.State == "판독 중")
        {
            reading = e;
            Updated?.Invoke(new(e.State,e.Label,"",e.Remaining,e.Attempt));
        }
    }

    private int activeRun;
    public async Task RunAsync(string zpl, bool retry, CancellationToken token)
    {
        if(Interlocked.CompareExchange(ref activeRun,1,0)!=0) throw new InvalidOperationException("Label station already has an active run.");
        try { await RunCoreAsync(zpl,retry,token); }
        finally { Volatile.Write(ref activeRun,0); }
    }

    private async Task RunCoreAsync(string zpl, bool retry, CancellationToken token)
    {
        if (station.Misread is { } wrong && (wrong.Length is 0 or > 128 || wrong.Any(c => c < ' ' || c > '~')))
            throw new InvalidDataException("오독값은 ASCII 1~128자로 입력하세요.");
        if (printer != null && !retry)
        {
            if (!zpl.StartsWith("^XA",StringComparison.Ordinal) || zpl.IndexOf("^XZ",StringComparison.Ordinal) != zpl.Length-3 ||
                zpl.LastIndexOf("^XA",StringComparison.Ordinal) != 0 || zpl.Any(c => c > 127))
                throw new InvalidDataException("ASCII ZPL 형식 하나를 입력하세요.");
            printed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Wire?.Invoke("ZPL TX",zpl);
            await printer.GetStream().WriteAsync(Encoding.ASCII.GetBytes(zpl),0,zpl.Length,token);
            await printed.Task.WaitAsync(token);
            StageCompleted?.Invoke("zpl");
        }
        if (reader == null) return;
        if (ReconnectAfterPrint && !retry)
        {
            reader.Dispose();
            await disconnected.Task.WaitAsync(token);
            Updated?.Invoke(new("연결 해제",null,"",Remaining,0));
            reader = new TcpClient();
            await reader.ConnectAsync(IPAddress.Loopback,setups.Single(s => s.Link.Id == "dmcc").PortNumber!.Value).WaitAsync(token);
            StageCompleted?.Invoke("reconnect");
            Updated?.Invoke(new("재접속",null,"",Remaining,0));
        }
        var stream = reader.GetStream();
        reading = null;
        sent = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Wire?.Invoke("DMCC TX",trigger);
        await stream.WriteAsync(Encoding.ASCII.GetBytes(trigger + "\r\n"),0,trigger.Length+2,token);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(2));
        var bytes = new byte[512];
        int count = 0;
        try
        {
            // A cancelled net48 NetworkStream read would consume the retry response.
            if (station.Mode==ReadMode.Silent) await Task.Delay(Timeout.Infinite,timeout.Token);
            while (count < 2 || bytes[count-2] != 13 || bytes[count-1] != 10)
            {
                if (count == bytes.Length) throw new InvalidDataException("응답 길이 초과");
                int read = await stream.ReadAsync(bytes,count,bytes.Length-count).WaitAsync(timeout.Token);
                if (read == 0) throw new EndOfStreamException();
                count += read;
            }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            Updated?.Invoke(new("시간 초과",reading?.Label,"",Remaining,reading?.Attempt ?? 0));
            if (station.Mode != ReadMode.Silent) throw new IOException("시간 초과로 시험을 종료합니다.");
            return;
        }
        string raw = Encoding.ASCII.GetString(bytes,0,count);
        string value = raw.Substring(0,raw.Length-2);
        Wire?.Invoke("DMCC RX",value);
        var current = await sent.Task.WaitAsync(token);
        var expected = current.Label?.Code ?? station.FixedResponse;
        string verdict = current.State == "미판독"
            ? "미판독" : value == expected ? "일치" : "불일치";
        Updated?.Invoke(new(verdict,current.Label,raw,Remaining,current.Attempt));
    }

    public async ValueTask DisposeAsync()
    {
        await lifecycle.WaitAsync();
        try
        {
            if (disposed) return;
            disposed=true;
            await ReleaseAsync();
        }
        finally { lifecycle.Release(); }
    }

    private async ValueTask ReleaseAsync()
    {
        station.Changed -= Change;
        printer?.Dispose();
        reader?.Dispose();
        printer=reader=null;
        foreach (var endpoint in endpoints.AsEnumerable().Reverse()) await endpoint.DisposeAsync();
        endpoints.Clear();
        disconnected=new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

}
