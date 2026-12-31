using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;
using NexaTestBench.Runs;

namespace NexaTestBench.Soak
{
    internal static class Program
    {
        private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        private static readonly JsonSerializerOptions Pretty = new(Json) { WriteIndented = true };
        private static int Main(string[] args)
        {
            if (args.Length != 6 || !int.TryParse(args[1], out int duration) || duration is < 1 or > 604800 ||
                !int.TryParse(args[2], out int maximum) || maximum < 0 ||
                !int.TryParse(args[3], out int faultEvery) || faultEvery is < 0 or 1 ||
                !int.TryParse(args[4], out int segmentBytes) || segmentBytes is < 512 or > 16777216 ||
                !int.TryParse(args[5], out int segments) || segments is < 1 or > 64)
            {
                Console.Error.WriteLine("Usage: outputDirectory durationSeconds maxIterations(0=unbounded) faultEvery(0=off or >=2) segmentBytes retentionSegments");
                return 2;
            }
            string root = Path.GetFullPath(args[0]);
            if (Directory.Exists(root) || File.Exists(root)) { Console.Error.WriteLine("Output must be a new directory."); return 2; }
            Directory.CreateDirectory(root);
            for (DirectoryInfo? at=new(root);at!=null;at=at.Parent)
                if ((at.Attributes & FileAttributes.ReparsePoint)!=0) { Console.Error.WriteLine("Unsafe output path."); return 2; }
            using var stop = new CancellationTokenSource();
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; stop.Cancel(); };
            Console.CancelKeyPress += cancel;
            using var poll = new Timer(_ => { try { if (File.Exists(Path.Combine(root, "stop.request"))) stop.Cancel(); } catch (ObjectDisposedException) {} }, null, 100, 100);
            using var journal = new Journal(root, segmentBytes, segments);
            var normal = new Histogram(); var fault = new Histogram(); var hs = new Histogram();
            var stopwatch = Stopwatch.StartNew();
            DateTimeOffset started = DateTimeOffset.UtcNow;
            Resource baseline = Resource.Read(), peak = baseline;
            int cycles = 0, normalPassed = 0, expectedFaults = 0, recoveryPassed = 0, failures = 0;
            long actualHsMessages = 0, plcEvents = 0;
            bool recover = false;
            var classes = new Dictionary<string, int>(StringComparer.Ordinal);
            string? fatal = null;
            try
            {
                // Fixed ephemeral loopback addresses reused across cycles to exercise actual socket reopen.
                Profile profile = Fixture();
                while (!stop.IsCancellationRequested && (maximum == 0 || cycles < maximum) &&
                       (stopwatch.Elapsed.TotalSeconds < duration || recover))
                {
                    cycles++;
                    bool inject = !recover && faultEvery != 0 && cycles % faultEvery == 0 && (maximum == 0 || cycles < maximum);
                    bool recovering = recover;
                    var timer = Stopwatch.StartNew();
                    Cycle result;
                    try { result = Exercise(profile, inject, root, stop.Token); }
                    catch (Exception e) { result = new("exception:" + e.GetType().Name, false, false, false, 0, 0, null, "unknown", "unknown"); }
                    timer.Stop();
                    Resource resource = Resource.Read(); peak = Resource.Max(peak, resource);
                    actualHsMessages += result.HsMessages; plcEvents += result.PlcEvents;
                    if (result.HsRoundTripMs is double ms) hs.Add(ms);
                    string outcome;
                    if (stop.IsCancellationRequested) outcome = "operator-stopped";
                    else if (inject && result.Injected && result.LossObserved && !result.BothPass && result.Error == null)
                    { expectedFaults++; fault.Add(timer.Elapsed.TotalMilliseconds); recover = true; outcome = "expected-disconnect"; }
                    else if (!inject && result.BothPass && result.Error == null && result.HsRoundTripMs.HasValue && result.PlcEvents > 0)
                    {
                        normal.Add(timer.Elapsed.TotalMilliseconds);
                        if (recovering) { recoveryPassed++; recover = false; outcome = "recovery-pass"; }
                        else { normalPassed++; outcome = "normal-pass"; }
                    }
                    else
                    {
                        failures++;
                        outcome = result.Error ?? (inject ? "fault-not-observed-or-unexpected-pass" : result.BothPass ? "missing-protocol-evidence" : "unexpected-verdict");
                    }
                    classes[outcome] = classes.GetValueOrDefault(outcome) + 1;
                    journal.Append(JsonSerializer.Serialize(new { cycle=cycles, kind=inject?"fault":recovering?"recovery":"normal", outcome,
                        ms=(int)timer.Elapsed.TotalMilliseconds, hs=result.HsMessages, plc=result.PlcEvents, result.Injected, result.LossObserved,
                        result.HarnessVerdict,result.PeerVerdict, handles=resource.Handles, privateBytes=resource.PrivateBytes }, Json));
                    if (failures > 0) break; // Fail fast; do not pollute observations with blind retries.
                }
            }
            catch (Exception e) { fatal = e.GetType().Name; failures++; }
            finally { Console.CancelKeyPress -= cancel; }
            stopwatch.Stop();
            Resource final = Resource.Read(); peak = Resource.Max(peak, final);
            bool success = failures == 0 && cycles > 0 && !recover && !stop.IsCancellationRequested;
            var summary = new {
                schema="nexa-testbench-loopback-soak/1", startedUtc=started, finishedUtc=DateTimeOffset.UtcNow,
                requestedSeconds=duration, elapsedSeconds=stopwatch.Elapsed.TotalSeconds, cycles, normalPassed, expectedFaults, recoveryPassed,
                failures, success, cancelled=stop.IsCancellationRequested, pendingRecovery=recover, fatal, classes,
                cyclesPerSecond=cycles / Math.Max(.001, stopwatch.Elapsed.TotalSeconds),
                passedScenariosPerSecond=(normalPassed+recoveryPassed) / Math.Max(.001,stopwatch.Elapsed.TotalSeconds),
                scenarioLatency=normal.Summary(), faultLatency=fault.Summary(), hsRoundTrip=hs.Summary(),
                actualHsMessages, plcEvents, resourceStart=baseline, resourceEnd=final, resourcePeak=peak,
                handleDelta=final.Handles-baseline.Handles, privateByteDelta=final.PrivateBytes-baseline.PrivateBytes,
                journalSegments=segments, journalSegmentBytes=segmentBytes,
                evidenceLogDropped=journal.Dropped, evidenceRows=journal.Rows, evidenceRowsRotatedOut=journal.RotatedOut, evidenceRowsRetained=journal.Rows-journal.RotatedOut,
                note="Synthetic H01 only. Fresh sessions on the same loopback endpoints after forced HSMS disconnect; no claim of resuming a real in-flight equipment transaction. HSMS RTT is pre-send application timestamp to actual received reply, correlated using the actual peer-received primary SystemBytes (not the pre-send placeholder). HSMS count includes only received messages on both peers; PLC events are observed signal/read events, not raw frame counts."
            };
            File.WriteAllText(Path.Combine(root,"summary.json"),JsonSerializer.Serialize(summary,Pretty));
            Console.WriteLine(JsonSerializer.Serialize(summary,Json));
            return success ? 0 : stop.IsCancellationRequested && failures == 0 ? 3 : 1;
        }

