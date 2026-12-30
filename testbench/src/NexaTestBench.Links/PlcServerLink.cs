using System.Buffers.Binary;
using Nexa.Components.Tcp;
using NexaTestBench.Core;

namespace NexaTestBench.Links;

/// <summary>PLC를 대신해 MC 3E 요청에 답한다. 신호의 값을 기억하고, 시험 대상이 쓴 값도 받는다.</summary>
internal sealed class PlcServerLink : SocketLink, ISignalLink
{
    private const ushort Done = 0x0000, BadPoints = 0xC051, BadCommand = 0xC059, BadLength = 0xC061;

    private readonly Lock _gate = new();
    private readonly (string Name, PlcAddress Address)[] _signals;
    private readonly Dictionary<PlcAddress, bool> _bits = [];
    private readonly Dictionary<PlcAddress, ushort> _words = [];
    private readonly HashSet<byte> _told = [];

    public PlcServerLink(LinkSetup setup) : base(setup)
    {
        _signals = [.. setup.Profile.Signals.Select(signal => (signal.Key, PlcAddress.Parse(signal.Value)))];
        foreach ((string name, PlcAddress address) in _signals) _bits[address] = setup.Profile.SignalsOn.Contains(name);
    }

    public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;
    public event Action<IReadOnlyList<string>>? SignalsRead;

    protected override TcpFramingOptions Framing => TcpFramingOptions.Custom(new PlcFrame.Codec(answers: false));

    protected override int MaximumPeers => 8;

    protected override string FormatHint => "MC 프로토콜 3E 프레임의 바이너리 형식인지 확인하세요. ASCII 형식은 지원하지 않습니다.";

    public Task SetAsync(string signal, bool on, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        lock (_gate) _bits[_signals.First(item => item.Name == signal).Address] = on;
        TellSignals();
        return Task.CompletedTask;
    }

    public Task<bool> ReadAsync(string signal, CancellationToken cancellationToken)
    {
        lock (_gate) return Task.FromResult(_bits[_signals.First(item => item.Name == signal).Address]);
    }

    protected override async Task ServeAsync(ITcpSession session, CancellationToken stop)
    {
        Report(ConnectionState.Connected);
        TellSignals();
        while (true)
        {
            TcpFrame frame = await session.ReadAsync(stop).ConfigureAwait(false);
            if (PlcFrame.IsSwapped(frame.Payload.Span))
                NoteOnce($"{Korean.Josa(Peer, "이", "가")} MC 3E 요청의 머리를 00 50으로 보냅니다. 표준은 50 00입니다. 같은 순서로 답했지만, 실제 미쓰비시 PLC와는 통신하지 못할 수 있습니다.");
            (ushort code, byte[] data, bool changed) = Run(frame.Payload.Span);
            await session.SendAsync(PlcFrame.Answer(frame.Payload.Span, code, data), stop).ConfigureAwait(false);
            if (changed) TellSignals();
        }
    }

    private void TellSignals()
    {
        // 값을 읽은 순서대로 알려야 나중 값이 화면에 남는다.
        lock (_gate) SignalsChanged?.Invoke(_signals.ToDictionary(item => item.Name, item => _bits[item.Address]));
    }

