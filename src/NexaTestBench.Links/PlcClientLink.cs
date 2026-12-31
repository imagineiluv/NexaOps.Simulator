using System;
using System.Buffers.Binary;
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
    internal sealed class PlcClientLink : SocketLink, ISignalLink
    {
        /// <summary>이만큼 떨어진 신호까지는 한 번에 읽는다.</summary>
        private const int MaximumGap = 16, MaximumBlock = 256;

        private readonly (string Name, PlcAddress Address)[] _signals;
        private readonly (PlcAddress Start, int Count)[] _blocks;
        private readonly TimeSpan _interval;
        private volatile TcpSession? _session;
        private volatile bool _swapped;

        public PlcClientLink(LinkSetup setup) : base(setup)
        {
            _signals = setup.Profile.Signals.Select(signal => (signal.Key, PlcAddress.Parse(signal.Value))).Select(item => ((string Name, PlcAddress Address))item).ToArray();
            _blocks = BlocksOf(_signals.Select(signal => signal.Address)).ToArray();
            _interval = Seconds(LinkOptionNames.Poll, 0.1);
        }

        public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;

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

        internal async Task<ushort[]> ReadWordsAsync(PlcAddress address, int count, CancellationToken token)
        {
            address.ValidateWordSpan(count);
            token.ThrowIfCancellationRequested();
            TcpSession session = _session ?? throw new InvalidOperationException("PLC is disconnected.");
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
            byte[] data = new byte[words.Length * 2];
            for (int i = 0; i < words.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2, 2), words[i]);
            byte[] answer = await AskAsync(session, PlcFrame.Request(PlcFrame.Write, PlcFrame.Words, address, words.Length, data, AnswerLimit), token).ConfigureAwait(false);
            if (CodeOf(answer) != 0 || answer.Length != 11)
                throw new InvalidOperationException($"PLC word write was not confirmed ({address}, end code {CodeOf(answer):X4}).");
        }
        protected override async Task ServeAsync(TcpSession session, CancellationToken stop)
        {
            Dictionary<string, bool>? last = null;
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

        protected override void Left(TcpSession session) => _session = null;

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
