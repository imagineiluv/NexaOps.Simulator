using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Traces
{
    /// <summary>두 줄기에서 순서를 지키며 가장 많이 맞는 짝을 찾는다. Myers의 방법이라 다른 곳이 적을수록 빠르다.</summary>
    internal static class Diff
    {
        /// <summary>다른 곳이 이보다 많으면 같은 작업의 로그로 보지 않는다. 메모리도 이 수의 제곱으로 는다.</summary>
        internal const int MaximumEdits = 4000;

        /// <returns>맞는 자리들. 다른 곳이 너무 많으면 null.</returns>
        public static List<(int One, int Other)>? Match<T>(IReadOnlyList<T> one, IReadOnlyList<T> other, int maximum = MaximumEdits) where T : IEquatable<T>
        {
            int head = 0, tail = 0;
            while (head < one.Count && head < other.Count && one[head].Equals(other[head])) head++;
            while (tail < one.Count - head && tail < other.Count - head && one[^(tail + 1)].Equals(other[^(tail + 1)])) tail++;
            int n = one.Count - head - tail, m = other.Count - head - tail;

            var pairs = new List<(int, int)>();
            for (int at = 0; at < head; at++) pairs.Add((at, at));
            if (n > 0 && m > 0)
            {
                if (Middle(one, other, head, n, m, maximum) is not List<(int, int)> middle) return null;
                pairs.AddRange(middle);
            }
            else if (n + m > maximum)
            {
                return null;
            }

            for (int at = tail; at > 0; at--) pairs.Add((one.Count - at, other.Count - at));
            return pairs;
        }

        private static List<(int, int)>? Middle<T>(IReadOnlyList<T> one, IReadOnlyList<T> other, int head, int n, int m, int maximum) where T : IEquatable<T>
        {
            int most = Math.Min(n + m, maximum);
            var reach = new int[2 * most + 3];
            var steps = new List<int[]>();
            for (int edits = 0; edits <= most; edits++)
            {
                for (int k = -edits; k <= edits; k += 2)
                {
                    int at = k + most + 1;
                    int x = k == -edits || (k != edits && reach[at - 1] < reach[at + 1]) ? reach[at + 1] : reach[at - 1] + 1;
                    while (x < n && x - k < m && x - k >= 0 && one[head + x].Equals(other[head + x - k])) x++;
                    reach[at] = x;
                    if (x >= n && x - k >= m)
                    {
                        steps.Add(Bcl.Part(reach, most + 1 - edits, most + 2 + edits));
                        return Back(steps, head, n, m);
                    }
                }

                steps.Add(Bcl.Part(reach, most + 1 - edits, most + 2 + edits));
            }

            return null;
        }

        /// <summary>끝에서부터 지나온 길을 되짚는다. steps[d]는 d번 고쳤을 때 k = -d..d마다 닿은 자리다.</summary>
        private static List<(int, int)> Back(List<int[]> steps, int head, int n, int m)
        {
            var pairs = new List<(int, int)>();
            int x = n, y = m;
            for (int edits = steps.Count - 1; edits > 0; edits--)
            {
                int[] before = steps[edits - 1];
                int k = x - y;
                int from = k == -edits || (k != edits && At(k - 1) < At(k + 1)) ? k + 1 : k - 1;
                int fromX = At(from), fromY = fromX - from;
                int start = from > k ? fromX : fromX + 1;
                while (x > start) pairs.Add((head + --x, head + --y));
                (x, y) = (fromX, fromY);

                int At(int line) => before[line + edits - 1];
            }

            while (x > 0 && y > 0) pairs.Add((head + --x, head + --y));
            pairs.Reverse();
            return pairs;
        }
    }
}
