using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Traces
{
    /// <summary>시험 대상이 로그 옆에 남긴 상태 사본. 통신 로그에 없는 글라스 위치와 남은 작업이 들어 있다.</summary>
    /// <param name="At">사본을 만든 시각. 이 시각 뒤의 로그를 재생하면 상태와 이어진다.</param>
    public sealed record StateCopy(string Path, DateTimeOffset At)
    {
        private const string Form = "'state-'yyyyMMdd'T'HHmmssfff'Z'";

        /// <summary>로그로 적은 곳에 있는 사본을 오래된 것부터. 파일을 적었으면 그 파일이 있는 폴더를 본다.</summary>
        public static IReadOnlyList<StateCopy> Find(IEnumerable<string> places) => places
            .Select(place => Directory.Exists(place) ? place : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(place))!)
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "state-*.db", SearchOption.AllDirectories))
            .Select(System.IO.Path.GetFullPath).Distinct()
            .Select(path => DateTimeOffset.TryParseExact(System.IO.Path.GetFileNameWithoutExtension(path), Form, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? new StateCopy(path, at) : null)
            .OfType<StateCopy>().OrderBy(copy => copy.At).ToArray();
    }
}
