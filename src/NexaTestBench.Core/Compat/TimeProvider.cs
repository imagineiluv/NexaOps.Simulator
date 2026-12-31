using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench
{
    /// <summary>시계. 시험에서는 기다리지 않고 시간을 옮길 수 있는 시계로 바꾼다. .NET Framework 4.8에는 없는 형식이다.</summary>
    public abstract class TimeProvider
    {
        public static TimeProvider System { get; } = new SystemTime();

        public virtual long TimestampFrequency => Stopwatch.Frequency;

        public virtual long GetTimestamp() => Stopwatch.GetTimestamp();

        public virtual DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow;

        public DateTimeOffset GetLocalNow() => GetUtcNow().ToLocalTime();

        public TimeSpan GetElapsedTime(long from, long to) => TimeSpan.FromTicks((long)((to - from) * ((double)TimeSpan.TicksPerSecond / TimestampFrequency)));

        public TimeSpan GetElapsedTime(long from) => GetElapsedTime(from, GetTimestamp());

        public virtual ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new SystemTimer(new Timer(callback, state, dueTime, period));

        /// <summary>이 시계로 잰 만큼 기다린다. 시계가 울린 그 자리에서 끝나므로, 시간을 옮기는 시험의 차례가 흐트러지지 않는다.</summary>
        public Task Delay(TimeSpan time, CancellationToken stop = default)
        {
            if (this == System) return Task.Delay(time, stop);
            var rung = new TaskCompletionSource<bool>();
            // Task.Delay처럼 1밀리초보다 짧은 부분은 버린다.
            ITimer timer = CreateTimer(_ => rung.TrySetResult(true), null, TimeSpan.FromMilliseconds(Math.Floor(time.TotalMilliseconds)), Timeout.InfiniteTimeSpan);
            CancellationTokenRegistration cancel = stop.Register(() => rung.TrySetCanceled(stop));
            rung.Task.ContinueWith(_ =>
            {
                timer.Dispose();
                cancel.Dispose();
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            return rung.Task;
        }

        private sealed class SystemTime : TimeProvider
        {
        }

        private sealed class SystemTimer : ITimer
        {
            private readonly Timer _timer;

            public SystemTimer(Timer timer) => _timer = timer;

            public bool Change(TimeSpan dueTime, TimeSpan period) => _timer.Change(dueTime, period);

            public void Dispose() => _timer.Dispose();
        }
    }

    public interface ITimer : IDisposable
    {
        bool Change(TimeSpan dueTime, TimeSpan period);
    }

    /// <summary>같은 간격으로 되풀이한다. 일이 간격보다 오래 걸리면 놓친 차례를 몰아서 하지 않는다.</summary>
    public sealed class PeriodicWait
    {
        private readonly Stopwatch _watch = Stopwatch.StartNew();
        private readonly TimeSpan _interval;
        private TimeSpan _next;

        public PeriodicWait(TimeSpan interval) => _next = _interval = interval;

        public async Task NextAsync(CancellationToken stop)
        {
            TimeSpan left = _next - _watch.Elapsed;
            if (left > TimeSpan.Zero) await Task.Delay(left, stop).ConfigureAwait(false);
            else _next = _watch.Elapsed;
            stop.ThrowIfCancellationRequested();
            _next += _interval;
        }
    }
}
