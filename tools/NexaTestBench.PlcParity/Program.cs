using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.PlcParity
{
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            if (args.Length != 3 || !OperatingSystem.IsWindows()) return 2;
            string legacy = Path.GetFullPath(args[0]), map = Path.GetFullPath(args[1]), config = Path.GetFullPath(args[2]);
            try
            {
                using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("pair.json")!;
                using var reader = new StreamReader(stream);
                Profile profile = ProfileFile.Read(await reader.ReadToEndAsync()).Profile ?? throw new InvalidDataException("Fixture");
                // Direction 1: actual legacy net48 PlcDevice (vendor + relay) serves TestBench.
                using (Process native = Native("Serve", 0))
                {
                    try
                    {
                        string ready = await Line(native);
                        Require(ready.StartsWith("PORT ",StringComparison.Ordinal),"Legacy endpoint unavailable: "+ready);
                        int port=int.Parse(ready[5..],System.Globalization.CultureInfo.InvariantCulture);
                        await using var modern = new Peer(Setup("dial",port));
                        await modern.Until(ConnectionState.Connected);
                        Require(await modern.Signals.ReadAsync("Ready",CancellationToken.None),"Legacy M100");
                        Require(await modern.Signals.ReadAsync("Door",CancellationToken.None),"Legacy X1F");
                        await modern.Signals.SetAsync("Start",true,CancellationToken.None);
                        await modern.Signals.SetAsync("Far",true,CancellationToken.None);
                        native.StandardInput.WriteLine("VERIFY");native.StandardInput.Flush();
                        Require(await Line(native)=="PASS","Legacy failed verification of modern writes.");
                        await Exit(native);
                        Console.WriteLine("PASS: TestBench poll/read/write <-> actual net48 Emulator PlcDevice.");
                    }
                    finally {await KillOwned(native);}
                }

                // Direction 2: actual legacy net48 McClient talks to TestBench's shared driver.
                int listenPort=FreePort();
                await using (var modern = new Peer(Setup("wait",listenPort)))
                {
                    await modern.Until(ConnectionState.Waiting);
                    for(int iteration=0;iteration<2;iteration++)
                    {
                        using Process native=Native("Client",listenPort);
                        try{Require(await Line(native)=="PASS","Legacy client failed.");await Exit(native);}
                        finally{await KillOwned(native);}
                        await modern.Until(ConnectionState.Waiting);
                        Require(await modern.Signals.ReadAsync("Start",CancellationToken.None),"Modern signal did not reflect legacy write.");
                    }
                    Console.WriteLine("PASS: actual net48 Emulator McClient word+bit read/write -> TestBench (2 connections; same memory, reconnect).");
                }
                return 0;

                LinkSetup Setup(string mode,int port)
                {
                    var setup=LinkSetup.For(profile,profile.Modes.Single(m=>m.Id==mode)).Single(x=>x.Link.Id=="plc");
                    setup.Set(LinkSetup.HostField,LinkSetup.ThisComputer);
                    setup.Set(LinkSetup.PortField,port.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    Require(setup.Host=="127.0.0.1" && setup.PortNumber==port,"Loopback setup required.");
                    return setup;
                }
                Process Native(string mode,int port)
                {
                    var info=new ProcessStartInfo(legacy) { UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardInput=true,RedirectStandardError=true };
                    foreach(string arg in new[]{mode,port.ToString(System.Globalization.CultureInfo.InvariantCulture),map,config})info.ArgumentList.Add(arg);
                    return Process.Start(info) ?? throw new IOException("Native child startup failed.");
                }
            }
            catch(Exception e){Console.Error.WriteLine(e);return 1;}
        }
        private static void Require(bool condition,string message){if(!condition)throw new InvalidOperationException(message);}
        private static int FreePort(){using var probe=new TcpListener(IPAddress.Loopback,0);probe.Start();return ((IPEndPoint)probe.LocalEndpoint).Port;}
        private static async Task<string> Line(Process child)
        {
            string? response=await child.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(30));
            if(response is null){string detail=await child.StandardError.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(3));throw new IOException("Native child ended: "+detail);}
            return response;
        }
        private static async Task Exit(Process child)
        {
            await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            if(child.ExitCode!=0)throw new IOException("Native child failed: "+await child.StandardError.ReadToEndAsync());
        }
        private static async Task KillOwned(Process child)
        {
            if(!child.HasExited){child.Kill();await child.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(5));}
        }
        private sealed class Peer : IAsyncDisposable
        {
            private readonly ILinkConnection _link;private volatile LinkStatus? _status;
            public Peer(LinkSetup setup){_link=LinkConnections.Open(setup);_link.StatusChanged+=status=>_status=status;_link.Start();}
            public ISignalLink Signals=>(ISignalLink)_link;
            public async Task Until(ConnectionState wanted)
            {
                var timer=Stopwatch.StartNew();
                while(_status?.State!=wanted)
                {if(timer.Elapsed.TotalSeconds>15)throw new TimeoutException($"Expected {wanted}, got {_status}");await Task.Delay(25);}
            }
            public ValueTask DisposeAsync()=>_link.DisposeAsync();
        }
    }
}
