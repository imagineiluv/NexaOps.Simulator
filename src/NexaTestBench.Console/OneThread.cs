using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>창이 없는 프로그램에서 통신 스레드의 일을 한 스레드로 모아 차례로 한다.</summary>
    internal sealed class OneThread : SynchronizationContext
    {
        private readonly BlockingCollection<(SendOrPostCallback Work, object? State)> _queue = new();

        public T Run<T>(Func<Task<T>> work)
        {
            SynchronizationContext? before = Current;
            SetSynchronizationContext(this);
            try
            {
                Task<T> task = work();
                // 마지막 일이 다른 스레드에서 끝나도 기다리던 줄이 깨어나게 한다.
                task.ContinueWith(_ => Post(static _ => { }, null), TaskScheduler.Default);
                while (!task.IsCompleted)
                {
                    (SendOrPostCallback next, object? state) = _queue.Take();
                    next(state);
                }

                return task.GetAwaiter().GetResult();
            }
            finally
            {
                SetSynchronizationContext(before);
            }
        }

        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
    }
}
