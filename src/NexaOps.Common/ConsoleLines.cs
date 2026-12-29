using System;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace NexaOps.Common
{
    /// <summary>
    /// 콘솔에 쓰는 줄. 여러 스레드(통신·진행·기록)에서 오는 줄을 섞이지 않게 쓴다.
    /// 형식: <c>HH:mm:ss.fff [장치] 수준: 내용</c>. 장치·수준은 없으면 뺀다.
    /// </summary>
    public sealed class ConsoleLines
    {
        private static readonly Regex TimePrefix = new Regex(@"^\d\d:\d\d:\d\d\.\d\d\d ", RegexOptions.Multiline | RegexOptions.CultureInvariant);

        private readonly TextWriter _output;
        private readonly object _gate = new object();

        public ConsoleLines(TextWriter output) => _output = output;

        /// <summary>출력에서 줄 앞의 시각을 뺀다. 에이전트와 화면의 알림에는 시각이 자리만 차지한다.</summary>
        public static string WithoutTimes(string text) => TimePrefix.Replace(text.Replace("\r\n", "\n"), string.Empty).TrimEnd();

        public void Write(string? device, string? level, string text, DateTimeOffset? at = null)
        {
            var line = (at ?? DateTimeOffset.Now).ToLocalTime().ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture) +
                       (device is null ? string.Empty : " [" + device + "]") +
                       " " + (level is null ? string.Empty : level + ": ") + text.Replace('\r', ' ').Replace('\n', ' ');
            lock (_gate)
            {
                try
                {
                    _output.WriteLine(line);
                    _output.Flush();
                }
                catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException)
                {
                    // 출력이 닫혔어도(파이프가 끊기는 등) 장치는 계속 돌린다.
                }
            }
        }
    }
}
