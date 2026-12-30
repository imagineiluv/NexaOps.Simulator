using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Traces
{
    /// <summary>프로필 하나와 이름 붙은 값들로 된 명령줄.</summary>
    internal sealed class Arguments
    {
        private readonly Dictionary<string, List<string>> _values = new();
        private readonly HashSet<string> _flags = new();

        public string Profile { get; private set; } = string.Empty;

        /// <summary>처음 적은 값. 적지 않았으면 null.</summary>
        public string? this[string name] => _values.TryGetValue(name, out List<string>? values) ? values[0] : null;

        public IReadOnlyList<string> All(string name) => _values.GetValueOrDefault(name) ?? new List<string>();

        public bool Has(string flag) => _flags.Contains(flag);

        /// <summary>모르는 것이 하나라도 있으면 까닭을 돌려준다.</summary>
        /// <param name="names">뒤에 값을 적는 것.</param>
        /// <param name="flags">값이 없는 것.</param>
        /// <param name="many">여러 번 적을 수 있는 것.</param>
        public static (Arguments? Given, string? Problem) Read(IReadOnlyList<string> args, string[] names, string[] flags, string[] many)
        {
            var given = new Arguments();
            for (int at = 0; at < args.Count; at++)
            {
                string name = args[at];
                if (!name.StartsWith('-'))
                {
                    if (given.Profile.Length > 0) return (null, $"프로필은 하나만 적으세요: {name}");
                    given.Profile = name;
                    continue;
                }

                if (flags.Contains(name))
                {
                    given._flags.Add(name);
                    continue;
                }

                if (!names.Contains(name)) return (null, $"모르는 옵션입니다: {name}");
                if (at + 1 >= args.Count || args[at + 1].StartsWith("--", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(args[at + 1])) return (null, $"{name} 뒤에 값을 적으세요.");
                if (!given._values.TryGetValue(name, out List<string>? values)) given._values[name] = values = new List<string>();
                else if (!many.Contains(name)) return (null, $"{name}는 한 번만 적으세요.");
                values.Add(args[++at]);
            }

            return given.Profile.Length == 0 ? (null, "프로필 파일을 적으세요.") : (given, null);
        }
    }
}
