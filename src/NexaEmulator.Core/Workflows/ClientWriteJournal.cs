using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaLogic.Plc.Simulator;

namespace NexaEmulator.Workflows
{
    /// <summary>
    /// 실행 하나가 시작된 뒤 클라이언트가 쓴 것들. <c>plc.wait</c>의 "새로 쓴 값만"(<see cref="Written"/>)이 여기서 차례대로 꺼낸다.
    /// 다른 노드가 도는 동안 잠깐 켜졌다 꺼진 비트도 놓치지 않고, 앞 회차에서 남은 같은 값으로 지나가지 않는다.
    /// 어디까지 봤는지는 항목마다 따로 센다(다른 항목의 쓰기가 로그와 다른 차례로 와도 잃지 않게).
    /// </summary>
    public sealed class ClientWriteJournal : IDisposable
    {
        /// <summary>지금 값부터 본다(기본).</summary>
        public const string Now = "now";

        /// <summary>실행을 시작한 뒤 클라이언트가 쓴 값만 본다.</summary>
        public const string Written = "written";

        public const string AlsoProblem = "새로 쓴 값만 기다릴 때(accept: written)는 함께 볼 조건 사용 불가. 뒤에 값 확인 노드 추가 필요.";

        /// <summary>이보다 많이 쌓이면 오래된 것부터 버린다(끝나지 않는 실행이 메모리를 채우지 않게).</summary>
        internal const int MaxKept = 20000;

        private readonly PlcDevice _device;
        private readonly object _gate = new object();
        private readonly LinkedList<Entry> _writes = new LinkedList<Entry>();
        private readonly Dictionary<PlcItem, long> _seen = new Dictionary<PlcItem, long>();
        private long _last;
        private bool _started;
        private bool _disposed;

        internal ClientWriteJournal(PlcDevice device) => _device = device ?? throw new ArgumentNullException(nameof(device));

        public static IReadOnlyList<string> Accepts { get; } = new[] { Now, Written };

        private event Action? Arrived;

        /// <summary>새로 쓴 값만인지. 모르는 글이면 <see cref="FormatException"/>.</summary>
        public static bool OnlyWritten(string? accept)
        {
            var text = accept?.Trim() ?? string.Empty;
            if (text.Length == 0 || string.Equals(text, Now, StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(text, Written, StringComparison.OrdinalIgnoreCase)) return true;
            throw new FormatException("인정할 값 '" + accept + "' 사용 불가. " + Now + "나 " + Written + " 필요.");
        }

        /// <summary>받기 시작한다. 여러 번 불러도 된다.</summary>
        public void Start()
        {
            lock (_gate)
            {
                if (_started || _disposed) return;
                _started = true;
            }

            _device.Written += OnWritten;
        }

        /// <summary>아직 보지 않은 쓰기 가운데 조건에 맞는 첫 값을 꺼낸다. 시간 안에 오지 않으면 null.</summary>
        public async Task<string?> WaitAsync(PlcBlock block, PlcItem item, Func<string, bool> matches, int timeoutMs, CancellationToken cancellationToken)
        {
            Start();
            var found = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Check()
            {
                try
                {
                    lock (_gate)
                    {
                        // 이미 끝난 기다림이 다음 노드의 쓰기를 꺼내 가지 않게 한다.
                        if (!found.Task.IsCompleted && Take(block, item, matches) is string value) found.TrySetResult(value);
                    }
                }
                catch (Exception ex)
                {
                    found.TrySetException(ex);
                }
            }

            Arrived += Check;
            try
            {
                Check();
                using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                await Task.WhenAny(found.Task, Task.Delay(timeoutMs, timer.Token)).ConfigureAwait(false);
                timer.Cancel();
                cancellationToken.ThrowIfCancellationRequested();
                lock (_gate) found.TrySetResult(null);
                return await found.Task.ConfigureAwait(false);
            }
            finally
            {
                Arrived -= Check;
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                _disposed = true;
                _writes.Clear();
            }

            _device.Written -= OnWritten;
        }

        private string? Take(PlcBlock block, PlcItem item, Func<string, bool> matches)
        {
            _seen.TryGetValue(item, out var seen);

            // 새 쓰기는 끝에 붙는다. 아직 보지 않은 첫 쓰기까지 끝에서 되짚어 가서, 쌓인 것이 많아도 빨리 찾는다.
            var node = _writes.Last;
            while (node?.Previous != null && node.Previous.Value.Number > seen) node = node.Previous;
            for (; node != null; node = node.Next)
            {
                var write = node.Value;
                if (write.Number <= seen) continue;
                _seen[item] = write.Number;
                if (write.Device != block.Device) continue;
                var value = WriteDecoder.Decode(new[] { block }, write.Device, write.Start, write.Words, write.Bits).FirstOrDefault(d => ReferenceEquals(d.Item, item));
                if (value is null) continue;

                // 항목의 일부만 쓴 것은 쓰기 하나로 값을 알 수 없어 지금 값을 본다.
                var text = value.Value ?? _device.ReadItem(block, item);
                if (matches(text)) return text;
            }

            return null;
        }

        private void OnWritten(object? sender, McDeviceWrittenEventArgs e)
        {
            if (e.Source != McWriteSource.Client) return;
            var isWord = e.Unit == McAccessUnit.Word;
            var words = isWord ? (e.Words ?? Enumerable.Empty<ushort>()).ToArray() : null;
            var bits = isWord ? null : (e.Bits ?? Enumerable.Empty<bool>()).ToArray();
            lock (_gate)
            {
                if (_disposed) return;
                _writes.AddLast(new Entry(++_last, e.Device, e.StartNumber, words, bits));
                if (_writes.Count > MaxKept) _writes.RemoveFirst();
            }

            Arrived?.Invoke();
        }

        private sealed class Entry
        {
            public Entry(long number, McDevice device, int start, ushort[]? words, bool[]? bits)
            {
                Number = number;
                Device = device;
                Start = start;
                Words = words;
                Bits = bits;
            }

            public long Number { get; }

            public McDevice Device { get; }

            public int Start { get; }

            public ushort[]? Words { get; }

            public bool[]? Bits { get; }
        }
    }
}
