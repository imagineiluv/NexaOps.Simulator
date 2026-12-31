using System.Net;
using System.Net.Sockets;
using NexaTestBench.Core;

namespace NexaTestBench.Links;

public sealed record LabelCase(string Id,string Fault,string Expected,int Remaining,string[] Path);
public sealed record LabelEvidence(string Id,bool Passed,string Actual,int Remaining,string[] Path,string RunId);

public sealed class LabelSuite
{
    private readonly Profile profile;
    private readonly TestMode mode;
    private readonly string zpl, trigger, code;
    public static IReadOnlyList<LabelCase> Cases { get; } =
    [
        new("normal","정상 판독","일치",0,["판독 대기","판독 중","일치"]),
        new("misread","다른 코드 수신","불일치",0,["판독 대기","판독 중","불일치"]),
        new("no-read","미판독 응답","미판독",1,["판독 대기","판독 중","미판독"]),
        new("timeout","2초간 무응답","시간 초과",1,["판독 대기","판독 중","시간 초과"]),
        new("reconnect","인쇄 후 리더 재접속","일치",0,["판독 대기","연결 해제","재접속","판독 중","일치"])
    ];

    public static IReadOnlyList<LabelCase> ExtendedCases { get; } =
    [
        new("retry-no-read","미판독 후 같은 라벨 재시도","일치",0,["판독 대기","판독 중","미판독","판독 중","일치"]),
        new("retry-timeout","시간 초과 후 같은 라벨 재시도","일치",0,["판독 대기","판독 중","시간 초과","판독 중","일치"]),
        new("repeat-print","독립 인쇄 및 판독 2회","일치",0,["판독 대기","판독 중","일치","판독 대기","판독 중","일치"])
    ];

    public LabelSuite(Profile source)
    {
        profile = source;
        if (profile.Id != "label-combined" || profile.Modes.Count != 1 || profile.Scenarios.Count != 1)
            throw new ArgumentException("Select a combined label project.");
        mode = profile.Modes.Single();
        var scenario = profile.Scenarios.Single();
        var steps = scenario.Steps;
        if (mode.Id != "listen" || mode.Caution != null || scenario.Replay || scenario.Id != "label-test" ||
            steps.Count != 5 || steps[0].To != "zpl" || steps[1].At != "zpl" || steps[2].To != "dmcc" ||
            steps[3].From != "dmcc" || steps[4].At != "client" ||
            !LinkSetup.For(profile,mode).Select(s => s.Link.Id).Order().SequenceEqual(["dmcc","zpl"]) ||
            LinkSetup.For(profile,mode).Any(s => s.Host != "127.0.0.1" || s.Role != LinkRole.Listen))
            throw new ArgumentException("Expected the combined five-step loopback template.");
        zpl = steps[0].Text;
        trigger = steps[2].Text;
        var parsed = LabelStation.Parse(zpl);
        if (parsed.Quantity != 1 || trigger.Length is 0 or > 256 || trigger.Any(c => c < ' ' || c > '~'))
            throw new ArgumentException("Use one label and a printable ASCII trigger.");
        code = parsed.Code;
    }

    public async Task<LabelEvidence> RunAsync(string id,CancellationToken stop)
    {
        var test = Cases.Concat(ExtendedCases).SingleOrDefault(c => c.Id == id) ?? throw new ArgumentException("Unknown label case.");
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        limit.CancelAfter(TimeSpan.FromSeconds(10));
        var token = limit.Token;
        token.ThrowIfCancellationRequested();
        var setups = LinkSetup.For(profile,mode).ToArray();
        var ports = new HashSet<int>();
        foreach (var setup in setups)
        {
            int port;
            do
            {
                using var probe = new TcpListener(IPAddress.Loopback,0);
                probe.Start();
                port = ((IPEndPoint)probe.LocalEndpoint).Port;
            } while (!ports.Add(port));
            setup.Set(LinkSetup.PortField,port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        string wrong = code == "BAD001" ? "BAD002" : "BAD001";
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
