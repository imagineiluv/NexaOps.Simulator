using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>기록, 연결 설정, 초안을 저장하는 이 PC의 폴더.</summary>
    public static class TesterFolder
    {
        private const string Name = "NexaTestBench", FormerName = "NexaScenarioTester";

        public static string Current => In(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

        /// <summary>이름을 바꾸기 전에 쓰던 폴더가 있으면 그대로 쓴다.</summary>
        /// <remarks>옮기지 않으므로 잃을 것이 없고, 옛 버전을 다시 켜도 같은 기록이 보인다. 새 폴더가 이미 있으면 그쪽에 쓰던 것이다.</remarks>
        public static string In(string parent)
        {
            string own = Path.Combine(parent, Name), former = Path.Combine(parent, FormerName);
            return !Directory.Exists(own) && Directory.Exists(former) ? former : own;
        }
    }
}
