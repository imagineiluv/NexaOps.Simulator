using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    public static class Korean
    {
        /// <summary>받침이 있으면 <paramref name="closed"/>를, 없으면 <paramref name="open"/>을 붙인다. 영문과 숫자는 읽는 소리로 정한다.</summary>
        public static string Josa(string word, string closed, string open)
        {
            char last = word.Trim() is { Length: > 0 } text ? text[^1] : ' ';
            bool hasFinal = last is >= '가' and <= '힣' ? (last - '가') % 28 > 0 : "LMNRlmnr013678".Contains(last);
            return word + (hasFinal ? closed : open);
        }
    }
}
