using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using NexaEmulator.Testing;

namespace NexaEmulator.Logs
{
    /// <summary>로그를 남긴 쪽에서 본 방향.</summary>
    public enum PlcLogDirection
    {
        /// <summary>로그에 방향이 없다.</summary>
        Unknown,

        /// <summary>보냄(값을 썼다).</summary>
        Sent,

        /// <summary>받음(상대가 쓴 값을 읽었다).</summary>
        Received,
    }

    /// <summary>PLC 로그 한 건(태그 하나의 값). 어느 프로그램의 로그든 이 형식으로 바꿔서 쓴다.</summary>
    public sealed class PlcLogEntry
    {
        public PlcLogEntry(int line, string? time, PlcLogDirection direction, string device, string tag, string? item, string value, string? problem = null)
        {
            Line = line;
            Time = time;
            Direction = direction;
            Device = device ?? throw new ArgumentNullException(nameof(device));
            Tag = tag ?? throw new ArgumentNullException(nameof(tag));
            Item = item;
            Value = value ?? throw new ArgumentNullException(nameof(value));
            Problem = problem;
        }

        /// <summary>줄 번호(1부터).</summary>
        public int Line { get; }

        /// <summary>시각. 로그에 없으면 null.</summary>
        public string? Time { get; }

        public PlcLogDirection Direction { get; }

        /// <summary>로그에 적힌 드라이버(장치) 이름. 없으면 빈 글.</summary>
        public string Device { get; }

        /// <summary>로그에 적힌 태그 이름.</summary>
        public string Tag { get; }

        /// <summary>항목을 따로 적는 형식이면 그 항목.</summary>
        public string? Item { get; }

        /// <summary>값 글. 항목이 여럿인 블록은 쉼표로 이은 값이다.</summary>
        public string Value { get; }

        /// <summary>줄을 읽지 못한 까닭.</summary>
        public string? Problem { get; }

        /// <summary>에뮬레이터 통신 기록의 쓰기. 태그와 값은 MAP으로 푼다.</summary>
        internal CommLogWrite? Raw { get; set; }
    }

    /// <summary>
    /// 로그 형식. 값 하나가 적힌 줄을 읽는 규칙이며, JSON 파일로 추가한다.
    /// 칸 이름(<c>name</c>, <c>header</c>, <c>sent</c>, <c>received</c>)은 SECS 시뮬레이터의 로그 형식 파일과 같다.
    /// </summary>
    public sealed class PlcLogFormat
    {
        // 값은 뒤에 오는 Address 칸, 닫는 대괄호, 탭, 줄 끝 가운데 먼저 나오는 것 앞까지다.
        private const string AutoHeader =
            @"\bTag\s*:\s*(?<tag>[^\s=,\]]+)\s*=\s*(?<value>.*?)\s*(?:,\s*Address\s*:[^\]]*)?(?:\]\s*(?:\t|$)|\t|$)" +
            @"|\b(?:SEND|SENT|WRITE|RECV|RECEIVED?|READ)\b[^\w=]+(?<tag>[A-Za-z_][\w-]*(?:\.[\w-]+)?)\s*=\s*(?<value>.*?)\s*$";

        public PlcLogFormat(string name, string header, string? sent = null, string? received = null)
        {
            Name = name ?? throw new ArgumentNullException(nameof(name));
            Header = header ?? throw new ArgumentNullException(nameof(header));
            Sent = sent;
            Received = received;
        }

        /// <summary>흔한 형식을 설정 없이 읽는 기본 형식.</summary>
        public static PlcLogFormat Auto { get; } = new PlcLogFormat("자동", AutoHeader,
            @"→|송신|\b(?:SEND|SENT|SND|WRITE|OUT|TX)\b", @"←|수신|\b(?:RECV|RECEIVED?|RCV|READ|IN|RX)\b");

        /// <summary>
        /// 클라이언트의 로그: <c>(SEND-EQ) [Driver: …, Tag: … = …, Address: D…]</c>. RECV-EQ는 바뀐 값, READ-EQ는 읽은 값이다. 대괄호와 Address는 없을 수 있다.
        /// MAP에 없는 드라이버라 쓰지 못했다고 적은 줄(Driver와 Tag 사이에 글이 있다)은 읽지 않는다.
        /// </summary>
        public static PlcLogFormat Client { get; } = new PlcLogFormat("클라이언트 로그",
            @"\((?<dir>SEND|RECV|READ)-EQ\)\s*\[?\s*Driver\s*:\s*(?<device>[^,\]\t]*?)\s*,\s*Tag\s*:\s*(?<tag>[^=\t]+?)\s*=\s*(?<value>[^\t]*?)\s*(?:,\s*Address\s*:[^,\]\t]*)?(?:\]""?\s*(?:\t|$)|\t|$)",
            "^SEND", "^(?:RECV|READ)");

