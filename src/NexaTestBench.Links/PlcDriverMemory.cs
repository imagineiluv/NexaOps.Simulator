using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaLogic.Plc.Simulator;

namespace NexaTestBench.Links
{
    /// <summary>
    /// The same vendored NexaLogic engine as NexaEmulator.Runtime.PlcDevice.
    /// TestBench historically admits SM bits and arbitrary non-bit word devices;
    /// native NexaLogic 0.2.0 does not have SM and considers F/SB bit devices.
    /// Each incompatible raw device has a separate native McStationMemory bank
    /// (SM maps to M, word-only compatibility maps to D), so addresses cannot alias.
    /// No shadow bit/word dictionaries or alternative command implementation.
    /// </summary>
    internal sealed class PlcDriverMemory
    {
        private readonly Dictionary<byte, McStationMemory> _compatibility = new();
        public McStationMemory Primary { get; } = new(McStationIdentity.Default, "TestBench");

        public (McStationMemory Memory, McDevice Device) For(byte code, bool nativeBit = false)
        {
            bool bit = nativeBit || PlcAddress.IsBit(code);
            if (McDeviceInfo.TryFromBinaryCode(code, out McDevice native) && McDeviceInfo.IsBitDevice(native) == bit)
                return (Primary, native);
            if (!_compatibility.TryGetValue(code, out McStationMemory? bank))
            {
                bank = new McStationMemory(McStationIdentity.Default, $"TestBench compatibility {code:X2}");
                _compatibility.Add(code, bank);
            }
            return (bank, bit ? McDevice.M : McDevice.D);
        }

        public bool ReadBit(PlcAddress address)
        {
            var (memory, device) = For(address.Device);
            return memory.ReadBits(device, address.Number, 1)[0];
        }

        public void SetBit(PlcAddress address, bool on)
        {
            var (memory, device) = For(address.Device);
            memory.WriteBits(device, address.Number, new[] { on });
        }
    }
}
