using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Links;

namespace NexaTestBench.Runs
{
    /// <summary>신호를 바꾸고, 다시 읽어 바뀐 것을 확인한다.</summary>
    public static class SignalWriter
    {
        /// <summary>PLC가 쓰기를 받고도 값을 늦게 바꾸는 시간을 봐준다.</summary>
        private static readonly TimeSpan Patience = TimeSpan.FromSeconds(1), Again = TimeSpan.FromMilliseconds(100);

        /// <summary>다시 읽은 값이 쓴 값과 같으면 true. 연결이 끊기거나 PLC가 거절하면 예외를 던진다.</summary>
        public static async Task<bool> WriteAsync(LinkDesk desk, LinkItem plc, string signal, bool on)
        {
            await desk.SetAsync(plc, signal, on);
            long start = desk.Time.GetTimestamp();
            while (await desk.ReadAsync(plc, signal) != on)
            {
                if (desk.Time.GetElapsedTime(start) >= Patience) return false;
                await Task.Delay(Again, desk.Time);
            }

            return true;
        }

        /// <summary>시험이 끝난 뒤 켜져 있는 신호를 모두 끄고 다시 읽는다. 끄지 못한 신호를 돌려준다.</summary>
        public static async Task<IReadOnlyList<string>> TurnOffAsync(LinkDesk desk, LinkItem plc)
        {
            IReadOnlyList<string> signals = plc.LeftOn;
            string list = string.Join(", ", signals);
            desk.Note(plc, $"테스터가 켠 신호를 끕니다. {list}");
            var left = new List<string>();
            foreach (string signal in signals)
            {
                try
                {
                    if (!await WriteAsync(desk, plc, signal, on: false)) left.Add(signal);
                }
                catch (Exception error) when (error is not OutOfMemoryException)
                {
                    // 하나를 끄지 못해도 나머지는 끈다.
                    desk.Note(plc, $"{signal} 신호를 끄지 못했습니다. {error.Message}");
                    left.Add(signal);
                }
            }

            desk.KeepLeftOn(plc, left);
            desk.Note(plc, left.Count == 0 ? $"다시 읽어 OFF를 확인했습니다. {list}" : $"OFF를 확인하지 못했습니다. {string.Join(", ", left)}");
            return left;
        }
    }
}
