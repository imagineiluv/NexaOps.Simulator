using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>지금 실행하는 테스터의 버전.</summary>
    public static class TesterVersion
    {
        /// <summary>버전. 배포본은 뒤에 커밋이 붙는다(예: 0.1.0+cfafc71).</summary>
        public static string Current { get; } =
            typeof(TesterVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "알 수 없음";
    }
}
