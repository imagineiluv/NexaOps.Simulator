using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench
{
    /// <summary>시험에서만 쓰는, .NET Framework 4.8에 없는 메서드. TestBench 시험 프로젝트가 함께 컴파일한다.</summary>
    internal static class TestBcl
    {
        public static DirectoryInfo TempFolder(string prefix) => Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), prefix + Guid.NewGuid().ToString("N").Substring(0, 12)));

        public static Task WriteAsync(this Stream stream, byte[] bytes, CancellationToken stop = default) => stream.WriteAsync(bytes, 0, bytes.Length, stop);

        public static Task<int> ReadAsync(this Stream stream, byte[] bytes, CancellationToken stop = default) => stream.ReadAsync(bytes, 0, bytes.Length, stop);

        /// <summary>다 찰 때까지 읽는다. .NET Framework의 소켓 읽기는 취소되지 않으므로, 취소하면 기다리기만 그만둔다.</summary>
        public static async Task ReadExactlyAsync(this Stream stream, byte[] bytes, CancellationToken stop = default)
        {
            for (int at = 0; at < bytes.Length;)
            {
                int read = await stream.ReadAsync(bytes, at, bytes.Length - at, stop).WaitAsync(stop);
                if (read == 0) throw new EndOfStreamException();
                at += read;
            }
        }
    }

    /// <summary>using으로 닫을 수 있는 TcpListener.</summary>
    internal sealed class TestListener : TcpListener, IDisposable
    {
        public TestListener(IPAddress address, int port)
            : base(address, port)
        {
        }

        /// <summary>붙기를 기다린다. 취소하면 듣기를 그만둔다.</summary>
        public async Task<TcpClient> AcceptTcpClientAsync(CancellationToken stop)
        {
            using (stop.Register(Stop))
            {
                try
                {
                    return await AcceptTcpClientAsync();
                }
                catch (Exception) when (stop.IsCancellationRequested)
                {
                    throw new OperationCanceledException(stop);
                }
            }
        }

        public void Dispose() => Stop();
    }
}
