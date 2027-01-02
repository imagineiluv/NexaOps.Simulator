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
    private readonly NexaOps.Common.Labels.LabelStationEngine engine=new();
    public LabelStation() {
        engine.Changed+=e=>Changed?.Invoke(new LabelEvent(e.Time,e.State,e.Label==null?null:new PrintedLabel(e.Label.Job,e.Label.Code,e.Label.Quantity,e.Label.Copy),e.Response,e.Remaining,e.Attempt));
    }
    public event Action<LabelEvent>? Changed;
    public int Remaining => engine.Remaining;
    public ReadMode Mode { get=>(ReadMode)engine.Mode; set=>engine.Mode=(NexaOps.Common.Labels.LabelReadMode)value; }
    public string? Misread { get=>engine.Misread; set=>engine.Misread=value; }
    public string Trigger { get=>engine.Trigger; init=>engine.Trigger=value; }
    public string NoRead { get=>engine.NoRead; init=>engine.NoRead=value; }
    public string? FixedResponse { get=>engine.FixedResponse; init=>engine.FixedResponse=value; }
    public TimeSpan Delay { get=>engine.Delay; init=>engine.Delay=value; }
    public ILinkConnection Printer(LinkSetup setup)=>new Endpoint(setup,this,true);
    public ILinkConnection Reader(LinkSetup setup)=>new Endpoint(setup,this,false);
    public void SetPaperOut(bool empty)=>engine.SetPrinterFaults(empty?NexaOps.Common.Labels.PrinterFault.PaperOut:NexaOps.Common.Labels.PrinterFault.None);
    internal void Print(string zpl)=>engine.Print(zpl);
    internal static (string Code,int Quantity) Parse(string zpl)=>NexaOps.Common.Labels.LabelStationEngine.Parse(zpl);
    internal Task TriggerAsync(Func<string,Task> send,CancellationToken stop)=>engine.TriggerAsync(send,stop);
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
