using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Globalization;
namespace NexaOps.Common.Labels {
public enum LabelReadMode { Normal, NoRead, Silent }
public enum LabelReadOutcome { Sent, NoRead, Silent, Uncertain }
[Flags] public enum PrinterFault { None=0, PaperOut=1,RibbonOut=2,HeadOpen=4,Paused=8 }
public sealed class PrintedReceipt {
    public PrintedReceipt(long job,string code,int quantity,int copy=1) { Job=job;Code=code;Quantity=quantity;Copy=copy; }
    public long Job {get;} public string Code {get;} public int Quantity {get;} public int Copy {get;}
}
public sealed class LabelStationEvent {
    internal LabelStationEvent(DateTimeOffset time,string state,PrintedReceipt? label,string? response,int remaining,int attempt,LabelReadOutcome? outcome) { Time=time;State=state;Label=label;Response=response;Remaining=remaining;Attempt=attempt;Outcome=outcome; }
    public DateTimeOffset Time {get;} public string State {get;} public PrintedReceipt? Label {get;} public string? Response {get;} public int Remaining {get;} public int Attempt {get;} public LabelReadOutcome? Outcome {get;}
}
/// <summary>Owned by one project. Send completion is local wire acceptance, never physical ACK.</summary>
public sealed class LabelStationEngine {
    private readonly object _gate = new();
    private readonly LinkedList<PrintedReceipt> _waiting = new();
    private readonly Queue<PrintedReceipt> _held = new();
    private readonly SemaphoreSlim _reader = new(1, 1);
    private long _job;
    private int _remaining, _attempt;
    private PrinterFault _faults;

    public event Action<LabelStationEvent>? Changed;
    public int Remaining { get { lock (_gate) return _remaining; } }
    public LabelReadMode Mode { get; set; }
    public string? Misread { get; set; }
    public string Trigger { get; set; } = "||>TRIGGER ON";
    public string NoRead { get; set; } = "NO READ";
    public string? FixedResponse { get; set; }
    public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(100);


    public void SetPrinterFaults(PrinterFault faults)
    {
        lock (_gate)
        {
            _faults = faults;
            while (_faults == PrinterFault.None && _held.Count > 0) Complete(_held.Dequeue());
        }
    }

    public PrintedReceipt Print(string zpl)
    {
        var (code, quantity) = Parse(zpl);
        lock (_gate)
        {
            if (_waiting.Count + _held.Count >= 10000) throw new FormatException("인쇄 대기열이 가득 찼습니다.");
            var job = new PrintedReceipt(++_job, code, quantity);
            if (_faults != PrinterFault.None)
            {
                _held.Enqueue(job);
                Notify("용지 없음", job);
            }
            else Complete(job);
            return job;
        }
    }

    private void Complete(PrintedReceipt label)
    {
        _waiting.AddLast(label);
        _remaining += label.Quantity;
        Notify("인쇄 완료", label);
    }

    private LabelStationEvent Notify(string state, PrintedReceipt? label, string? response = null, int attempt = 0, LabelReadOutcome? outcome = null)
    {
        var e = new LabelStationEvent(DateTimeOffset.UtcNow, state, label, response, _remaining, attempt, outcome);
        foreach(var callback in Changed?.GetInvocationList() ?? Array.Empty<Delegate>())
            try { ((Action<LabelStationEvent>)callback)(e); }
            catch(Exception error) { AppLog.HandlerFailed("Label observer", error); }
        return e;
    }

    public static (string Code, int Quantity) Parse(string zpl)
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

    public async Task<LabelStationEvent> TriggerAsync(Func<string, Task> send, CancellationToken stop)
    {
        await _reader.WaitAsync(stop).ConfigureAwait(false);
        try
        {
            PrintedReceipt? label;
            int attempt;
            lock (_gate)
            {
                label = FixedResponse == null ? _waiting.First?.Value : null;
                attempt = ++_attempt;
                Notify("판독 중", label, attempt: attempt);
            }
            await Task.Delay(Delay, stop).ConfigureAwait(false);
            var mode = Mode;
            if (mode == LabelReadMode.Silent)
            {
                lock (_gate) return Notify("무응답", label, attempt: attempt, outcome: LabelReadOutcome.Silent);
            }
            string? code = mode == LabelReadMode.Normal ? FixedResponse ?? label?.Code : null;
            if (code != null) code = Misread ?? code;
            try { await send(code ?? NoRead).ConfigureAwait(false); }
            catch
            {
                lock (_gate) Notify("송신 실패", label, attempt: attempt, outcome: LabelReadOutcome.Uncertain);
                throw;
            }
            lock (_gate)
            {
                if (code != null && label != null)
                {
                    _waiting.RemoveFirst();
                    _remaining--;
                    if (label.Copy < label.Quantity) _waiting.AddFirst(new PrintedReceipt(label.Job,label.Code,label.Quantity,label.Copy+1));
                }
                return Notify(code == null ? "미판독" : "송신 완료", label, code ?? NoRead, attempt, code == null ? LabelReadOutcome.NoRead : LabelReadOutcome.Sent);
            }
        }
        finally { _reader.Release(); }
    }

}
}