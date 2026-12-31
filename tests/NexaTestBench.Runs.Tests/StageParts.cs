using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;
using NexaTestBench.Links;
using ConnectionState = NexaTestBench.Links.ConnectionState;

namespace NexaTestBench.Runs.Tests
{
    /// <summary>부를 때만 가는 시계.</summary>
    internal sealed class StageClock : TimeProvider
    {
        private readonly List<StageTimer> _timers = new();

        public long Now { get; private set; } = TimeSpan.TicksPerDay;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => Now;
        public override DateTimeOffset GetUtcNow() => new(new DateTime(2026, 12, 17, 0, 0, 0, DateTimeKind.Utc).AddTicks(Now));

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new StageTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            _timers.Add(timer);
            return timer;
        }

        /// <summary><paramref name="end"/>까지 가장 먼저 울릴 시계로 간다. 없으면 끝으로 가고 false.</summary>
        public bool Next(long end)
        {
            StageTimer? next = _timers.Where(timer => timer.Due <= end).MinBy(timer => timer.Due);
            Now = Math.Max(Now, next?.Due ?? end);
            next?.Ring();
            return next is not null;
        }

        private sealed class StageTimer : ITimer
        {
            private readonly StageClock _clock;
            private readonly Action _ring;

            public StageTimer(StageClock clock, Action ring)
            {
                _clock = clock;
                _ring = ring;
            }

            public long? Due { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                Due = dueTime == Timeout.InfiniteTimeSpan ? null : _clock.Now + dueTime.Ticks;
                return true;
            }

            public void Ring()
            {
                Due = null;
                _ring();
            }

            public void Dispose() => _clock._timers.Remove(this);

            public ValueTask DisposeAsync()
            {
                Dispose();
                return default;
            }
        }
    }

    /// <summary>시험 대상의 몫을 손으로 하는 연결.</summary>
    internal sealed class StageLink : IMessageLink, ISignalLink
    {
        private readonly LinkSetup _setup;
        private Guid? _epoch;
        private readonly HashSet<Guid> _returnedOperations=new();

        public StageLink(LinkSetup setup)
        {
            _setup = setup;
            _levels = setup.Profile.Signals.Keys.ToDictionary(name => name, name => setup.Role == LinkRole.Listen && setup.Profile.SignalsOn.Contains(name));
        }

        private readonly Dictionary<string, bool> _levels;

        public event Action<LinkStatus>? StatusChanged;
        public event Action<string>? Noted;
        public event Action<LinkMessage>? Received;
        public event Action<IReadOnlyDictionary<string, bool>>? SignalsChanged;
        public event Action<IReadOnlyList<string>>? SignalsRead;

        public List<LinkMessage> Sent { get; } = new();
        public List<string> Written { get; } = new();
        public IReadOnlyDictionary<string, bool> Levels => _levels;
        public bool Started { get; private set; }
        public bool Closed { get; private set; }

        /// <summary>써도 바뀌지 않는 신호.</summary>
        public HashSet<string> Stuck { get; } = new();

        /// <summary>다시 읽으려 하면 나는 오류.</summary>
        public string? Unreadable { get; set; }

        /// <summary>답을 요청한 메시지를 보냈을 때 할 일. 정하지 않으면 답이 오지 않는다.</summary>
        public TaskCompletionSource<bool> Answered { get; private set; } = new();

        public string LastBody => ((FrameMessage)Sent[^1]).Frame.Body;

        public void Start()
        {
            Started = true;
            // 상대를 기다리는 것과, 접속해 보는 것은 시험이 정한다.
            _ = Noted;
        }

        public void Report(ConnectionState state, string? reason = null)
        {
            if(state==ConnectionState.Connected)_epoch??=Guid.NewGuid(); else _epoch=null;
            StatusChanged?.Invoke(new(state, reason));
            if (state == ConnectionState.Connected && _setup.Link.Signals) SignalsChanged?.Invoke(new Dictionary<string, bool>(_levels));
        }

        public void Turn(params (string Signal, bool On)[] signals)
        {
            foreach ((string signal, bool on) in signals) _levels[signal] = on;
            SignalsChanged?.Invoke(new Dictionary<string, bool>(_levels));
        }

        /// <summary>아직 읽어 가지 않은 변화. 다시 읽을 때에야 알 수 있다.</summary>
        public void TurnQuietly(params (string Signal, bool On)[] signals)
        {
            foreach ((string signal, bool on) in signals) _levels[signal] = on;
        }

        public void ReadAway(params string[] signals) => SignalsRead?.Invoke(signals);

        public void Frame(string direction, string name, string body, byte result = 0) => Received?.Invoke(new FrameMessage(new Frame(direction, result, "CTL", "0000", name, body)));

        public void Json(string text, string? topic = null) => Received?.Invoke(new JsonMessage(text, topic));

        public Guid? TestEpoch => _epoch;
        public void Inject(LinkMessage message)=>Received?.Invoke(message);

        public void Secs(SecsMessage message)
        {
            Guid? operation=null;
            if(!message.IsPrimary)
            {
                var request=Sent.OfType<HsmsMessage>().LastOrDefault(m=>m.NeedsAnswer&&m.OperationId is Guid id&&!_returnedOperations.Contains(id)&&m.Message.Stream==message.Stream&&(message.Function==0||m.Message.Function+1==message.Function));
                operation=request?.OperationId;
                if(operation is Guid returned)_returnedOperations.Add(returned);
            }
            Received?.Invoke(new HsmsMessage(message){SessionEpoch=_epoch,OperationId=operation});
        }

        public async Task SendAsync(LinkMessage message, CancellationToken cancellationToken)
        {
            Sent.Add(message);
            if (message is HsmsMessage { NeedsAnswer: true }) await Answered.Task.WaitAsync(cancellationToken);
        }

        public Task SetAsync(string signal, bool on, CancellationToken cancellationToken)
        {
            Written.Add($"{signal} {(on ? "ON" : "OFF")}");
            if (!Stuck.Contains(signal)) Turn((signal, on));
            return Task.CompletedTask;
        }

        public Task<bool> ReadAsync(string signal, CancellationToken cancellationToken) =>
            Unreadable is string why ? Task.FromException<bool>(new InvalidOperationException(why)) : Task.FromResult(_levels[signal]);

        public ValueTask DisposeAsync()
        {
            Closed = true;
            return default;
        }
    }
}
