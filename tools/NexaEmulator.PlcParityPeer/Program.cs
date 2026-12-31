using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaLogic.Plc.Simulator;

namespace NexaEmulator.PlcParityPeer
{
    // An actual classic net48 executable uses the native Emulator assembly and
    // generated binding redirects, not a reflection host or modern replica.
    internal static class Program
    {
        private static async Task<int> Main(string[] args)
        {
            if (args.Length != 4 || !int.TryParse(args[1], NumberStyles.None, CultureInfo.InvariantCulture, out int port)) return 2;
            try
            {
                if (args[0] == "Serve" && port == 0)
                {
                    var catalog = TagCatalog.Load(args[2], args[3], "EQ01_PLC");
                    await using var device = new PlcDevice("EQ01_PLC", IPAddress.Loopback, 0, catalog);
                    device.Memory.WriteBits(McDevice.M, 100, new[] { true, false });
                    device.Memory.WriteBits(McDevice.X, 31, new[] { true });
                    await device.StartAsync();
                    Console.WriteLine("PORT " + device.LocalEndPoint!.Port.ToString(CultureInfo.InvariantCulture));
                    // A .NET Framework parent on a UTF-8 console sends a byte order mark first; this reader skips it.
                    using var input = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
                    if (await input.ReadLineAsync() != "VERIFY") throw new InvalidOperationException("Expected local verification request.");
                    Require(device.Memory.ReadBits(McDevice.M, 101, 1)[0], "Native M101 not written.");
                    Require(device.Memory.ReadBits(McDevice.M, 400, 1)[0], "Native M400 not written.");
                    Console.WriteLine("PASS");
                    return 0;
                }

                if (args[0] == "Client" && port > 0 && port <= 65535)
                {
                    var cancel = CancellationToken.None;
                    using var client = await McClient.ConnectAsync("127.0.0.1", port, false, TimeSpan.FromSeconds(5), cancel);
                    var read = await client.ReadWordsAsync(McDevice.M, 100, 1, cancel);
                    Require(read.Ok && (client.Words(read)[0] & 1) != 0, "TestBench M100 word view mismatch.");
                    Require((await client.WriteBitsAsync(McDevice.M, 101, new[] { true }, cancel)).Ok, "Legacy bit write failed.");
                    Require((await client.WriteWordsAsync(McDevice.D, 200, new ushort[] { 0xBEEF, 0xAA55 }, cancel)).Ok, "Legacy word write failed.");
                    read = await client.ReadWordsAsync(McDevice.D, 200, 2, cancel);
                    var words = client.Words(read);
                    Require(read.Ok && words.Length == 2 && words[0] == 0xBEEF && words[1] == 0xAA55, "Legacy word read mismatch.");
                    Console.WriteLine("PASS");
                    return 0;
                }
                return 2;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
