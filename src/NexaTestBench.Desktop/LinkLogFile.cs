using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.Desktop
{
    /// <summary>연결 기록을 날마다 CSV 파일 하나에 이어 적는다. 프로그램을 닫은 뒤에도 무슨 일이 있었는지 볼 수 있게 한다.</summary>
    /// <remarks>파일에 적지 못하면 모아 두었다가 다시 적는다. Excel로 열어 둔 동안에는 적을 수 없기 때문이다.</remarks>
    internal sealed class LinkLogFile
    {
        private readonly string _folder;

        public LinkLogFile(string folder)
        {
            _folder = folder;
        }

        public const int KeptDays = 30;
        private const int MaximumWaiting = 20_000;
        private const string Prefix = "연결기록-", DateForm = "yyyyMMdd";

        private static readonly string[] Headers = new[] { "시각", "프로그램", "연결", "내용" };
        private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

        private readonly object _gate = new();
        private readonly List<(LinkLogEntry Entry, string Program)> _waiting = new();
        private bool _told;

        /// <summary>하루에 적을 수 있는 크기. 메시지가 쏟아져도 디스크를 채우지 않게 한다.</summary>
        internal long MaximumBytes { get; init; } = 100L * 1024 * 1024;

        public string Folder => _folder;

        public void Add(LinkLogEntry entry, string program)
        {
            lock (_gate)
            {
                _waiting.Add((entry, program));
                if (_waiting.Count > MaximumWaiting) _waiting.RemoveAt(0);
            }
        }

        /// <summary>모아 둔 줄을 적는다. 적지 못했으면 까닭을 처음 한 번만 돌려준다.</summary>
        public string? Flush()
        {
            lock (_gate)
            {
                try
                {
                    while (_waiting.Count > 0)
                    {
                        DateTime day = _waiting[0].Entry.At.Date;
                        (LinkLogEntry, string)[] same = _waiting.TakeWhile(line => line.Entry.At.Date == day).Select(item => ((LinkLogEntry, string))item).ToArray();
                        bool full = !Append(Path.Combine(_folder, $"{Prefix}{day.ToString(DateForm, CultureInfo.InvariantCulture)}.csv"), same);
                        _waiting.RemoveRange(0, same.Length);
                        if (full) return Once($"오늘 연결 기록이 {MaximumBytes / 1024 / 1024}MB를 넘어 파일에 더 적지 않습니다.");
                    }

                    _told = false;
                    return null;
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    return Once($"연결 기록을 파일에 적지 못했습니다. {FileTrouble.Of(error, "다시 확인")}");
                }
            }
        }

        /// <summary>오래된 파일을 지운다. 이 프로그램이 만든 이름의 파일만 본다.</summary>
        public void DropOld(DateTime today)
        {
            try
            {
                if (!Directory.Exists(_folder)) return;
                foreach (string path in Directory.GetFiles(_folder, $"{Prefix}*.csv"))
                    if (DateTime.TryParseExact(Path.GetFileNameWithoutExtension(path)[Prefix.Length..], DateForm, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime day) &&
                        day < today.Date.AddDays(-KeptDays)) File.Delete(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // 다음에 켤 때 다시 지운다.
            }
        }

        private string? Once(string problem)
        {
            if (_told) return null;
            _told = true;
            return problem;
        }

        /// <returns>하루의 크기를 넘어 적지 않았으면 false.</returns>
        private bool Append(string path, (LinkLogEntry Entry, string Program)[] lines)
        {
            Directory.CreateDirectory(_folder);
            var file = new FileInfo(path);
            bool started = file.Exists && file.Length > 0;
            if (started && file.Length >= MaximumBytes) return false;
            string csv = CsvText.Build(Headers,
                lines.Select(line => new[] { line.Entry.At.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture), line.Program, line.Entry.Who, line.Entry.Text }).Cast<IEnumerable<string?>>().ToArray());
            // 이어 적을 때는 머리 줄을 뺀다. 줄바꿈으로 끝나지 않으면 다음 줄이 붙는다.
            string text = started ? csv[(csv.IndexOf('\n') + 1)..] : "\uFEFF" + csv;
            if (!text.EndsWith('\n')) text += "\n";
            File.AppendAllText(path, text, Utf8);
            return true;
        }
    }
}
