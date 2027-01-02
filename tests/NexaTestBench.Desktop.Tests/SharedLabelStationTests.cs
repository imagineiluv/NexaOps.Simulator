using System;
using System.Collections.Concurrent;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using NexaEmulator.Configuration;
using NexaEmulator.Runtime;
using NexaEmulator.Workflows;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Common.Labels;
using Xunit;

namespace NexaTestBench.Desktop.Tests
{
    public sealed class SharedLabelStationTests
    {
        [Fact]
        public async Task ActualEmulatorReaderPrinterSharePinnedProjectReceiptAndWire()
        {
            string root = Path.Combine(Path.GetTempPath(), "nexa-label-pinned-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                var settings = LabelSettings(root);
                using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(12));
                var runs=new ConcurrentQueue<RunEvent>();
                var traces=new ConcurrentQueue<TcpWorkflowTrace>();
                await using var host = await EmulatorHost.StartAsync(settings, engine=>{engine.Progress+=(sender,e)=>runs.Enqueue(e);engine.TcpTrace+=traces.Enqueue;});
                var printer = host.Devices.Single(d => d.Name == "printer");
                var reader = host.Devices.Single(d => d.Name == "reader");
                Assert.Null(printer.Error); Assert.Null(reader.Error);
                foreach(var device in host.Devices) { var entry=Assert.Single(device.Engine!.Workflows); Assert.True(entry.IsRunnable,string.Join(";",entry.Errors)); }
                Assert.Same(printer.Label, reader.Label); Assert.NotNull(printer.Label);
                var station = printer.Label!;
                var events = new ConcurrentQueue<LabelStationEvent>();
                station.Changed += events.Enqueue;
                using var printPeer = new TcpClient();
                using var readPeer = new TcpClient();
                await printPeer.ConnectAsync(IPAddress.Loopback, printer.Tcp!.BoundPort);
                await readPeer.ConnectAsync(IPAddress.Loopback, reader.Tcp!.BoundPort);
                byte[] job = Encoding.ASCII.GetBytes("^XA^FO30,30^BCN,80,Y,N,N^FD001ABC^FS^PQ2^XZ");
                await printPeer.GetStream().WriteAsync(job, 0, 9, limit.Token);
                await printPeer.GetStream().WriteAsync(job, 9, job.Length-9, limit.Token);
                try { await Until(() => station.Remaining == 2, limit.Token); } catch(OperationCanceledException) { throw new Exception(string.Join(";",runs.Select(r=>r.Kind+":"+r.Status+":"+r.Message))+" traces="+string.Join(";",traces.Select(t=>t.Direction+":"+t.Hex))); }
                // A second print is independently ordered on the same persistent connection.
                byte[] next = Encoding.ASCII.GetBytes("^XA^BC^FD000B^FS^PQ1^XZ");
                await printPeer.GetStream().WriteAsync(next, 0, next.Length, limit.Token);
                await Until(() => station.Remaining == 3, limit.Token);
                var printed = events.First(e => e.Label?.Code == "001ABC").Label!;
                var pixels = LabelTrial.Barcode(printed.Code);
                var decoded = new ZXing.BarcodeReaderGeneric().Decode(pixels.Pixels,pixels.Width,pixels.Height,
                    ZXing.RGBLuminanceSource.BitmapFormat.BGRA32);
                Assert.Equal("001ABC", decoded.Text);
                station.Misread = "001ABD";
                Assert.Equal("001ABD", await Trigger(readPeer, limit.Token));
                station.Misread = null;
                Assert.Equal("001ABC", await Trigger(readPeer, limit.Token));
                Assert.Equal("000B", await Trigger(readPeer, limit.Token));
                Assert.Equal("NO READ", await Trigger(readPeer, limit.Token));
                Assert.Equal(0, station.Remaining);
                var completed = events.Where(e => e.Outcome == LabelReadOutcome.Sent).ToArray();
                Assert.Equal(new[] { printed.Job, printed.Job }, completed.Take(2).Select(e => e.Label!.Job));
                Assert.Equal(new[] { 1, 2, 1 }, completed.Select(e => e.Label!.Copy));
                Assert.Equal(pixels.Pixels, LabelTrial.Barcode(printed.Code).Pixels);
            }
            finally { Directory.Delete(root, true); }
        }

        private static EmulatorSettings LabelSettings(string folder)
        {
            var settings = new EmulatorSettings { BaseDirectory = folder };
            void Add(string name, string mode, string start, string end, string node)
            {
                Directory.CreateDirectory(Path.Combine(folder, name));
                var model = new WorkflowModel(name, name) { Trigger = new TriggerSpec { Kind = TriggerKind.TcpReceived, Written = true } };
                model.AddNode(EmulatorNodeTypes.Find(node)!, 0, 0);
                model.Save(Path.Combine(folder, name, "label.workflow"));
                settings.Devices.Add(new DeviceSettings
                {
                    Name = name, Port = 0, ListenAddress = "127.0.0.1", WorkflowFolder = name,
                    Tcp = new TcpDeviceSettings
                    {
                        Encoding = "us-ascii", StartHex = start, EndHex = end, MaximumWireBytes = 65536, MaximumPeers = 2,
                        Label = new LabelDeviceSettings { Role = mode, StationId = "fixture", DelayMs = 10 }
                    }
                });
            }
            Add("printer","Printer","5E5841","5E585A","label.print");
            Add("reader","Reader","","0D0A","label.read");
            return settings;
        }

