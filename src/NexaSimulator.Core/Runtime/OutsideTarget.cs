using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NexaOps.Common;
using NexaSimulator.Configuration;
using NexaSimulator.Secs;

namespace NexaSimulator.Runtime
{
    /// <summary>
    /// 창 없이 띄울 때 이 PC 밖의 상대를 사람이 확인하게 한다. 실제 설비면 보낸 명령으로 움직일 수 있다.
    /// 확인은 콘솔에 직접 입력한 것만 친다(<see cref="HeadlessOptions.ReadLine"/>). MCP와 원격 제어로는 확인할 수 없다.
    /// </summary>
    internal static class OutsideTarget
    {
        public const string HowToConfirm = "하려면 사람이 콘솔 창에서 띄워 묻는 것을 입력한다(파이프, MCP, 원격 제어로는 확인하지 못한다).";

        public static string AddressOf(SecsLinkSettings link) => (link.Address ?? string.Empty).Trim() + ":" + link.Port.ToString(CultureInfo.InvariantCulture);

        /// <summary>확인해야 하는 연결을 하나씩 묻고, 확인한 것을 돌려준다.</summary>
        public static async Task<HashSet<SecsLinkSettings>> ConfirmAsync(SimulatorSettings settings, HeadlessOptions options, ConsoleLines console, CancellationToken stop)
        {
            var confirmed = new HashSet<SecsLinkSettings>();
            foreach (var link in settings.Secs.Where(s => s.Enabled && !SecsPeer.StaysOnThisPc(s.ToSession())))
            {
                // 기다리기만 하는 연결은 저절로나 밖에서 시켜 보낼 일이 있을 때만 묻는다. 자동 응답은 상대가 물은 것에 하는 답이다.
                if (link.Listens && string.IsNullOrWhiteSpace(link.ScenarioFolder) && options.RunName is null && options.ExpectPath is null && settings.Remote?.Enabled != true) continue;
                var key = link.Name.Trim() + "|" + AddressOf(link);
                if (!options.OutsideAnswers.TryGetValue(key, out var yes))
                {
                    yes = await AskAsync(link, options.ReadLine, console, stop).ConfigureAwait(false);
                    if (stop.IsCancellationRequested) return confirmed;
                    options.OutsideAnswers[key] = yes;
                }

                if (yes) confirmed.Add(link);
            }

            return confirmed;
        }

        private static async Task<bool> AskAsync(SecsLinkSettings link, Func<string?>? readLine, ConsoleLines console, CancellationToken stop)
        {
            var name = link.Name.Trim();
            // 기다리는 쪽은 누가 붙을지 미리 알 수 없어 연결 이름으로 확인한다.
            var wanted = link.Listens ? name : AddressOf(link);
            console.Write(name, "주의", link.Listens
                ? AddressOf(link) + "에서 받으므로 이 PC 밖의 상대가 붙을 수 있다. 실제 설비면 시나리오나 원격 제어가 보낸 메시지로 움직일 수 있다."
                : "이 PC 밖(" + wanted + ")에 접속한다. 실제 설비면 보낸 메시지로 움직일 수 있다.");
            if (readLine is null)
            {
                console.Write(name, null, (link.Listens ? "이 PC 밖의 상대에게는 자동 응답만 한다. " : "접속하지 않는다. ") + HowToConfirm);
                return false;
            }

            console.Write(name, null, (link.Listens ? "밖의 상대에게도 보내려면 연결 이름(" : "접속하려면 주소(") + wanted + ")을 그대로 입력한다(아니면 Enter만).");
            var reading = Task.Run(readLine);
            await Task.WhenAny(reading, Task.Delay(Timeout.Infinite, stop)).ConfigureAwait(false);
            if (stop.IsCancellationRequested) return false;
            if (string.Equals((await reading.ConfigureAwait(false))?.Trim(), wanted, StringComparison.OrdinalIgnoreCase)) return true;
            console.Write(name, null, link.Listens ? "확인하지 않았다. 이 PC 밖의 상대에게는 자동 응답만 한다." : "입력한 주소가 달라 접속하지 않는다.");
            return false;
        }
    }
}
