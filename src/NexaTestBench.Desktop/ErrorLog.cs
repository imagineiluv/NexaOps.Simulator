using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    /// <summary>예상하지 못한 오류를 파일로 남기고, 사람에게 보일 말을 만든다.</summary>
    internal sealed class ErrorLog
    {
        private readonly string _folder;

        public ErrorLog(string folder)
        {
            _folder = folder;
        }

        private const int MaximumFiles = 50;

        private readonly object _gate = new();
        private readonly HashSet<string> _seen = new();

        /// <summary>오류를 남기고 사람에게 보일 말을 돌려준다. 앞에서 알린 것과 같은 오류면 null. 화면을 그릴 때마다 나는 오류로 창이 쌓이지 않게 한다.</summary>
        /// <param name="signals">설비에 켜 둔 신호.</param>
        /// <param name="ending">프로그램이 꺼지는 오류인지.</param>
        public string? Tell(Exception error, IReadOnlyList<string> signals, bool ending)
        {
            lock (_gate)
                if (!_seen.Add($"{error.GetType()}{error.StackTrace}") && !ending) return null;
            string? file = Write(error, signals);
            var text = new StringBuilder(ending ? "예상하지 못한 오류로 테스터를 닫습니다." : "예상하지 못한 오류가 났습니다. 화면이 맞지 않을 수 있으니 하던 일을 마치고 테스터를 다시 켜세요.");
            if (signals.Count > 0)
                text.Append($"\n\n설비에 켜 둔 신호가 있습니다: {string.Join(", ", signals)}\n")
                    .Append(ending ? "테스터로는 끌 수 없습니다. 설비에서 직접 확인하고 끄세요." : "시나리오 화면에서 끄거나, 설비에서 직접 확인하고 끄세요.");
            text.Append($"\n\n{error.Message}\n\n").Append(file is null ? "오류 내용을 파일로 남기지 못했습니다." : $"오류 내용: {file}");
            return text.ToString();
        }

        /// <summary>오류를 파일로 남긴다. 남기지 못하면 null.</summary>
        public string? Write(Exception error, IReadOnlyList<string> signals)
        {
            try
            {
                Directory.CreateDirectory(_folder);
                foreach (string old in Directory.GetFiles(_folder, "error-*.txt").OrderDescending(StringComparer.Ordinal).Skip(MaximumFiles - 1)) File.Delete(old);
                DateTime now = DateTime.Now;
                string path = Path.Combine(_folder, $"error-{now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture)}.txt");
                File.WriteAllText(path, $"NexaTestBench {TesterVersion.Current}\n{now.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)}\n" +
                    $"켜 둔 신호: {(signals.Count == 0 ? "없음" : string.Join(", ", signals))}\n\n{error}\n");
                return path;
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
