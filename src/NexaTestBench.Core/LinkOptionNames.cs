using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>프로필의 options에 적을 수 있는 통신 설정. 여기 없는 이름은 테스터가 쓰지 않으므로 프로필을 열 때 알린다.</summary>
    public static class LinkOptionNames
    {
        /// <summary>접속을 시작한 때부터 기다리는 시간.</summary>
        public const string Connect = "접속 제한";

        /// <summary>보낸 뒤 상대가 받거나 답할 때까지 기다리는 시간.</summary>
        public const string Answer = "응답 제한";

        /// <summary>PLC의 신호를 다시 읽는 간격.</summary>
        public const string Poll = "읽는 주기";

        /// <summary>HSMS의 세션 번호. 시간이 아니라서 단위 없이 적는다.</summary>
        public const string Session = "세션 번호";

        /// <summary>통신 종류와 사람이 읽는 이름.</summary>
        public static IReadOnlyDictionary<string, string> Kinds => ProfileRules.LinkKinds;

        /// <summary>통신 종류마다 적을 수 있는 설정.</summary>
        public const string SecsRole = "SECS role";
        public static IReadOnlyList<string> Of(string kind) => kind switch
        {
            "tcp" => new[] { Connect, Answer },
            "mc3e" => new[] { Connect, Answer, Poll },
            "hsms" => new[] { Session, "T3", "T5", "T6", "T7", "T8", SecsRole },
            _ => Array.Empty<string>(),
        };
    }
}