        private static Profile Fixture()
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("client.json") ?? throw new InvalidDataException("fixture missing");
            JsonNode fixture = JsonNode.Parse(stream) ?? throw new InvalidDataException("fixture");
            fixture["modes"]!.AsArray().Add(new JsonObject { ["id"]="fake-client-peer", ["name"]="Synthetic client peer",
                ["target"]=new JsonArray("plc","tc"), ["hide"]=new JsonArray(), ["caution"]=false });
            fixture["scenarios"] = new JsonArray(fixture["scenarios"]!.AsArray().Single(s => (string?)s!["id"]=="H01")!.DeepClone());
            var reservations = new List<TcpListener>();
            try
            {
                foreach (JsonNode? link in fixture["links"]!.AsArray())
                {
                    var reservation = new TcpListener(IPAddress.Loopback,0); reservation.Start(); reservations.Add(reservation);
                    link!["address"] = $"127.0.0.1:{((IPEndPoint)reservation.LocalEndpoint).Port}";
                }
            }
            finally { foreach(var reservation in reservations) reservation.Stop(); }
            Profile profile=ProfileFile.Read(fixture.ToJsonString()).Profile ?? throw new InvalidDataException("invalid fixture");
            foreach (TestMode mode in profile.Modes)
                foreach (LinkSetup link in LinkSetup.For(profile,mode))
                    if (link.Host!="127.0.0.1" || link.Link.Kind is not ("hsms" or "mc3e") || link.PortNumber is null)
                        throw new InvalidDataException("Fixture is not literal loopback HSMS/MC3E.");
            return profile;
        }

        private static Cycle Exercise(Profile profile,bool inject,string root,CancellationToken stop)
        {
            using var pump = new Pump();
            return pump.Run(async () =>
            {
                await using var harness = Desk("harness");
                await using var peer = Desk("peer");
                TestMode harnessMode=profile.Modes.Single(m=>m.Id=="client"), peerMode=profile.Modes.Single(m=>m.Id=="fake-client-peer");
                var test = new ScenarioRun(harness,new ScenarioPlan(profile,harnessMode,profile.Scenarios.Single()));
                var fake = new ScenarioRun(peer,new ScenarioPlan(profile,peerMode,profile.Scenarios.Single()));
                bool injected=false,lost=false;
                long hsMessages=0, plcEvents=0;
                long sentAt=0; uint actualSystemBytes=0; bool peerReceivedPrimary=false; double? roundTrip=null;
                harness.Passed += traffic =>
                {
                    if (traffic is MessagePassed { Message:HsmsMessage message } passed)
                    {
                        if (!passed.Sent) hsMessages++;
                        var sec=message.Message;
                        if (passed.Sent && sec.Stream==2 && sec.Function==41) sentAt=Stopwatch.GetTimestamp();
                        if (!passed.Sent && sec.Stream==2 && sec.Function==42 && sentAt!=0 && peerReceivedPrimary && actualSystemBytes==sec.SystemBytes)
                            roundTrip=Stopwatch.GetElapsedTime(sentAt).TotalMilliseconds;
                    }
                    else if (traffic is SignalTurned) plcEvents++;
                };
                harness.Happened += happening =>
                {
                    if (happening is SignalsWereRead) plcEvents++;
                    if (injected && happening is StatusHappened { Before: { State: ConnectionState.Connected } } state &&
                        state.Item.Setup.Link.Id=="tc" && state.Now.State!=ConnectionState.Connected) lost=true;
                };
                peer.Happened += happening =>
                {
                    if (happening is not MessageCame { Message:HsmsMessage hs } came) return;
                    hsMessages++; // actual received HSMS message, never a pre-send placeholder.
                    if (came.Item.Setup.Link.Id!="tc" || hs.Message.Stream!=2 || hs.Message.Function!=41) return;
                    actualSystemBytes=hs.Message.SystemBytes;
                    peerReceivedPrimary=true;
                    if (inject && !injected)
                    {
                        injected=true;
                        pump.Post(_ => peer.Disconnect(came.Item),null);
                    }
                };
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(stop);
                deadline.CancelAfter(TimeSpan.FromSeconds(25));
                using var registration=deadline.Token.Register(()=>pump.Post(_=>{test.Stop();fake.Stop();},null));
                RunRecord[] records=await Task.WhenAll(test.RunAsync(),fake.RunAsync());
                bool passed=records.All(r=>r.Verdict==RunVerdict.Pass && r.Steps.Count()==r.Plan.Visible.Count);
                string? error=deadline.IsCancellationRequested && !stop.IsCancellationRequested ? "scenario-timeout" : null;
                return new Cycle(error,passed,injected,lost,hsMessages,plcEvents,roundTrip,records[0].Verdict.ToString(),records[1].Verdict.ToString());

                LinkDesk Desk(string name)=>new(new LinkChanges(Path.Combine(root,name+"-unused.json")),action=>pump.Post(_=>action(),null));
            });
        }

        private sealed record Cycle(string? Error,bool BothPass,bool Injected,bool LossObserved,long HsMessages,long PlcEvents,double? HsRoundTripMs,string HarnessVerdict,string PeerVerdict);
        private sealed record Resource(long PrivateBytes,long WorkingSetBytes,long ManagedBytes,int Handles,int Threads)
        {
            public static Resource Read(){using var p=Process.GetCurrentProcess();return new(p.PrivateMemorySize64,p.WorkingSet64,GC.GetTotalMemory(false),p.HandleCount,p.Threads.Count);}
            public static Resource Max(Resource a,Resource b)=>new(Math.Max(a.PrivateBytes,b.PrivateBytes),Math.Max(a.WorkingSetBytes,b.WorkingSetBytes),Math.Max(a.ManagedBytes,b.ManagedBytes),Math.Max(a.Handles,b.Handles),Math.Max(a.Threads,b.Threads));
        }
        private sealed class Histogram
        {
            // 1 ms bins up to 120 seconds; count every observation with bounded memory.
            private readonly long[] _bins=new long[120001]; private long _count; private double _sum; private double _max;
            public void Add(double ms){int bin=(int)Math.Min(120000,Math.Max(0,Math.Ceiling(ms)));_bins[bin]++;_count++;_sum+=ms;_max=Math.Max(_max,ms);}
            public object Summary(){long p=(long)Math.Ceiling(_count*.95), n=0; int i=0; for(;i<_bins.Length-1;i++){n+=_bins[i];if(n>=p)break;}
                return new {count=_count, meanMs=_count==0?0:_sum/_count,p95Ms=_count==0?0:i,maxMs=_max, clippedAt120s=_bins[^1]};}
        }
        private sealed class Pump : SynchronizationContext,IDisposable
        {
            private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
            private volatile bool _closed;
            public override void Post(SendOrPostCallback d,object? state){if(!_closed)try{_queue.Add((d,state));}catch(InvalidOperationException){}}
            public T Run<T>(Func<Task<T>> work)
            {
                var before=Current;SetSynchronizationContext(this);
                try
                {
                    var task=work();var timer=Stopwatch.StartNew();
                    while(!task.IsCompleted){if(timer.Elapsed.TotalSeconds>40)throw new TimeoutException("Scenario pump hard deadline.");if(_queue.TryTake(out var next,20))next.Callback(next.State);}
                    return task.GetAwaiter().GetResult();
                }
                finally {SetSynchronizationContext(before);}
            }
            public void Dispose(){_closed=true;_queue.CompleteAdding();_queue.Dispose();}
        }
        private sealed class Journal:IDisposable
        {
            private readonly string _root;
            private readonly int _maximumBytes;
            private readonly int _segments;

            public Journal(string root, int maximumBytes, int segments)
            {
                _root = root;
                _maximumBytes = maximumBytes;
                _segments = segments;
            }

            private int _index; private FileStream? _file; private readonly HashSet<int> _owned=new(); private readonly Dictionary<int,long> _rowsBySegment=new();
            public long Dropped{get;private set;} public long Rows{get;private set;} public long RotatedOut{get;private set;}
            public void Append(string json)
            {
                byte[] line=System.Text.Encoding.UTF8.GetBytes(json+"\n");
                if(line.Length>_maximumBytes){Dropped++;return;}
                if(_file is null || _file.Length+line.Length>_maximumBytes)
                {
                    if(_file!=null){_file.Dispose();_index=(_index+1)%_segments;}
                    string path=Path.Combine(_root,$"events-{_index:D3}.jsonl");
                    if(_owned.Contains(_index))
                    {
                        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("Unsafe journal segment.");
                        File.Delete(path); RotatedOut+=_rowsBySegment[_index];
                    }
                    _file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.Read);
                    _owned.Add(_index); _rowsBySegment[_index]=0;
                }
                _file.Write(line);_file.Flush();Rows++;_rowsBySegment[_index]++;
            }
            public void Dispose()=>_file?.Dispose();
        }
    }
}
