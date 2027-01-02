using NexaOps.Common.Tcp;
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaLogic.Plc.Simulator;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>PLC를 대신해 MC 3E 요청에 답한다. 신호의 값을 기억하고, 시험 대상이 쓴 값도 받는다.</summary>
    internal sealed class PlcServerLink : SocketLink, ISignalLink, ITypedPlcLink
    {
        private const ushort Done = 0x0000, BadPoints = 0xC051, BadCommand = 0xC059, BadLength = 0xC061;

        private readonly object _gate = new();
        private readonly (string Name, PlcAddress Address)[] _signals;
        private readonly PlcDriverMemory _driver = new();
        private readonly IReadOnlyDictionary<string, PlcItemDefinition> _fields;
        internal bool TryDebugSet(string name, bool expected, bool value)
        {
            lock (_gate)
            {
                var address = _signals.First(s => s.Name == name).Address;
                if (_driver.ReadBit(address) != expected) return false;
                _driver.SetBit(address,value);
            }
            TellSignals();
            return true;
        }

        internal McStationMemory SharedMemory => _driver.Primary;
        private readonly HashSet<byte> _nativeBitDevices;
        private bool IsBitDevice(byte code) => PlcAddress.IsBit(code) || _nativeBitDevices.Contains(code);
        private (McStationMemory Memory, McDevice Device) For(byte code) => _driver.For(code, _nativeBitDevices.Contains(code));
        private readonly HashSet<byte> _told = new();

        public PlcServerLink(LinkSetup setup) : base(setup)
        {
            _fields = setup.Profile.PlcItems.ToDictionary(x => x.Key, x => x.Value);
            _nativeBitDevices = _fields.Values.Where(field => field.IsBitDevice).Select(field => field.DeviceCode).ToHashSet();
            _signals = setup.Profile.Signals.Select(signal => (signal.Key, PlcAddress.Parse(signal.Value))).Select(item => ((string Name, PlcAddress Address))item).ToArray();
            foreach ((string name, PlcAddress address) in _signals) _driver.SetBit(address, setup.Profile.SignalsOn.Contains(name));
        }

        public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;
        public event Action<IReadOnlyList<string>>? SignalsRead;
        public event Action<string, string>? FieldObserved;

        protected override ITcpFraming Framing => new PlcFrame.Framing(answers: false);

        protected override int MaximumPeers => 8;

        protected override string FormatHint => "MC 프로토콜 3E 프레임의 바이너리 형식인지 확인하세요. ASCII 형식은 지원하지 않습니다.";

        public Task SetAsync(string signal, bool on, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_gate) _driver.SetBit(_signals.First(item => item.Name == signal).Address, on);
            TellSignals();
            return Task.CompletedTask;
        }

        public Task<bool> ReadAsync(string signal, CancellationToken cancellationToken)
        {
            lock (_gate) return Task.FromResult(_driver.ReadBit(_signals.First(item => item.Name == signal).Address));
        }

        public Task<string> ReadFieldAsync(string name, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            lock (_gate) return Task.FromResult(ReadField(_fields[name]));
        }
        private string ReadField(PlcItemDefinition field)
        {
            var (memory, device) = For(field.DeviceCode);
            return field.IsBitDevice ? field.DecodeBits(memory.ReadBits(device, field.Start, field.Points)) :
                field.Decode(memory.ReadWords(device, field.Start, field.WordCount));
        }

        public Task<string> WriteFieldAsync(string name, string value, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            PlcItemDefinition field = _fields[name];
            var address = new PlcAddress(field.DeviceCode, field.Start);
            if (field.ReadOnly) throw new InvalidOperationException("PLC read-only alias cannot be written.");
            string canonical = field.CanonicalValue(value);
            if (canonical != value) throw new FormatException("Expected canonical PLC value.");
            lock (_gate)
            {
                var (memory, device) = For(address.Device);
                if (field.IsBitDevice) memory.WriteBits(device, address.Number, field.EncodeBits(value));
                else memory.WriteWordsMasked(device, address.Number, field.Encode(value), field.CreateMasks());
                return Task.FromResult(ReadField(field));
            }
        }
        private string? FieldValue(PlcItemDefinition field)
        {
            try { return ReadField(field); }
            catch (FormatException) { return null; }
        }
        internal Task<ushort[]> ReadWordsAsync(PlcAddress address, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            address.ValidateWordSpan(count);
            lock (_gate)
            {
                var (memory, device) = For(address.Device);
                return Task.FromResult(memory.ReadWords(device, address.Number, count));
            }
        }

        internal Task WriteWordsAsync(PlcAddress address, ushort[] words, CancellationToken token)
        {
            if (words is null) throw new ArgumentNullException(nameof(words));
            return WriteMaskedWordsAsync(address, words, Enumerable.Repeat(ushort.MaxValue, words.Length).ToArray(), token);
        }

        internal Task WriteMaskedWordsAsync(PlcAddress address, ushort[] words, ushort[] masks, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (words is null || masks is null || words.Length != masks.Length) throw new ArgumentException("Word and mask lengths must agree.");
            address.ValidateWordSpan(words.Length);
            lock (_gate)
            {
                var (memory, device) = For(address.Device);
                memory.WriteWordsMasked(device, address.Number, words, masks);
                return Task.CompletedTask;
            }
        }
        protected override async Task ServeAsync(TcpSession session, CancellationToken stop)
        {
            Report(ConnectionState.Connected);
            TellSignals();
            while (true)
            {
                byte[] request = await session.ReadAsync(stop).ConfigureAwait(false);
                if (PlcFrame.IsSwapped(request))
                    NoteOnce($"{Korean.Josa(Peer, "이", "가")} MC 3E 요청의 머리를 00 50으로 보냅니다. 표준은 50 00입니다. 같은 순서로 답했지만, 실제 미쓰비시 PLC와는 통신하지 못할 수 있습니다.");
                (ushort code, byte[] data, bool changed) = Run(request, out var observed);
                await session.SendAsync(PlcFrame.Answer(request, code, data), stop).ConfigureAwait(false);
                if (changed) TellSignals();
                foreach (var value in observed) FieldObserved?.Invoke(value.Name, value.Value);
            }
        }

        private void TellSignals()
        {
            // 값을 읽은 순서대로 알려야 나중 값이 화면에 남는다.
            lock (_gate) SignalsChanged?.Invoke(_signals.ToDictionary(item => item.Name, item => _driver.ReadBit(item.Address)));
        }

        private (ushort Code, byte[] Data, bool Changed) Run(ReadOnlySpan<byte> request, out IReadOnlyList<(string Name, string Value)> observed)
        {
            observed = Array.Empty<(string, string)>();
            bool swapped = PlcFrame.IsSwapped(request);
            ushort command = request.Length >= 15 ? BinaryPrimitives.ReadUInt16LittleEndian(request[11..]) : (ushort)0;
            ushort unit = request.Length >= 15 ? BinaryPrimitives.ReadUInt16LittleEndian(request[13..]) : (ushort)0;
            if (command is not (PlcFrame.Read or PlcFrame.Write) || unit is not (PlcFrame.Bits or PlcFrame.Words))
            {
                NoteOnce($"테스터가 모르는 PLC 명령입니다(명령 {command:X4}, 부명령 {unit:X4}). 오류 {BadCommand:X4}로 답했습니다.");
                return (BadCommand, Array.Empty<byte>(), false);
            }

            if (request.Length < 21) return (BadLength, Array.Empty<byte>(), false);
            var start = new PlcAddress(request[18], request[15] | (request[16] << 8) | (request[17] << 16));
            int count = BinaryPrimitives.ReadUInt16LittleEndian(request[19..]);
            ReadOnlySpan<byte> sent = request[21..];
            bool bits = unit == PlcFrame.Bits;
            if (count == 0 || count > (bits ? PlcFrame.MaximumBits : PlcFrame.MaximumWords) || (bits && !IsBitDevice(start.Device))) return (BadPoints, Array.Empty<byte>(), false);
            int length = bits || !IsBitDevice(start.Device) ? count : count * 16;
            TellUnknown(start, length);
            if (command == PlcFrame.Read && SignalsRead is not null && _signals.Where(item => IsIn(item.Address, start, length)).Select(item => item.Name).ToArray() is { Length: > 0 } read)
                SignalsRead(read);

            lock (_gate)
            {
                bool writing = command == PlcFrame.Write;
                int expected = bits ? (count + 1) / 2 : count * 2;
                if (writing && sent.Length != expected) return (BadLength, Array.Empty<byte>(), false);
                if (writing && bits && _fields.Values.Any(f => f.IsBitDevice && Overlaps(f, start, count)) &&
                    !sent.SequenceEqual(PlcFrame.Pack(PlcFrame.Unpack(sent, count, swapped), swapped)))
                    return (BadLength, Array.Empty<byte>(), false);
                var affected = writing ? _signals.Where(item => IsIn(item.Address, start, length))
                    .Select(item => item.Address).Distinct().ToArray() : Array.Empty<PlcAddress>();
                bool[] before = affected.Select(_driver.ReadBit).ToArray();
                // Capture before/after under the native command gate. A same-value
                // write is evidence only when the request spans the complete field.
                var typed = writing
                    ? _fields.Where(x => Overlaps(x.Value, start, length))
                        .Select(x => (x.Key, Field: x.Value, Before: FieldValue(x.Value))).ToArray()
                    : Array.Empty<(string Key, PlcItemDefinition Field, string? Before)>();

                // Keep the existing TestBench command/length/error policy; native
                // driver executes the validated canonical command and owns all memory.
                // Old TestBench readers ignored surplus bytes; keep that behavior.
                var (memory, device) = For(start.Device);
                byte[] body = new byte[6 + (writing ? expected : 0)];
                request.Slice(15, 6).CopyTo(body);
                body[3] = (byte)device;
                if (writing)
                {
                    // TestBench historically masks bit nibbles and accepts swapped
                    // legacy packing. Normalize to native driver canonical bits.
                    if (bits) PlcFrame.Pack(PlcFrame.Unpack(sent, count, swapped), false).CopyTo(body, 6);
                    else sent.CopyTo(body.AsSpan(6));
                }
                // HandleCommand returns an empty payload for a successful write
                // AND some rejected writes. Require the real synchronous native
                // Client write event for this command before acknowledging. The
                // desk gate serializes all clients and host writes; additionally
                // scope the handler to this memory/device/address/thread and
                // unsubscribe even when the driver throws.
                int observedWrites = 0;
                int requestThread = Environment.CurrentManagedThreadId;
                int requestAddress = start.Number;
                EventHandler<McDeviceWrittenEventArgs> confirm = (_, write) =>
                {
                    if (Environment.CurrentManagedThreadId == requestThread &&
                        write.Source == McWriteSource.Client && write.Device == device &&
                        write.StartNumber == requestAddress)
                        observedWrites++;
                };
                if (writing) memory.Written += confirm;
                byte[] data;
                try { data = memory.HandleCommand(command, unit, body); }
                finally { if (writing) memory.Written -= confirm; }
                if (data is null || data.Length != (writing ? 0 : expected) || (writing && observedWrites != 1))
                {
                    NoteOnce($"공유 PLC 드라이버의 요청 {command:X4}/{unit:X4} ({start}) 완료를 확인하지 못했습니다(오류 {BadLength:X4}).");
                    return (BadLength, Array.Empty<byte>(), false);
                }
                bool changed = writing && affected.Select(_driver.ReadBit).Where((value, index) => value != before[index]).Any();
                observed = typed.Select(x => (x.Key, x.Field, x.Before, Value: FieldValue(x.Field)))
                    .Where(x => x.Value is not null && (x.Before != x.Value ||
                       start.Number <= x.Field.Start && start.Number + length >= x.Field.Start + x.Field.AddressCount))
                    .Select(x => (x.Key, x.Value!)).ToArray();
                if (!writing && bits && swapped)
                    data = PlcFrame.Pack(PlcFrame.Unpack(data, count, false), true);
                return (Done, data, changed);
            }
        }
        private static bool Overlaps(PlcItemDefinition field, PlcAddress start, int count) =>
            field.OverlapsSpan(start.Device, start.Number, count);
        private static bool IsIn(PlcAddress address, PlcAddress start, int count) =>
            address.Device == start.Device && address.Number >= start.Number && address.Number < start.Number + count;

        /// <summary>시험 대상과 프로필의 주소가 어긋난 것을 알아채게, 신호가 하나도 없는 곳을 쓰면 장치마다 한 번 알린다.</summary>
        private void TellUnknown(PlcAddress start, int count)
        {
            if (_signals.Any(item => IsIn(item.Address, start, count)) || _fields.Values.Any(field => Overlaps(field, start, count))) return;
            lock (_gate) if (!_told.Add(start.Device)) return;
            Note($"{Korean.Josa(Peer, "이", "가")} 프로필에 없는 주소 {Korean.Josa(start.ToString(), "을", "를")} 읽거나 썼습니다. 테스터가 기억한 값이 없으면 0으로 답합니다.");
        }
    }
}