    private (ushort Code, byte[] Data, bool Changed) Run(ReadOnlySpan<byte> request)
    {
        bool swapped = PlcFrame.IsSwapped(request);
        ushort command = request.Length >= 15 ? BinaryPrimitives.ReadUInt16LittleEndian(request[11..]) : (ushort)0;
        ushort unit = request.Length >= 15 ? BinaryPrimitives.ReadUInt16LittleEndian(request[13..]) : (ushort)0;
        if (command is not (PlcFrame.Read or PlcFrame.Write) || unit is not (PlcFrame.Bits or PlcFrame.Words))
        {
            NoteOnce($"테스터가 모르는 PLC 명령입니다(명령 {command:X4}, 부명령 {unit:X4}). 오류 {BadCommand:X4}로 답했습니다.");
            return (BadCommand, [], false);
        }

        if (request.Length < 21) return (BadLength, [], false);
        var start = new PlcAddress(request[18], request[15] | (request[16] << 8) | (request[17] << 16));
        int count = BinaryPrimitives.ReadUInt16LittleEndian(request[19..]);
        ReadOnlySpan<byte> sent = request[21..];
        bool bits = unit == PlcFrame.Bits;
        if (count == 0 || count > (bits ? PlcFrame.MaximumBits : PlcFrame.MaximumWords) || (bits && !PlcAddress.IsBit(start.Device))) return (BadPoints, [], false);
        int length = bits || !PlcAddress.IsBit(start.Device) ? count : count * 16;
        TellUnknown(start, length);
        if (command == PlcFrame.Read && SignalsRead is not null && _signals.Where(item => IsIn(item.Address, start, length)).Select(item => item.Name).ToArray() is { Length: > 0 } read)
            SignalsRead(read);

        lock (_gate)
        {
            if (command == PlcFrame.Read) return (Done, bits ? PlcFrame.Pack(ReadBits(start, count), swapped) : ReadWords(start, count), false);
            if (sent.Length != (bits ? (count + 1) / 2 : count * 2)) return (BadLength, [], false);
            return (Done, [], bits ? WriteBits(start, PlcFrame.Unpack(sent, count, swapped)) : WriteWords(start, count, sent));
        }
    }

    private bool[] ReadBits(PlcAddress start, int count) =>
        [.. Enumerable.Range(0, count).Select(offset => _bits.GetValueOrDefault(start with { Number = start.Number + offset }))];

    private byte[] ReadWords(PlcAddress start, int count)
    {
        var bytes = new byte[count * 2];
        bool[] bits = PlcAddress.IsBit(start.Device) ? ReadBits(start, count * 16) : [];
        for (int index = 0; index < count; index++)
        {
            int value = bits.Length == 0 ? _words.GetValueOrDefault(start with { Number = start.Number + index }) : 0;
            for (int bit = 0; bit < 16 && bits.Length > 0; bit++)
                if (bits[(index * 16) + bit]) value |= 1 << bit;
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2), (ushort)value);
        }

        return bytes;
    }

    private bool WriteBits(PlcAddress start, bool[] values)
    {
        bool changed = false;
        for (int offset = 0; offset < values.Length; offset++)
        {
            PlcAddress address = start with { Number = start.Number + offset };
            changed |= _bits.GetValueOrDefault(address) != values[offset] && _signals.Any(item => item.Address == address);
            _bits[address] = values[offset];
        }

        return changed;
    }

    private bool WriteWords(PlcAddress start, int count, ReadOnlySpan<byte> sent)
    {
        if (PlcAddress.IsBit(start.Device))
        {
            var bits = new bool[count * 16];
            for (int bit = 0; bit < bits.Length; bit++) bits[bit] = (sent[bit / 8] & (1 << (bit % 8))) != 0;
            return WriteBits(start, bits);
        }

        for (int index = 0; index < count; index++) _words[start with { Number = start.Number + index }] = BinaryPrimitives.ReadUInt16LittleEndian(sent[(index * 2)..]);
        return false;
    }

    private static bool IsIn(PlcAddress address, PlcAddress start, int count) =>
        address.Device == start.Device && address.Number >= start.Number && address.Number < start.Number + count;

    /// <summary>시험 대상과 프로필의 주소가 어긋난 것을 알아채게, 신호가 하나도 없는 곳을 쓰면 장치마다 한 번 알린다.</summary>
    private void TellUnknown(PlcAddress start, int count)
    {
        if (_signals.Any(item => IsIn(item.Address, start, count))) return;
        lock (_gate) if (!_told.Add(start.Device)) return;
        Note($"{Korean.Josa(Peer, "이", "가")} 프로필에 없는 주소 {Korean.Josa(start.ToString(), "을", "를")} 읽거나 썼습니다. 테스터가 기억한 값이 없으면 0으로 답합니다.");
    }
}
