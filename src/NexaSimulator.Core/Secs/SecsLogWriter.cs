using NexaOps.Common;
using System;
using System.Globalization;
using System.IO;
using System.Text;
using NexaSimulator.Configuration;

namespace NexaSimulator.Secs
{
    /// <summary>
    /// 주고받은 메시지를 날짜마다 파일(secs-yyyyMMdd.log, UTF-8)에 이어 적는다. 적는 글은 <see cref="LogEntry.ToText"/>라서
    /// <see cref="SecsLog.Open"/>이 그대로 읽는다. 쓰지 못하면 한 번만 알리고 그 뒤로는 조용히 넘어간다.
    /// </summary>
    public sealed class SecsLogWriter : IDisposable
    {
        public const string Prefix = "secs";

        private static readonly UTF8Encoding Utf8WithBom = new UTF8Encoding(true);

        private readonly object _gate = new object();
        private readonly System.Collections.Generic.HashSet<string> _recorded = new System.Collections.Generic.HashSet<string>();
        private readonly string _prefix;
        private StreamWriter? _writer;
        private DateTime _day;
        private bool _failed;
        private string? _failure;
        private bool _disposed;

        /// <param name="folder">기록 폴더. 없으면 만든다. 비우면 사용자 폴더의 logs(%LOCALAPPDATA%\NexaSimulator\logs).</param>
        /// <param name="keepDays">이 날수보다 오래된 secs- 파일을 지운다. 0이면 지우지 않는다.</param>
        /// <param name="name">연결 이름. 주면 파일 이름이 secs-이름-yyyyMMdd.log가 된다(창 없이 띄운 연결마다 따로 적는다).</param>
        public SecsLogWriter(string? folder = null, int keepDays = LogSettings.DefaultKeepDays, string? name = null)
        {
            _prefix = string.IsNullOrWhiteSpace(name) ? Prefix : Prefix + "-" + name!.Trim();
            KeepDays = Math.Max(0, keepDays);
            Folder = Path.GetFullPath(string.IsNullOrWhiteSpace(folder) ? LogSettings.DefaultFolder : folder!);
        }

        /// <summary>기록 폴더.</summary>
        public string Folder { get; }

        /// <summary>기록 파일을 두는 날수. 0이면 지우지 않는다.</summary>
        public int KeepDays { get; }
        /// <summary>Persistent diagnostic: after a write error, subsequent traffic is not logged.</summary>
        public string? Failure { get { lock (_gate) return _failure; } }

        /// <summary>쓰지 못했을 때 한 번 알린다(까닭).</summary>
        public event Action<string>? Failed;

        /// <summary>그 날짜의 파일 경로.</summary>
        public string PathFor(DateTime day) =>
            Path.Combine(Folder, _prefix + "-" + day.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + ".log");

        /// <summary>한 건을 적는다. 항목 이름을 같이 적으려면 <paramref name="names"/>에 정의의 본문을 준다.</summary>
        public void Write(LogEntry entry, SmdItem? names = null)
        {
            if (entry is null) throw new ArgumentNullException(nameof(entry));
            Append(entry.ToText(names), entry.ConnectionId);
        }

        public void WriteCompletion(LogEntry entry)
        {
            if (entry.Direction != LogDirection.Sent || !entry.SystemBytes.HasValue || !entry.SessionId.HasValue || entry.ConnectionId == null) return;
            Append("WRITE-COMPLETE CONN=" + entry.ConnectionId +
                " SID=" + entry.SessionId.Value.ToString(CultureInfo.InvariantCulture) +
                " SB=0x" + entry.SystemBytesText + " STREAM=" + entry.Stream.ToString(CultureInfo.InvariantCulture) +
                " FUNCTION=" + entry.Function.ToString(CultureInfo.InvariantCulture) + "\n", entry.ConnectionId);
        }

        public void EndConnection(string id) =>
            Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture) + " DISCONNECTED CONN=" + id + "\n", id, ending: true);

        private void Append(string text, string? id, bool ending = false)
        {
            string? problem = null;
            lock (_gate)
            {
                if (_disposed || _failed) return;
                if (ending && (id is null || !_recorded.Remove(id))) return;
                try
                {
                    var today = DateTime.Today;
                    if (_writer is null || today != _day)
                    {
                        _writer?.Dispose();
                        Directory.CreateDirectory(Folder);
                        _writer = new StreamWriter(
                            new FileStream(PathFor(today), FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete), Utf8WithBom);
                        _day = today;
                        DeleteOld(today);
                    }

                    _writer.Write(text);
                    _writer.Flush();
                    if (!ending && id is not null) _recorded.Add(id);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is NotSupportedException)
                {
                    _failed = true;
                    problem = _failure = Folder + "에 SECS 기록을 쓰지 못함: " + ErrorText.Of(ex);
                }
            }

            if (problem is not null) Failed?.Invoke(problem);
        }

        /// <summary>오래된 날짜의 secs- 파일을 지운다. 다른 파일은 건드리지 않는다. 지우지 못하면 그대로 둔다.</summary>
        private void DeleteOld(DateTime today)
        {
            if (KeepDays == 0) return;
            var oldest = today.AddDays(-KeepDays);
            try
            {
                foreach (var path in Directory.EnumerateFiles(Folder, _prefix + "-????????.log"))
                {
                    var stamp = Path.GetFileNameWithoutExtension(path).Substring(_prefix.Length + 1);
                    if (!DateTime.TryParseExact(stamp, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) || day >= oldest) continue;
                    try
                    {
                        File.Delete(path);
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                    {
                        // 다른 프로그램이 열어 둔 파일은 다음 날 다시 본다.
                    }
                }
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // 폴더를 훑지 못하면 지우기를 건너뛴다. 쓰기는 계속한다.
            }
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                try
                {
                    _writer?.Dispose();
                }
                catch (IOException)
                {
                    // 닫는 중의 쓰기 실패는 알릴 곳이 없다.
                }

                _writer = null;
            }
        }
    }
}
