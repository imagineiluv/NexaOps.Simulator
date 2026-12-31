using System;
using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Common;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>CIM을 대신해 실제 PLC의 신호를 정한 간격으로 읽는다. 쓰기는 <see cref="SetAsync"/>를 부를 때만 한다.</summary>
    internal sealed class PlcClientLink : SocketLink, ISignalLink, ITypedPlcLink
    {
        /// <summary>이만큼 떨어진 신호까지는 한 번에 읽는다.</summary>
        private const int MaximumGap = 16, MaximumBlock = 256;

        private readonly (string Name, PlcAddress Address)[] _signals;
        private readonly (PlcAddress Start, int Count)[] _blocks;
        private readonly TimeSpan _interval;
        private readonly IReadOnlyDictionary<string, PlcItemDefinition> _fields;
        private readonly (PlcAddress Start, int Count)[] _wordBlocks;
        private readonly ConcurrentDictionary<string, string> _localWrites = new();
        private readonly SemaphoreSlim _wordGate = new(1, 1);
        private volatile TcpSession? _session;
        private volatile bool _swapped;

        public PlcClientLink(LinkSetup setup) : base(setup)
        {
            _signals = setup.Profile.Signals.Select(signal => (signal.Key, PlcAddress.Parse(signal.Value))).Select(item => ((string Name, PlcAddress Address))item).ToArray();
            _blocks = BlocksOf(_signals.Select(signal => signal.Address)).ToArray();
            _fields = setup.Profile.PlcItems.ToDictionary(x => x.Key, x => x.Value);
            _wordBlocks = WordBlocksOf(_fields.Values).ToArray();
            _interval = Seconds(LinkOptionNames.Poll, 0.1);
        }

        public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;
        public event Action<string, string>? FieldObserved;

        event Action<IReadOnlyList<string>>? ISignalLink.SignalsRead
        {
            add { }
            remove { }
        }

        protected override ITcpFraming Framing => new PlcFrame.Framing(answers: true);

        protected override string FormatHint => "PLC의 통신 설정이 MC 프로토콜, 바이너리 코드인지 확인하세요.";

        protected override TimeSpan ReadLimit => AnswerLimit;

        public async Task SetAsync(string signal, bool on, CancellationToken cancellationToken)
        {
            TcpSession session = _session ?? throw new InvalidOperationException("연결되어 있지 않습니다.");
            PlcAddress address = _signals.First(item => item.Name == signal).Address;
            byte[] answer = await AskAsync(session, PlcFrame.Request(PlcFrame.Write, PlcFrame.Bits, address, 1, PlcFrame.Pack(new[] { on }, _swapped), AnswerLimit), cancellationToken).ConfigureAwait(false);
            if (CodeOf(answer) is not 0 and ushort code) throw new InvalidOperationException($"PLC가 {Korean.Josa(address.ToString(), "을", "를")} 쓰지 못하게 합니다(오류 {code:X4}).");
        }

        public async Task<bool> ReadAsync(string signal, CancellationToken cancellationToken)
        {
            TcpSession session = _session ?? throw new InvalidOperationException("연결되어 있지 않습니다.");
            PlcAddress address = _signals.First(item => item.Name == signal).Address;
            byte[] answer = await AskAsync(session, PlcFrame.Request(PlcFrame.Read, PlcFrame.Bits, address, 1, Array.Empty<byte>(), AnswerLimit), cancellationToken).ConfigureAwait(false);
            return ReasonToRefuse(answer, address, 1) is string reason ? throw new InvalidOperationException(reason) : PlcFrame.Unpack(answer.AsSpan(11), 1, _swapped)[0];
        }

        public async Task<string> ReadFieldAsync(string name, CancellationToken token)
        {
            PlcItemDefinition field = _fields[name];
            return field.Decode(await ReadWordsAsync(new PlcAddress(field.DeviceCode, field.Start), field.WordCount, token).ConfigureAwait(false));
        }

        public async Task<string> WriteFieldAsync(string name, string value, CancellationToken token)
        {
            PlcItemDefinition field = _fields[name];
            if (field.IsWordBit) throw new InvalidOperationException("Remote masked word-bit write requires a native atomic operation. No read-modify-write is attempted.");
            ushort[] words = field.Encode(value);
            TcpSession session = _session ?? throw new InvalidOperationException("PLC is disconnected.");
            await _wordGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                // Polling and typed writes share this gate in addition to the existing
                // per-request TCP exchange lock. The pre-write snapshot cannot consume
                // the suppression marker before the actual command is sent.
                if (!ReferenceEquals(_session, session)) throw new InvalidOperationException("PLC session changed before the typed write; no command sent.");
                // Retain suppression on unknown outcome until observed/reconnected.
                _localWrites[name] = field.Decode(words);
                await WriteWordsAsync(session, new PlcAddress(field.DeviceCode, field.Start), words, token).ConfigureAwait(false);
                // Confirmation comes from the very same TCP session as the write.
                // A replacement connection must never prove the outcome of an old write.
                string actual = field.Decode(await ReadWordsAsync(session, new PlcAddress(field.DeviceCode, field.Start), field.WordCount, token).ConfigureAwait(false));
                if (!ReferenceEquals(_session, session)) throw new InvalidOperationException("PLC session changed before write confirmation.");
                return actual;
                // If the outcome is unknown, retain suppression conservatively until
                // observed/reconnected; no local write can become incoming evidence.
            }
            finally { _wordGate.Release(); }
        }
        internal async Task<ushort[]> ReadWordsAsync(PlcAddress address, int count, CancellationToken token)
        {
            address.ValidateWordSpan(count);
            token.ThrowIfCancellationRequested();
            TcpSession session = _session ?? throw new InvalidOperationException("PLC is disconnected.");
            return await ReadWordsAsync(session, address, count, token).ConfigureAwait(false);
        }
        private async Task<ushort[]> ReadWordsAsync(TcpSession session, PlcAddress address, int count, CancellationToken token)
        {
            byte[] answer = await AskAsync(session, PlcFrame.Request(PlcFrame.Read, PlcFrame.Words, address, count, Array.Empty<byte>(), AnswerLimit), token).ConfigureAwait(false);
            if (CodeOf(answer) != 0 || answer.Length != 11 + count * 2)
                throw new InvalidOperationException($"PLC word read was not confirmed ({address}, end code {CodeOf(answer):X4}).");
            var words = new ushort[count];
            for (int i = 0; i < count; i++) words[i] = BinaryPrimitives.ReadUInt16LittleEndian(answer.AsSpan(11 + i * 2, 2));
            return words;
        }

        internal async Task WriteWordsAsync(PlcAddress address, ushort[] words, CancellationToken token)
        {
            if (words is null) throw new ArgumentNullException(nameof(words));
            address.ValidateWordSpan(words.Length);
            token.ThrowIfCancellationRequested();
            TcpSession session = _session ?? throw new InvalidOperationException("PLC is disconnected.");
            await WriteWordsAsync(session, address, words, token).ConfigureAwait(false);
        }
        private async Task WriteWordsAsync(TcpSession session, PlcAddress address, ushort[] words, CancellationToken token)
        {
            address.ValidateWordSpan(words.Length);
            token.ThrowIfCancellationRequested();
            byte[] data = new byte[words.Length * 2];
            for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2, 2), words[i]);
            byte[] answer = await AskAsync(session, PlcFrame.Request(PlcFrame.Write, PlcFrame.Words, address, words.Length, data, AnswerLimit), token).ConfigureAwait(false);
            if (CodeOf(answer) != 0 || answer.Length != 11)
                throw new InvalidOperationException($"PLC word write was not confirmed ({address}, end code {CodeOf(answer):X4}).");
        }
        protected override async Task ServeAsync(TcpSession session, CancellationToken stop)
        {
            Dictionary<string, bool>? last = null;
            Dictionary<string, string>? lastFields = null;
            var turn = new PeriodicWait(_interval);
            while (true)
            {
                var bits = new Dictionary<PlcAddress, bool>();
                foreach ((PlcAddress start, int count) in _blocks)
                {
                    byte[] answer = await AskAsync(session, PlcFrame.Request(PlcFrame.Read, PlcFrame.Bits, start, count, Array.Empty<byte>(), AnswerLimit), stop).ConfigureAwait(false);
                    if (ReasonToRefuse(answer, start, count) is string reason)
                    {
                        ReportEnd(reason);
                        return;
                    }

                    bool[] values = PlcFrame.Unpack(answer.AsSpan(11), count, _swapped);
                    for (int offset = 0; offset < count; offset++) bits[new PlcAddress(start.Device, start.Number + offset)] = values[offset];
                }

                await _wordGate.WaitAsync(stop).ConfigureAwait(false);
                try
                {
                    var fieldWords = new Dictionary<PlcAddress, ushort>();
                    foreach ((PlcAddress start, int count) in _wordBlocks)
                    {
                        ushort[] values = await ReadWordsAsync(session, start, count, stop).ConfigureAwait(false);
                        for (int i = 0; i < count; i++) fieldWords[new PlcAddress(start.Device, start.Number + i)] = values[i];
                    }
                    var fieldValues = new Dictionary<string, string>();
                    foreach (var item in _fields)
                    {
                        PlcItemDefinition field = item.Value;
                        try
                        {
                            fieldValues[item.Key] = field.Decode(Enumerable.Range(field.Start, field.WordCount)
                                .Select(i => fieldWords[new PlcAddress(field.DeviceCode, i)]).ToArray());
                        }
                        catch (FormatException) { /* invalid raw value is not positive evidence */ }
                    }
                    if (lastFields is not null)
                        foreach (var field in fieldValues)
                        {
                            // Initial/recovered baseline is not evidence of a new remote write.
                            // A locally written value must not satisfy a later receive step.
                            bool ownWrite = _localWrites.TryGetValue(field.Key, out var written) && written == field.Value;
                            if (ownWrite) _localWrites.TryRemove(field.Key, out _);
                            if (!ownWrite && lastFields.TryGetValue(field.Key, out var was) && was != field.Value)
                                FieldObserved?.Invoke(field.Key, field.Value);
                        }
                    lastFields = fieldValues;
                }
                finally { _wordGate.Release(); }
                Dictionary<string, bool> levels = _signals.ToDictionary(item => item.Name, item => bits[item.Address]);
                if (last is null)
                {
                    _session = session;
                    Report(ConnectionState.Connected);
                }

                if (last is null || levels.Any(level => last[level.Key] != level.Value)) SignalsChanged?.Invoke(levels);
                last = levels;
                await turn.NextAsync(stop).ConfigureAwait(false);
            }
        }

        protected override void Left(TcpSession session) { _session = null; _localWrites.Clear(); }

        private async Task<byte[]> AskAsync(TcpSession session, byte[] request, CancellationToken stop)
        {
            byte[] answer = await session.ExchangeAsync(request, stop).ConfigureAwait(false);
            _swapped = PlcFrame.IsSwapped(answer);
            if (_swapped) NoteOnce("PLC가 MC 3E 응답의 머리를 00 D0으로 보냅니다. 표준은 D0 00입니다. 실제 PLC가 아니라 시뮬레이터일 수 있습니다.");
            return answer;
        }

        private static ushort CodeOf(ReadOnlySpan<byte> answer) => Mc3EBinary.EndCode(answer);

        private static string? ReasonToRefuse(byte[] answer, PlcAddress start, int count)
        {
            string range = count == 1 ? start.ToString() : $"{start}~{new PlcAddress(start.Device, start.Number + count - 1)}";
            if (CodeOf(answer) is not 0 and ushort code) return $"PLC가 {range} 읽기를 거절했습니다(오류 {code:X4}). PLC에 이 주소가 있는지 확인하세요.";
            return answer.Length < 11 + ((count + 1) / 2) ? $"PLC가 {range}의 값을 모두 보내지 않았습니다. PLC의 통신 설정이 바이너리 코드인지 확인하세요." : null;
        }

        /// <summary>가까이 있는 주소를 묶어 읽는 횟수를 줄인다.</summary>
        internal static IEnumerable<(PlcAddress Start, int Count)> WordBlocksOf(IEnumerable<PlcItemDefinition> fields)
        {
            PlcAddress? first = null;
            int end = 0;
            foreach (var field in fields.OrderBy(x => x.DeviceCode).ThenBy(x => x.Start))
            {
                int fieldEnd = field.Start + field.WordCount;
                if (first is PlcAddress start && (start.Device != field.DeviceCode || field.Start - end > MaximumGap ||
                    Math.Max(end, fieldEnd) - start.Number > PlcFrame.MaximumWords))
                {
                    yield return (start, end - start.Number);
                    first = null;
                }
                if (first is null) { first = new PlcAddress(field.DeviceCode, field.Start); end = fieldEnd; }
                else end = Math.Max(end, fieldEnd);
            }
            if (first is PlcAddress final) yield return (final, end - final.Number);
        }
        internal static IEnumerable<(PlcAddress Start, int Count)> BlocksOf(IEnumerable<PlcAddress> addresses)
        {
            PlcAddress? start = null, end = null;
            foreach (PlcAddress address in addresses.Distinct().OrderBy(item => item.Device).ThenBy(item => item.Number))
            {
                if (start is PlcAddress first && end is PlcAddress last &&
                    (address.Device != first.Device || address.Number - last.Number > MaximumGap || address.Number - first.Number >= MaximumBlock))
                {
                    yield return (first, last.Number - first.Number + 1);
                    start = null;
                }

                start ??= address;
                end = address;
            }

            if (start is PlcAddress left && end is PlcAddress right) yield return (left, right.Number - left.Number + 1);
        }
    }
}
