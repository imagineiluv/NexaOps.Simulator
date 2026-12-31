using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.ConsoleHost
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            using var stop = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) =>
            {
                // 처음에는 시험을 중지하고 결과를 남긴다. 한 번 더 누르면 바로 끝난다.
                if (stop.IsCancellationRequested) return;
                e.Cancel = true;
                stop.Cancel();
            };
            try
            {
                if (args.Length > 0 && args[0] == "mcp") return McpHost.Start(args.Skip(1).ToArray(), stop.Token);
                string data = TesterFolder.Current;
                return new CliRun(Console.Out, Console.Error, Path.Combine(data, "links.json"), stop.Token).Start(args);
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"테스터에 오류가 나서 끝까지 시험하지 못했습니다.\n{error}");
                return CliRun.Failed;
            }
        }
    }
}
