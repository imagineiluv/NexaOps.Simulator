using System.IO;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System.Net.Sockets;
using NexaTestBench.Core;

namespace NexaTestBench.Links {

public sealed record LabelCase(string Id,string Fault,string Expected,int Remaining,string[] Path);
public sealed record LabelEvidence(string Id,bool Passed,string Actual,int Remaining,string[] Path,string RunId);

public sealed class LabelSuite
{
    private readonly Profile profile;
    private readonly TestMode mode;
    private readonly string zpl, trigger, code;
    public static IReadOnlyList<LabelCase> Cases { get; } =
    new LabelCase[] {
        new("normal","정상 판독","일치",0,new[]{"판독 대기","판독 중","일치"}),
        new("misread","다른 코드 수신","불일치",0,new[]{"판독 대기","판독 중","불일치"}),
        new("no-read","미판독 응답","미판독",1,new[]{"판독 대기","판독 중","미판독"}),
        new("timeout","2초간 무응답","시간 초과",1,new[]{"판독 대기","판독 중","시간 초과"}),
        new("reconnect","인쇄 후 리더 재접속","일치",0,new[]{"판독 대기","연결 해제","재접속","판독 중","일치"} )
    };

    public static IReadOnlyList<LabelCase> ExtendedCases { get; } =
    new LabelCase[] {
        new("retry-no-read","미판독 후 같은 라벨 재시도","일치",0,new[]{"판독 대기","판독 중","미판독","판독 중","일치"}),
        new("retry-timeout","시간 초과 후 같은 라벨 재시도","일치",0,new[]{"판독 대기","판독 중","시간 초과","판독 중","일치"}),
        new("repeat-print","독립 인쇄 및 판독 2회","일치",0,new[]{"판독 대기","판독 중","일치","판독 대기","판독 중","일치"} )
    };

    public LabelSuite(Profile source)
    {
        profile = source;
        if (!ProcessLibrary.Matches(profile.Id, LabelTemplate.Combined) || profile.Modes.Count != 1 || profile.Scenarios.Count != 1)
            throw new ArgumentException("Select a combined label project.");
        mode = profile.Modes.Single();
        var scenario = profile.Scenarios.Single();
        var steps = scenario.Steps;
        if (mode.Id != "listen" || mode.Caution != null || scenario.Replay || scenario.Id != "label-test" ||
            steps.Count != 5 || steps[0].To != "zpl" || steps[1].At != "zpl" || steps[2].To != "dmcc" ||
            steps[3].From != "dmcc" || steps[4].At != "client" ||
            !LinkSetup.For(profile,mode).Select(s => s.Link.Id).OrderBy(id=>id).SequenceEqual(new[]{"dmcc","zpl"}) ||
            LinkSetup.For(profile,mode).Any(s => s.Host != "127.0.0.1" || s.Role != LinkRole.Listen || s.Link.Kind!="tcp" ||
                s.Link.Client!="client" || s.Link.Server!=s.Link.Id))
            throw new ArgumentException("Expected the combined five-step loopback template.");
        LabelSession.ValidatePorts(LinkSetup.For(profile,mode).ToArray());
        zpl = steps[0].Text;
        trigger = steps[2].Text;
        var parsed = LabelStation.Parse(zpl);
        if (parsed.Quantity != 1 || trigger.Length is 0 or > 256 || trigger.Any(c => c < ' ' || c > '~'))
            throw new ArgumentException("Use one label and a printable ASCII trigger.");
        code = parsed.Code;
    }

