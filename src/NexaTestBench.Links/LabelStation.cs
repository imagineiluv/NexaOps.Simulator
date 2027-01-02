using NexaOps.Common.Tcp;
using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
using System.Text;

using NexaTestBench.Core;

namespace NexaTestBench.Links {

public enum ReadMode { Normal, NoRead, Silent }
public sealed record PrintedLabel(long Job, string Code, int Quantity, int Copy = 1);
public sealed record LabelEvent(DateTimeOffset Time, string State, PrintedLabel? Label, string? Response, int Remaining, int Attempt);

/// <summary>One station per project. Opening a project never starts either connection.</summary>
public sealed class LabelStation
{
    private readonly object _gate = new();
    private readonly LinkedList<PrintedLabel> _waiting = new();
    private readonly Queue<PrintedLabel> _held = new();
    private readonly SemaphoreSlim _reader = new(1, 1);
    private long _job;
    private int _remaining, _attempt;
    private bool _paperOut;

    public event Action<LabelEvent>? Changed;
    public int Remaining { get { lock (_gate) return _remaining; } }
    public ReadMode Mode { get; set; }
    public string? Misread { get; set; }
    public string Trigger { get; init; } = "||>TRIGGER ON";
    public string NoRead { get; init; } = "NO READ";
    public string? FixedResponse { get; init; }
    public TimeSpan Delay { get; init; } = TimeSpan.FromMilliseconds(100);

    public ILinkConnection Printer(LinkSetup setup) => new Endpoint(setup, this, true);
    public ILinkConnection Reader(LinkSetup setup) => new Endpoint(setup, this, false);

    public void SetPaperOut(bool empty)
    {
        lock (_gate)
        {
            _paperOut = empty;
            while (!_paperOut && _held.TryDequeue(out var pending)) Complete(pending);
        }
    }

    internal void Print(string zpl)
    {
        var (code, quantity) = Parse(zpl);
        lock (_gate)
        {
            if (_waiting.Count + _held.Count >= 10000) throw new FormatException("인쇄 대기열이 가득 찼습니다.");
            var job = new PrintedLabel(++_job, code, quantity);
            if (_paperOut)
            {
                _held.Enqueue(job);
                Notify("용지 없음", job);
            }
            else Complete(job);
        }
    }

    private void Complete(PrintedLabel label)
    {
        _waiting.AddLast(label);
        _remaining += label.Quantity;
        Notify("인쇄 완료", label);
    }

    private void Notify(string state, PrintedLabel? label, string? response = null, int attempt = 0)
        => Changed?.Invoke(new(DateTimeOffset.UtcNow, state, label, response, _remaining, attempt));

    internal static (string Code, int Quantity) Parse(string zpl)
    {
        if (!zpl.StartsWith("^XA", StringComparison.Ordinal) || !zpl.EndsWith("^XZ", StringComparison.Ordinal))
            throw new FormatException("ZPL 시작 또는 종료 명령을 확인하세요.");
        string? code = null;
        int quantity = 1;
        bool barcode = false, data = false;
        foreach (string raw in zpl.Substring(3,zpl.Length-6).Split('^'))
        {
            string command = raw.TrimEnd('\r','\n');
            if (command.Length == 0) continue;
            if (command.Length < 2 || (data && command != "FS")) throw new FormatException("ZPL 필드 오류");
            switch (command.Substring(0,2))
            {
                case "FO": case "BY": case "CF": case "A0": case "CI": case "LL": case "PW": break;
                case "BC":
                    if (barcode || code != null) throw new FormatException("Code 128 필드는 하나만 지원합니다.");
                    barcode = true;
                    break;
                case "FD":
                    data = true;
                    if (barcode)
                    {
                        code = command.Substring(2);
                        if (code.Length is 0 or > 128 || code.Any(c => c is < ' ' or > '~' or '>' or '~'))
                            throw new FormatException("지원하지 않는 Code 128 데이터입니다.");
                    }
                    break;
                case "FS":
                    if (!data) throw new FormatException("인쇄 데이터가 없습니다.");
                    data = barcode = false;
                    break;
                case "PQ":
                    if (!int.TryParse(command.Substring(2), NumberStyles.None, CultureInfo.InvariantCulture, out quantity)
                        || quantity is < 1 or > 9999) throw new FormatException("인쇄 수량을 확인하세요.");
                    break;
                default: throw new FormatException("지원하지 않는 ZPL 명령 ^" + command.Substring(0,2));
            }
        }
        if (code == null || data || barcode) throw new FormatException("완성된 Code 128 필드가 필요합니다.");
        return (code, quantity);
    }

