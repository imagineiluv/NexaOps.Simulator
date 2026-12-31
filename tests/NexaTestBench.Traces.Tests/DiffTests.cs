using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Traces.Tests
{
    public sealed class DiffTests
    {
        /// <summary>표를 채워 구한 답과 맞는 짝의 수가 같은지, 짝이 정말 같고 순서를 지키는지 본다.</summary>
        [Fact]
        public void 가장_많은_짝을_찾는다()
        {
            var random = new Random(3);
            for (int turn = 0; turn < 3000; turn++)
            {
                string one = Some(), other = Some();
                List<(int One, int Other)> pairs = Diff.Match(one.ToCharArray(), other.ToCharArray())!;
                Assert.Equal(Longest(one, other), pairs.Count);
                Assert.True(pairs.All(pair => one[pair.One] == other[pair.Other]), $"{one} {other}");
                Assert.True(pairs.Zip(pairs.Skip(1)).All(two => two.First.One < two.Second.One && two.First.Other < two.Second.Other), $"{one} {other}");
            }

            string Some() => new(Enumerable.Range(0, random.Next(12)).Select(_ => "abc"[random.Next(3)]).ToArray());
        }

        [Fact]
        public void 너무_다르면_멈춘다() => Assert.Null(Diff.Match(Enumerable.Range(0, 60).ToArray(), Enumerable.Range(100, 60).ToArray(), 50));

        private static int Longest(string one, string other)
        {
            var table = new int[one.Length + 1, other.Length + 1];
            for (int at = one.Length - 1; at >= 0; at--)
                for (int there = other.Length - 1; there >= 0; there--)
                    table[at, there] = one[at] == other[there] ? table[at + 1, there + 1] + 1 : Math.Max(table[at + 1, there], table[at, there + 1]);
            return table[0, 0];
        }
    }
}