        /// <summary>클라이언트의 표준 로그(CSV): 날짜, 시각, 구분(Dw 쓰기, Dr 읽기), 분류, 모듈, 태그(주소), 값.</summary>
        public static PlcLogFormat ClientCsv { get; } = new PlcLogFormat("클라이언트 표준 로그(CSV)",
            @"^(?<time>\d{4}-\d{2}-\d{2},\d{2}:\d{2}:\d{2}(?:\.\d+)?),(?<dir>Dw|Dr),[^,]*,(?<device>[^,]*),(?<tag>[^,(]+?)\s*(?:\(D-?\d+\))?,(?:""(?<value>(?:[^""]|"""")*)""|(?<value>[^,]*))(?:,|$)",
            "^Dw", "^Dr");

        /// <summary>이 프로그램이 남긴 통신 기록(comm-날짜.log).</summary>
        public static PlcLogFormat Comm { get; } = new PlcLogFormat("에뮬레이터 통신 기록", string.Empty);

        /// <summary>형식 파일 없이 알아보는 형식. 자동은 이 가운데 맞는 것이 없을 때 쓴다. 정적 속성은 적은 차례로 만들어지므로 이 셋보다 뒤에 둔다.</summary>
        internal static IReadOnlyList<PlcLogFormat> BuiltIn { get; } = new[] { Client, ClientCsv, Comm };

        /// <summary>화면에 보일 이름.</summary>
        public string Name { get; }

        /// <summary>
        /// 값이 적힌 줄의 정규식. 이름 붙은 그룹 <c>tag</c>와 <c>value</c>는 꼭 있어야 하고,
        /// <c>item</c>, <c>time</c>, <c>dir</c>, <c>device</c>는 선택이다. 없는 것은 그 줄에서 흔한 표기를 찾는다.
        /// </summary>
        public string Header { get; }

        /// <summary>보냄을 뜻하는 글의 정규식.</summary>
        public string? Sent { get; }

        /// <summary>받음을 뜻하는 글의 정규식.</summary>
        public string? Received { get; }

        /// <summary>폴더의 *.json을 모두 읽는다. 읽지 못한 파일은 까닭을 <paramref name="problems"/>에 적는다.</summary>
        public static IReadOnlyList<PlcLogFormat> LoadFolder(string folder, ICollection<string> problems)
        {
            var formats = new List<PlcLogFormat>();
            if (!Directory.Exists(folder)) return formats;
            foreach (var path in Directory.EnumerateFiles(folder, "*.json").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    formats.Add(Parse(File.ReadAllText(path)));
                }
                catch (Exception ex) when (ex is FormatException || ex is IOException || ex is UnauthorizedAccessException)
                {
                    problems.Add(Path.GetFileName(path) + ": " + ex.Message);
                }
            }

            return formats;
        }

        /// <summary>기본 형식 뒤에 폴더들의 형식을 붙인다. 이름이 같으면 앞의 것을 쓴다.</summary>
        public static IReadOnlyList<PlcLogFormat> LoadAll(IEnumerable<string> folders, ICollection<string> problems)
        {
            var formats = new List<PlcLogFormat> { Auto }.Concat(BuiltIn).ToList();
            foreach (var format in folders.SelectMany(f => LoadFolder(f, problems)))
                if (!formats.Any(f => string.Equals(f.Name, format.Name, StringComparison.OrdinalIgnoreCase))) formats.Add(format);
            return formats;
        }

        /// <summary>형식 파일을 찾는 곳: 사용자 폴더(%LOCALAPPDATA%\NexaEmulator\log-formats), 프로그램 폴더의 samples\log-formats.</summary>
        public static IReadOnlyList<string> DefaultFolders() => new[]
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexaEmulator", "log-formats"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "samples", "log-formats"),
        };

        /// <summary>JSON 글에서 읽고 정규식을 확인한다.</summary>
        public static PlcLogFormat Parse(string json)
        {
            try
            {
                using var document = JsonDocument.Parse(json, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (document.RootElement.ValueKind != JsonValueKind.Object) throw new FormatException("{ … } 모양이 아님.");
                var format = new PlcLogFormat(
                    Text(document.RootElement, "name") ?? throw new FormatException("name 없음."),
                    Text(document.RootElement, "header") ?? throw new FormatException("header 없음."),
                    Text(document.RootElement, "sent"), Text(document.RootElement, "received"));
                var groups = Compile(format.Header).GetGroupNames();
                if (!groups.Contains("tag") || !groups.Contains("value")) throw new FormatException("header에 (?<tag>…)와 (?<value>…) 필요.");
                if (format.Sent != null) Compile(format.Sent);
                if (format.Received != null) Compile(format.Received);
                return format;
            }
            catch (Exception ex) when (ex is JsonException || ex is ArgumentException)
            {
                throw new FormatException(ex.Message, ex);
            }
        }

        // 사용자가 적은 정규식이 한 줄에서 끝없이 돌지 않게 시간을 제한한다.
        /// <param name="many">읽을 줄이 많은지. 컴파일에 시간이 들지만 긴 로그는 그만큼 빨리 읽는다.</param>
        internal static Regex Compile(string pattern, bool many = false) =>
            new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | (many ? RegexOptions.Compiled : RegexOptions.None), TimeSpan.FromSeconds(1));

        private static string? Text(JsonElement root, string name)
        {
            foreach (var property in root.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                if (property.Value.ValueKind == JsonValueKind.Null) return null;
                if (property.Value.ValueKind != JsonValueKind.String) throw new FormatException(name + "은 문자열 필요.");
                return property.Value.GetString();
            }

            return null;
        }
    }

    /// <summary>읽은 로그와, 읽는 데 쓴 형식.</summary>
    public sealed class PlcLogFile
    {
        public PlcLogFile(PlcLogFormat format, IReadOnlyList<PlcLogEntry> entries)
        {
            Format = format;
            Entries = entries;
        }

        public PlcLogFormat Format { get; }

        public IReadOnlyList<PlcLogEntry> Entries { get; }

        /// <summary>드라이버(장치) 이름들(처음 나온 차례). 이름을 적지 않는 로그면 비어 있다.</summary>
        public IReadOnlyList<string> Devices => Entries.Select(e => e.Device).Where(d => d.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>PLC 로그 글을 읽는다. 값이 적히지 않은 줄은 건너뛴다.</summary>
    public static class PlcLog
    {
        private static readonly Regex TimePattern =
            new Regex(@"(?:\d{4}[-/.]\d{2}[-/.]\d{2}[ T])?\d{2}:\d{2}:\d{2}(?:[.,:]\d{1,7})?", RegexOptions.CultureInvariant);

        private static readonly Regex TimeParts =
            new Regex(@"^(?:(?<date>\d{4}[-/.]\d{2}[-/.]\d{2})[ T,])?(?<h>\d{2}):(?<m>\d{2}):(?<s>\d{2})(?:[.,:](?<f>\d{1,7}))?$", RegexOptions.CultureInvariant);

        private static readonly Regex DevicePattern =
            new Regex(@"\bDriver\s*:\s*(?<device>[^,\]\t]+?)\s*(?:,|\]|\t|$)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

        /// <summary>파일의 글. UTF-8(BOM이 있으면 그 인코딩)로 읽고, UTF-8이 아니면 코드 페이지 949로 읽는다.</summary>
        public static string ReadText(string path)
        {
            // 다른 프로그램이 쓰고 있는 로그도 연다.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            var bytes = memory.ToArray();
            try
            {
                using var reader = new StreamReader(new MemoryStream(bytes), new UTF8Encoding(false, true));
                return reader.ReadToEnd();
            }
            catch (DecoderFallbackException)
            {
                return Encoding.GetEncoding(949).GetString(bytes);
            }
        }

        /// <summary>
        /// 형식마다 읽어 보고 가장 많이 알아낸 것을 고른다. 같으면 파일로 더한 형식이 내장 형식보다 먼저다.
        /// 자동은 이름 있는 형식이 자동의 절반도 알아내지 못했을 때만 쓴다. 자동은 쓰지 못했다고 적은 줄까지 읽어 수가 더 많을 수 있다.
        /// </summary>
        /// <param name="cancellationToken">긴 로그를 그만 읽을 때.</param>
        public static PlcLogFile Detect(string text, IEnumerable<PlcLogFormat>? formats = null, CancellationToken cancellationToken = default)
        {
            PlcLogFile? best = null;
            var most = -1;
            var added = (formats ?? Enumerable.Empty<PlcLogFormat>()).Where(f => f != PlcLogFormat.Auto && !PlcLogFormat.BuiltIn.Contains(f));
            foreach (var format in added.Concat(PlcLogFormat.BuiltIn).Concat(new[] { PlcLogFormat.Auto }))
            {
                IReadOnlyList<PlcLogEntry> entries;
                try
                {
                    entries = Read(text, format, cancellationToken);
                }
                catch (RegexMatchTimeoutException)
                {
                    continue;
                }

                var score = entries.Sum(e => e.Problem != null ? 0 : 1 + (e.Time != null ? 1 : 0) + (e.Direction != PlcLogDirection.Unknown ? 1 : 0));
                if (format == PlcLogFormat.Auto && most > 0 ? score <= most * 2 : score <= most) continue;
                best = new PlcLogFile(format, entries);
                most = score;
            }

            return best ?? new PlcLogFile(PlcLogFormat.Auto, Array.Empty<PlcLogEntry>());
        }

        public static IReadOnlyList<PlcLogEntry> Read(string text, PlcLogFormat? format = null, CancellationToken cancellationToken = default)
        {
            if (text is null) throw new ArgumentNullException(nameof(text));
            format ??= PlcLogFormat.Auto;
            var entries = new List<PlcLogEntry>();
            using var reader = new StringReader(text);
            var isComm = format == PlcLogFormat.Comm;
            var many = text.Length > 1000000;
            var header = isComm ? null : PlcLogFormat.Compile(format.Header, many);
            var sent = PlcLogFormat.Compile(format.Sent ?? PlcLogFormat.Auto.Sent!, many);
            var received = PlcLogFormat.Compile(format.Received ?? PlcLogFormat.Auto.Received!, many);
            for (var number = 1; reader.ReadLine() is string line; number++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var entry = isComm ? ReadComm(number, line) : ReadLine(number, line, format, header!, sent, received);
                if (entry != null) entries.Add(entry);
            }

            return entries;
        }

        /// <summary>탭으로 나눈 칸을 묶은 큰따옴표를 벗긴다. 클라이언트는 따옴표가 든 칸을 묶고 안의 따옴표는 두 번 적는다.</summary>
        private static string Unquote(string line)
        {
            if (line.IndexOf('"') < 0) return line;
            var fields = line.Split('\t');
            for (var i = 0; i < fields.Length; i++)
            {
                var field = fields[i];
                if (field.Length >= 2 && field[0] == '"' && field[field.Length - 1] == '"') fields[i] = field.Substring(1, field.Length - 2).Replace("\"\"", "\"");
            }

            return string.Join("\t", fields);
        }

        private static PlcLogEntry? ReadLine(int number, string line, PlcLogFormat format, Regex header, Regex sent, Regex received)
        {
            if (format == PlcLogFormat.Client) line = Unquote(line);
            var match = header.Match(line);
            if (!match.Success || !match.Groups["tag"].Success || !match.Groups["value"].Success) return null;
            string? Group(string name) => match.Groups[name].Success ? match.Groups[name].Value.Trim() : null;

            // 방향은 태그 앞에서만 찾는다. 태그나 값에 든 IN, OUT 같은 글을 방향으로 읽지 않게.
            var before = line.Substring(0, match.Groups["tag"].Index);
            var dir = Group("dir") ?? before;
            var isSent = sent.IsMatch(dir);
            var isReceived = received.IsMatch(dir);
            var time = Group("time");
            if (time is null && TimePattern.Match(before) is { Success: true } found) time = found.Value;
            var device = Group("device");
            if (device is null && DevicePattern.Match(line) is { Success: true } driver) device = driver.Groups["device"].Value;
            var item = Group("item");
            var value = Group("value")!;
            if (format == PlcLogFormat.ClientCsv && line[match.Groups["value"].Index - 1] == '"') value = value.Replace("\"\"", "\""); // 묶은 칸 안의 따옴표
            return new PlcLogEntry(number, time, isSent == isReceived ? PlcLogDirection.Unknown : isSent ? PlcLogDirection.Sent : PlcLogDirection.Received,
                device ?? string.Empty, Group("tag")!, string.IsNullOrEmpty(item) ? null : item, value);
        }

        /// <summary>에뮬레이터의 통신 기록. "쓰기"는 클라이언트가, "내부 쓰기"는 에뮬레이터(설비)가 쓴 것이다.</summary>
        private static PlcLogEntry? ReadComm(int number, string line)
        {
            var fields = line.Split('\t');
            if (fields.Length < 7 || (fields[2] != "쓰기" && fields[2] != "내부 쓰기")) return null;
            var direction = fields[2] == "쓰기" ? PlcLogDirection.Sent : PlcLogDirection.Received;
            var tag = fields[5] == "-" ? fields[3] : fields[5];
            try
            {
                return new PlcLogEntry(number, fields[0], direction, fields[1], tag, null, fields[6].Trim()) { Raw = CommLogFile.ParseWrite(number, fields) };
            }
            catch (FormatException ex)
            {
                return new PlcLogEntry(number, fields[0], direction, fields[1], tag, null, fields[6].Trim(), ex.Message);
            }
        }

        /// <summary>두 시각의 사이. 읽지 못하면 null. 날짜가 없으면 자정을 넘긴 것으로 보고, 순서가 조금 뒤바뀐 줄은 0이다.</summary>
        public static TimeSpan? Between(string? from, string? to)
        {
            if (!TryTime(from, out var start, out var startDate) || !TryTime(to, out var end, out var endDate) || startDate != endDate) return null;
            var elapsed = end - start;
            if (!startDate && elapsed < TimeSpan.FromHours(-12)) elapsed += TimeSpan.FromDays(1);
            return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
        }

        /// <summary>시각이 <paramref name="from"/>~<paramref name="to"/> 안에 있는 줄만(경계 포함). 시각을 읽지 못한 줄은 뺀다. 경계를 읽지 못하면 <see cref="ArgumentException"/>.</summary>
        public static IReadOnlyList<PlcLogEntry> Select(IReadOnlyList<PlcLogEntry> entries, string? from, string? to)
        {
            if (from is null && to is null) return entries;
            var start = Bound(from, "--from");
            var end = Bound(to, "--to");
            return entries.Where(e => TryTime(e.Time, out var time, out var hasDate) && After(start, time, hasDate) >= 0 && After(end, time, hasDate) * -1 >= 0).ToList();

            static int After((TimeSpan Time, bool HasDate)? bound, TimeSpan time, bool hasDate)
            {
                if (bound is null) return 0;
                if (bound.Value.HasDate && !hasDate) throw new ArgumentException("로그에 날짜 없음. 시간은 HH:mm[:ss]로 입력 필요.");
                return (bound.Value.HasDate ? time : TimeSpan.FromTicks(time.Ticks % TimeSpan.TicksPerDay)).CompareTo(bound.Value.Time);
            }
        }

        private static (TimeSpan Time, bool HasDate)? Bound(string? text, string option)
        {
            if (text is null) return null;
            var s = text.Trim();
            if (TryTime(s, out var time, out var hasDate) || TryTime(s + ":00", out time, out hasDate)) return (time, hasDate);
            throw new ArgumentException(option + " '" + s + "'를 읽지 못함. HH:mm[:ss] 또는 yyyy-MM-dd HH:mm[:ss]로 입력 필요.");
        }

        private static bool TryTime(string? text, out TimeSpan time, out bool hasDate)
        {
            time = default;
            hasDate = false;
            var match = text is null ? Match.Empty : TimeParts.Match(text);
            if (!match.Success) return false;
            int Part(string group) => int.Parse(match.Groups[group].Value, CultureInfo.InvariantCulture);
            if (Part("h") > 23 || Part("m") > 59 || Part("s") > 59) return false;
            time = new TimeSpan(Part("h"), Part("m"), Part("s"));
            if (match.Groups["f"].Success) time += TimeSpan.FromTicks(long.Parse(match.Groups["f"].Value.PadRight(7, '0'), CultureInfo.InvariantCulture));
            if (!match.Groups["date"].Success) return true;
            hasDate = true;
            var date = match.Groups["date"].Value.Replace('/', '-').Replace('.', '-');
            if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)) return false;
            time += TimeSpan.FromTicks(day.Ticks);
            return true;
        }
    }
}
