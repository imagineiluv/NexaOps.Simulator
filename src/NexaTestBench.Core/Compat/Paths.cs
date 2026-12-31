using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace NexaTestBench
{
    /// <summary>.NET Framework 4.8에 없는 경로 메서드와 명령줄 만들기.</summary>
    public static class PathTools
    {
        /// <summary>현재 폴더나 현재 드라이브에 따라 달라지지 않는 경로인지.</summary>
        public static bool IsFullyQualified(string path)
        {
            if (path.Length >= 2 && IsSeparator(path[0])) return IsSeparator(path[1]) || path[1] == '?';
            return path.Length >= 3 && path[1] == ':' && IsSeparator(path[2]) && (path[0] is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
        }

        public static bool EndsInSeparator(string path) => path.Length > 0 && IsSeparator(path[path.Length - 1]);

        /// <summary>마지막 구분자 뒤의 글. "a.log:61"처럼 줄 번호가 붙은 글도 그대로 돌려준다(.NET Framework의 Path.GetFileName은 콜론에서 자른다).</summary>
        public static string FileName(string place) => place.Substring(place.LastIndexOfAny(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }) + 1);

        /// <summary>끝의 구분자를 뺀다. 드라이브의 맨 위(<c>C:\</c>)는 그대로 둔다.</summary>
        public static string TrimEndingSeparator(string path) =>
            EndsInSeparator(path) && path.Length > (Path.GetPathRoot(path)?.Length ?? 0) ? path.Substring(0, path.Length - 1) : path;

        /// <summary>folder에서 본 path. 드라이브가 다르면 전체 경로를 돌려준다.</summary>
        public static string Relative(string folder, string path)
        {
            string from = Path.GetFullPath(folder), to = Path.GetFullPath(path);
            if (!string.Equals(Path.GetPathRoot(from), Path.GetPathRoot(to), StringComparison.OrdinalIgnoreCase)) return to;
            string[] up = Parts(from), down = Parts(to);
            int same = 0;
            while (same < up.Length && same < down.Length && string.Equals(up[same], down[same], StringComparison.OrdinalIgnoreCase)) same++;
            string[] steps = Enumerable.Repeat("..", up.Length - same).Concat(down.Skip(same)).ToArray();
            if (steps.Length == 0) return ".";
            string relative = string.Join(Path.DirectorySeparatorChar.ToString(), steps);
            return EndsInSeparator(to) ? relative + Path.DirectorySeparatorChar : relative;
        }

        /// <summary>인수를 명령줄 하나로 잇는다. 받는 프로그램은 넘긴 그대로 나눠 받는다.</summary>
        public static string CommandLine(IEnumerable<string> arguments) => string.Join(" ", arguments.Select(Quote));

        private static string Quote(string argument)
        {
            if (argument.Length > 0 && argument.All(letter => !char.IsWhiteSpace(letter) && letter != '"')) return argument;
            var quoted = new StringBuilder("\"");
            int slashes = 0;
            foreach (char letter in argument)
            {
                if (letter == '\\')
                {
                    slashes++;
                    continue;
                }

                // 따옴표 앞의 역슬래시는 두 배로 적어야 글자로 남는다.
                quoted.Append('\\', letter == '"' ? slashes * 2 + 1 : slashes).Append(letter);
                slashes = 0;
            }

            return quoted.Append('\\', slashes * 2).Append('"').ToString();
        }

        private static string[] Parts(string path) =>
            path.Substring(Path.GetPathRoot(path)?.Length ?? 0).Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

        private static bool IsSeparator(char letter) => letter is '\\' or '/';
    }
}