    private LinkSetup[] TemporaryLinks()
    {
        var setups=LinkSetup.For(profile,mode).ToArray();
        var ports = new HashSet<int>();
        foreach (var setup in setups)
        {
            int port;
            do
            {
                var probe = new TcpListener(IPAddress.Loopback,0);
                try { probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port; } finally { probe.Stop(); }
            } while (!ports.Add(port));
            setup.Set(LinkSetup.PortField,port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return setups;
    }

    public sealed record LineEvent(int Sequence,DateTimeOffset Time,string Job,string Product,string Device,string State,long? Label,string? Value,string? Code128)
    {
        public CycleSegment[] Completed { get; init; } = Array.Empty<CycleSegment>();
    }

    private static string Modules(string value)
    {
        var row=new ZXing.OneD.Code128Writer().encode(value);
        return new string('0',12)+string.Concat(row.Select(bar=>bar?'1':'0'))+new string('0',12);
    }

    public async Task<object> RunLineAsync(string id,CancellationToken stop,Action<LineEvent>? progress=null,
        string? secondCode=null,string? readerTrigger=null,string? feedMode=null,Action<string,string>? wire=null,
        Action<CycleTrace>? measured=null)
    {
        if (id is not ("line-normal" or "line-reconnect" or "line-misread")) throw new ArgumentException("Unknown line case.");
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var token=limit.Token;
        token.ThrowIfCancellationRequested();
        if (feedMode is not (null or "normal" or "sensor-retry")) throw new ArgumentException("Unknown mock feed mode.");
        secondCode ??= code=="TB-SECOND" ? "TB-OTHER" : "TB-SECOND";
        readerTrigger ??= trigger;
        if (string.IsNullOrWhiteSpace(secondCode) || secondCode==code || secondCode.Length>128 ||
            secondCode.Any(c=>c is < ' ' or >= '~' or '^' or '>'))
            throw new ArgumentException("Use a distinct printable Code 128 product ID without ^, > or ~ (1-128 characters).");
        if (string.IsNullOrWhiteSpace(readerTrigger) || readerTrigger.Length>256 || readerTrigger.Any(c=>c is < ' ' or > '~'))
            throw new ArgumentException("Use a printable ASCII reader trigger (1-256 characters).");
        int offset=zpl.IndexOf("^FD",zpl.IndexOf("^BC",StringComparison.Ordinal),StringComparison.Ordinal)+3;
        string secondCommand=zpl.Remove(offset,code.Length).Insert(offset,secondCode);
        if (LabelStation.Parse(secondCommand).Code!=secondCode) throw new InvalidDataException("Cannot map the barcode field.");
        await using var session=new LabelSession(TemporaryLinks(),readerTrigger,null);
        session.Wire=wire;
        var events=new List<LineEvent>();
        var segments = new List<CycleSegment>();
        int emitted = 0;
        var clock = new System.Diagnostics.Stopwatch();
        long NowUs() => clock.Elapsed.Ticks / 10;
        void Record(string key, string device, string kind, long start)
        {
            lock (segments)
            {
                string[] after = segments.Count == 0 ? Array.Empty<string>() : new[] { segments[segments.Count-1].Id };
                segments.Add(new CycleSegment(key,device,kind,start,NowUs(),after));
            }
        }
        string run=Guid.NewGuid().ToString("N");
        var replied=new HashSet<long>();
        int good=0, rejected=0;
        await session.StartAsync(token);
        clock.Start();
        for (int i=1;i<=2;i++)
        {
            string job=run+"-"+i;
            string product=i==1 ? code : secondCode;
            string command=i==1 ? zpl : secondCommand;
            if (LabelStation.Parse(command).Code!=product) throw new InvalidDataException("Cannot map the barcode field.");
            var bars=Modules(product);
            session.ReconnectAfterPrint=i==2 && id=="line-reconnect";
            session.Misread=i==2 && id=="line-misread" ? code : null;
            long? label=null;
            string? response=null;
            void Emit(string device,string state,string? value=null)
            {
                lock (segments)
                {
                    var update=new LineEvent(events.Count+1,DateTimeOffset.UtcNow,job,product,device,state,label,value,device=="printer"?bars:null)
                    {
                        Completed = segments.Skip(emitted).ToArray()
                    };
                    emitted = segments.Count;
                    events.Add(update);
                    progress?.Invoke(update);
                }
            }
            void Observe(LabelResult result)
            {
                if (result.Label!=null)
                {
                    if (result.Label.Code!=product || (label!=null && label!=result.Label.Job))
                        throw new InvalidDataException("Unexpected product or label identity.");
                    label=result.Label.Job;
                }
                if (result.State=="판독 대기") Emit("printer",result.State,product);
                else
                {
                    if (result.Raw.Length!=0) response=result.Raw.TrimEnd('\r','\n');
                    Emit("reader",result.State,response);
                }
            }
            if (feedMode!=null)
            {
                Emit("pc-mock","dispatch",product);
                Emit("robot-mock","load",product);
                bool detected=false;
                for (int attempt=1;attempt<=2 && !detected;attempt++)
                {
                    Emit("conveyor-mock","move",product);
                    long moveStart = NowUs();
                    await Task.Delay(120,token);
                    Record($"job{i}.move{attempt}", "conveyor-mock", "Processing", moveStart);
                    detected=feedMode!="sensor-retry" || i!=2 || attempt==2;
                    Emit("sensor-mock",detected?"present":"timeout",detected?product:null);
                    Emit("conveyor-mock","stop",product);
                    if (!detected)
                    {
                        long waitStart = NowUs();
                        await Task.Delay(250,token);
                        Record($"job{i}.retry{attempt}", "sensor-mock", "Retry", waitStart);
                    }
                }
                if (!detected) throw new TimeoutException("Mock product sensor did not confirm arrival.");
            }
            Emit("plc-mock","request",product);
            session.Updated+=Observe;
            long exchangeStart = NowUs();
            session.StageCompleted = stage =>
            {
                Record($"job{i}.{stage}", stage == "zpl" ? "printer" : "reader",
                    stage == "zpl" ? "Communication" : "Retry", exchangeStart);
                exchangeStart = NowUs();
            };
            try { await session.RunAsync(command,false,token); }
            finally { session.StageCompleted=null; session.Updated-=Observe; }
            Record($"job{i}.dmcc", "reader", "Communication", exchangeStart);
            long verifyStart = NowUs();
            token.ThrowIfCancellationRequested();
            if (label==null || !replied.Add(label.Value) || session.Remaining!=0 || response==null)
                throw new InvalidDataException("Duplicate or incomplete label response.");
            bool match=response==product;
            if (match) good++; else rejected++;
            Record($"job{i}.verify", "plc-mock", "Processing", verifyStart);
            Emit("plc-mock",match?"OK":"NG",response);
            if (feedMode!=null)
            {
                Emit("robot-mock",match?"pack":"reject",product);
                Emit("sensor-mock","clear",null);
                Emit("pc-mock",match?"accepted":"rejected",response);
            }
        }
        var cycle = new CycleTrace("nexa-cycle/1", rejected == 0 ? "Pass" : "Fail", segments.ToArray(), null);
        measured?.Invoke(cycle);
        return new { id,runId=run,readerTrigger,good,rejected,pending=session.Remaining,events,cycle };
    }
    internal string PrintedCode => code;
    public Task<LabelEvidence> RunAsync(string id,CancellationToken stop) => RunAsync(id,null,stop);
    internal async Task<LabelEvidence> RunAsync(string id,string? wrongOverride,CancellationToken stop)
    {
        var test = Cases.Concat(ExtendedCases).SingleOrDefault(c => c.Id == id) ?? throw new ArgumentException("Unknown label case.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var token = limit.Token;
        token.ThrowIfCancellationRequested();
        var setups = TemporaryLinks();
        string wrong = wrongOverride ?? (code == "BAD001" ? "BAD002" : "BAD001");
        if(wrong==code || wrong.Length>32 || wrong.Any(c=>c<' '||c>'~'))
            throw new ArgumentException("Synthetic misread must be a distinct bounded printable code.");
        await using var session = new LabelSession(setups,trigger,null)
        {
            Mode = id switch { "no-read" or "retry-no-read" => ReadMode.NoRead, "timeout" or "retry-timeout" => ReadMode.Silent, _ => ReadMode.Normal },
            Misread = id == "misread" ? wrong : null, ReconnectAfterPrint = id == "reconnect"
        };
        var events = new System.Collections.Concurrent.ConcurrentQueue<LabelResult>();
        session.Updated += events.Enqueue;
        await session.StartAsync(token);
        await session.RunAsync(zpl,false,token);
        token.ThrowIfCancellationRequested();
        bool verified = true;
        if (id is "retry-no-read" or "retry-timeout" or "repeat-print")
        {
            var first = events.Last();
            bool retry = id != "repeat-print";
            verified = first.Label?.Code == code && first.Remaining == (retry ? 1 : 0) &&
                first.Raw == (id switch { "retry-no-read" => "NO READ\r\n", "retry-timeout" => "", _ => code + "\r\n" });
            session.Mode = ReadMode.Normal;
            await session.RunAsync(zpl,retry,token);
            token.ThrowIfCancellationRequested();
            var second = events.Last();
            verified &= first.Label != null && second.Label != null &&
                (retry ? first.Label.Job == second.Label.Job : first.Label.Job != second.Label.Job);
        }
        var path = events.Select(e => e.State).ToArray();
        var last = events.Last();
        string expectedRaw = id switch { "timeout" => "", "no-read" => "NO READ\r\n",
            "misread" => wrong + "\r\n", _ => code + "\r\n" };
        bool passed = verified && path.SequenceEqual(test.Path) && last.State == test.Expected &&
            last.Label?.Code == code && last.Raw == expectedRaw && last.Remaining == test.Remaining;
        return new(id,passed,last.State,last.Remaining,path,Guid.NewGuid().ToString("N"));
    }
}

}