    internal async Task TriggerAsync(Func<string, Task> send, CancellationToken stop)
    {
        await _reader.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            PrintedLabel? label;
            int attempt;
            lock (_gate)
            {
                label = FixedResponse == null ? _waiting.First?.Value : null;
                attempt = ++_attempt;
                Notify("판독 중", label, attempt: attempt);
            }
            await Task.Delay(Delay, stop).ConfigureAwait(false);
            var mode = Mode;
            if (mode == ReadMode.Silent)
            {
                lock (_gate) Notify("무응답", label, attempt: attempt);
                return;
            }
            string? code = mode == ReadMode.Normal ? FixedResponse ?? label?.Code : null;
            if (code != null) code = Misread ?? code;
            try { await send(code ?? NoRead).ConfigureAwait(false); }
            catch
            {
                lock (_gate) Notify("송신 실패", label, attempt: attempt);
                throw;
            }
            lock (_gate)
            {
                if (code != null && label != null)
                {
                    _waiting.RemoveFirst();
                    _remaining--;
                    if (label.Copy < label.Quantity) _waiting.AddFirst(label with { Copy = label.Copy + 1 });
                }
                Notify(code == null ? "미판독" : "송신 완료", label, code ?? NoRead, attempt);
            }
        }
        finally { _reader.Release(); }
    }

    private sealed class LabelFrame : ITcpFraming
    {
        private readonly bool print;
        public LabelFrame(bool printer)=>print=printer;
        public FrameState Find(ReadOnlySpan<byte> bytes,out int length,out int used)
        {
            var delimiter=print?End:Line;
            int index=bytes.IndexOf(delimiter.AsSpan());
            used=index<0?0:index+delimiter.Length;
            length=print?used:Math.Max(index,0);
            int max=print?65536:4096;
            if (used>max || (index<0 && bytes.Length>=max)) return FrameState.Bad;
            return index<0?FrameState.More:FrameState.Done;
        }
        private static readonly byte[] End=Encoding.ASCII.GetBytes("^XZ"), Line={13,10};
        public byte[] Wrap(byte[] message)=>message.Concat(Line).ToArray();
    }

    private sealed class Endpoint : SocketLink
    {
        readonly LabelStation station;
        readonly bool printer;
        public Endpoint(LinkSetup setup,LabelStation station,bool printer):base(setup)
        {
            this.station=station;
            this.printer=printer;
        }
        protected override void Listening() => Report(ConnectionState.Waiting);
        protected override ITcpFraming Framing => new LabelFrame(printer);
        protected override string FormatHint => printer ? "ZPL ^XA…^XZ" : "DMCC ASCII CRLF";

        protected override async Task ServeAsync(TcpSession session, CancellationToken stop)
        {
            Report(ConnectionState.Connected);
            while (true)
            {
                var frame = await session.ReadAsync(stop).ConfigureAwait(false);
                string text = Encoding.GetEncoding(28591).GetString(frame);
                if (printer)
                {
                    try { station.Print(text); }
                    catch (FormatException error) { Note(error.Message); }
                }
                else if (text == station.Trigger)
                    await station.TriggerAsync(async value =>
                        await session.SendAsync(Encoding.ASCII.GetBytes(value), stop).ConfigureAwait(false), stop).ConfigureAwait(false);
                else Note("등록되지 않은 판독 명령입니다.");
            }
        }
    }
}

}
