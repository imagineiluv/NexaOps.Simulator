using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Desktop
{
    /// <summary>테스터를 하나만 띄운다. 둘을 띄우면 나중에 저장한 쪽이 다른 쪽이 바꾼 연결 주소를 지운다.</summary>
    internal sealed class SingleInstance : IDisposable
    {
        private readonly Mutex _mutex;
        private readonly EventWaitHandle _asked;
        private RegisteredWaitHandle? _wait;

        public SingleInstance(string name)
        {
            // 가진 프로그램이 죽으면 Windows가 지우므로, 오류로 꺼진 뒤에도 다시 켤 수 있다.
            _mutex = new Mutex(initiallyOwned: false, $@"Local\{name}", out bool first);
            _asked = new EventWaitHandle(initialState: false, EventResetMode.AutoReset, $@"Local\{name}.Show");
            IsFirst = first;
        }

        public bool IsFirst { get; }

        /// <summary>나중에 켠 테스터가 부르면 알린다. 다른 스레드에서 부른다.</summary>
        public void Listen(Action asked) => _wait = ThreadPool.RegisterWaitForSingleObject(_asked, (_, _) => asked(), null, Timeout.Infinite, executeOnlyOnce: false);

        /// <summary>먼저 켠 테스터에게 앞으로 나오라고 한다.</summary>
        public void CallFirst()
        {
            // 사람이 방금 켠 이 프로그램만 다른 창을 앞으로 보낼 수 있다.
            AllowSetForegroundWindow(AnyProcess);
            _asked.Set();
        }

        public void Dispose()
        {
            _wait?.Unregister(null);
            _asked.Dispose();
            _mutex.Dispose();
        }

        private const int AnyProcess = -1;

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool AllowSetForegroundWindow(int processId);
    }
}
