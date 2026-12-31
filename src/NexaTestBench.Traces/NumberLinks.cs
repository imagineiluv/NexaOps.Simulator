using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Traces
{
    /// <summary>기준의 번호와 시험의 번호를 하나씩 짝짓는다. 가장 자주 함께 나온 짝부터 정한다.</summary>
    /// <remarks>
    /// 번호를 무시하면 다른 글라스를 보고한 것을 놓친다. 그래서 기준의 GLS-0001이 시험에서 GLS-4821이면 끝까지 그 짝인지 본다.
    /// 이름이 달라도 같은 번호를 싣는 칸은 함께 본다. 예: 설비 명령의 명령 번호와 완료 보고의 작업 번호.
    /// </remarks>
    internal sealed class NumberLinks
    {
        private readonly Dictionary<string, string> _group = new();
        private readonly Dictionary<(string Group, string Value), string> _toTest = new(), _toBase = new();

        /// <param name="seen">함께 나온 번호들. 앞에 나온 것부터.</param>
        public NumberLinks(IEnumerable<(string Name, string Base, string Test)> seen)
        {
            var votes = new OrderedDictionary<(string Name, string Base, string Test), int>();
            foreach ((string, string, string) one in seen) votes[one] = votes.TryGetValue(one, out int count) ? count + 1 : 1;
            Join(votes);

            var joined = new OrderedDictionary<(string Group, string Base, string Test), int>();
            foreach (((string name, string inBase, string inTest), int count) in votes)
            {
                (string, string, string) key = (_group[name], inBase, inTest);
                joined[key] = joined.TryGetValue(key, out int sum) ? sum + count : count;
            }

            // OrderByDescending은 같은 수끼리 앞에 나온 순서를 지킨다.
            foreach (((string group, string inBase, string inTest), _) in joined.OrderByDescending(vote => vote.Value)) Link(group, inBase, inTest);
        }

        /// <summary>기준의 번호에 이어진 시험의 번호. 없으면 null.</summary>
        public string? TestOf(string name, string inBase) => _toTest.GetValueOrDefault((GroupOf(name), inBase));

        /// <summary>시험의 번호에 이어진 기준의 번호. 없으면 null.</summary>
        public string? BaseOf(string name, string inTest) => _toBase.GetValueOrDefault((GroupOf(name), inTest));

        /// <summary>이어진 짝인지. 둘 다 처음 보는 번호면 여기서 짝짓는다.</summary>
        public bool Agree(string name, string inBase, string inTest) => TestOf(name, inBase) == inTest || Link(GroupOf(name), inBase, inTest);

        private string GroupOf(string name) => _group.GetValueOrDefault(name, name);

        private bool Link(string group, string inBase, string inTest)
        {
            if (_toTest.ContainsKey((group, inBase)) || _toBase.ContainsKey((group, inTest))) return false;
            _toTest[(group, inBase)] = inTest;
            _toBase[(group, inTest)] = inBase;
            return true;
        }

        /// <summary>같은 번호를 싣는 칸들을 묶는다. 1, 2, 3처럼 우연히 겹치는 짧은 번호는 짝까지 같을 때만 묶는다.</summary>
        private void Join(OrderedDictionary<(string Name, string Base, string Test), int> votes)
        {
            var best = new Dictionary<string, Dictionary<string, string>>();
            foreach (((string name, string inBase, string inTest), _) in votes.OrderByDescending(vote => vote.Value))
            {
                _group.TryAdd(name, name);
                if (!best.TryGetValue(name, out Dictionary<string, string>? links)) best[name] = links = new Dictionary<string, string>();
                links.TryAdd(inBase, inTest);
            }

            string[] names = best.Keys.Order(StringComparer.Ordinal).ToArray();
            for (int one = 0; one < names.Length; one++)
                for (int other = one + 1; other < names.Length; other++)
                {
                    (Dictionary<string, string> links, Dictionary<string, string> others) = (best[names[one]], best[names[other]]);
                    string[] shared = links.Keys.Where(others.ContainsKey).ToArray();
                    if (shared.Length == 0) continue;
                    bool same = shared.Count(value => links[value] == others[value]) >= 0.8 * shared.Length;
                    bool plain = shared.Length >= 0.8 * Math.Min(links.Count, others.Count) && Array.TrueForAll(shared, value => value.Length >= 4);
                    if (!same && !plain) continue;
                    (string from, string to) = (_group[names[other]], _group[names[one]]);
                    foreach (string name in names.Where(name => _group[name] == from)) _group[name] = to;
                }
        }
    }
}