        private static async Task Until(Func<bool> predicate, CancellationToken token)
        {
            while (!predicate()) { token.ThrowIfCancellationRequested(); await Task.Delay(10,token); }
        }

        private static async Task<string> Trigger(TcpClient peer,CancellationToken token)
        {
            byte[] phrase = Encoding.ASCII.GetBytes("||>TRIGGER ON\r\n");
            await peer.GetStream().WriteAsync(phrase,0,phrase.Length,token);
            using var cancel = token.Register(peer.Close);
            var bytes = new System.Collections.Generic.List<byte>();
            byte[] one = new byte[1];
            while (bytes.Count < 512)
            {
                Assert.Equal(1, await peer.GetStream().ReadAsync(one,0,1));
                bytes.Add(one[0]);
                if (bytes.Count >= 2 && bytes[bytes.Count-2] == 13 && bytes.Last() == 10)
                    return Encoding.ASCII.GetString(bytes.Take(bytes.Count-2).ToArray());
            }
            throw new InvalidDataException("No framed response");
        }
        [Fact]
        public async Task PrintedReceiptIsImageSourceAndReaderMismatchCannotChangeIt()
        {
            var station = new LabelStationEngine();
            var receipt = station.Print("^XA^FO30,30^BCN,80,Y,N,N^FD001ABC^FS^PQ2^XZ");
            Assert.Equal("001ABC", receipt.Code);
            Assert.Equal(2, receipt.Quantity);
            byte[] originalPixels = LabelTrial.Barcode(receipt.Code).Pixels;
            var pixels = LabelTrial.Barcode(receipt.Code);
            var decoded = new ZXing.BarcodeReaderGeneric().Decode(pixels.Pixels, pixels.Width, pixels.Height,
                ZXing.RGBLuminanceSource.BitmapFormat.BGRA32);
            Assert.Equal(ZXing.BarcodeFormat.CODE_128, decoded.BarcodeFormat);
            Assert.Equal("001ABC", decoded.Text);
            station.Misread = "001ABD";
            string? actual = null;
            var attempt = await station.TriggerAsync(value => { actual = value; return Task.CompletedTask; }, CancellationToken.None);
            Assert.Equal("001ABD", actual);
            Assert.Equal(receipt.Job, attempt.Label!.Job);
            Assert.Equal(1, attempt.Label.Copy);
            Assert.Equal("001ABC", attempt.Label.Code);
            Assert.Equal(originalPixels, LabelTrial.Barcode(attempt.Label.Code).Pixels);
            Assert.Equal(1, station.Remaining);
        }

        [Fact]
        public async Task FifoCopiesAndUncertainSendRetainOriginalAndNeverLeakProjects()
        {
            var station = new LabelStationEngine();
            var other = new LabelStationEngine();
            var first = station.Print("^XA^BC^FD000A^FS^PQ2^XZ");
            var second = station.Print("^XA^BC^FD000B^FS^PQ1^XZ");
            Assert.Equal(3, station.Remaining);
            Assert.Equal(0, other.Remaining);
            await Assert.ThrowsAsync<System.IO.IOException>(() => station.TriggerAsync(_ =>
                Task.FromException(new System.IO.IOException("synthetic unknown send")), CancellationToken.None));
            Assert.Equal(3, station.Remaining);
            station.Mode = LabelReadMode.Silent;
            var silent = await station.TriggerAsync(_ => throw new Exception("No send allowed"), CancellationToken.None);
            Assert.Equal(LabelReadOutcome.Silent, silent.Outcome);
            Assert.Equal(first.Job, silent.Label!.Job);
            station.Mode = LabelReadMode.Normal;
            var replies = new ConcurrentQueue<string>();
            var attempts = await Task.WhenAll(Enumerable.Range(0,3).Select(_ =>
                station.TriggerAsync(s => { replies.Enqueue(s); return Task.CompletedTask; }, CancellationToken.None)));
            Assert.Equal(new[] { "000A", "000A", "000B" }, replies.ToArray());
            Assert.Equal(new[] { 1,2,1 }, attempts.Select(a => a.Label!.Copy));
            Assert.Equal(new[] { first.Job, first.Job, second.Job }, attempts.Select(a => a.Label!.Job));
            Assert.Equal(0, station.Remaining);
            var empty = await other.TriggerAsync(_ => Task.CompletedTask, CancellationToken.None);
            Assert.Equal(LabelReadOutcome.NoRead, empty.Outcome);
            Assert.Null(empty.Label);
        }

        [Fact]
        public async Task PrinterFaultsHoldJobsUntilAllClearAndRecoveryDoesNotDuplicate()
        {
            var station = new LabelStationEngine();
            station.SetPrinterFaults(PrinterFault.PaperOut | PrinterFault.RibbonOut | PrinterFault.HeadOpen | PrinterFault.Paused);
            var held = station.Print("^XA^BC^FD001ABC^FS^PQ2^XZ");
            Assert.Equal(0, station.Remaining);
            Assert.Throws<FormatException>(() => station.Print("^XA^BC^FDmissing-end^FS"));
            station.SetPrinterFaults(PrinterFault.HeadOpen);
            Assert.Equal(0, station.Remaining);
            station.SetPrinterFaults(PrinterFault.None);
            station.SetPrinterFaults(PrinterFault.None);
            Assert.Equal(2, station.Remaining);
            var result = await station.TriggerAsync(_ => Task.CompletedTask, CancellationToken.None);
            Assert.Equal(held.Job, result.Label!.Job);
            Assert.Equal(1, station.Remaining);
        }
    }
}
