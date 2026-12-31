using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;

namespace NexaTestBench.Traces
{
    /// <summary>메시지나 신호가 실은 값 하나.</summary>
    public sealed record TraceValue(string Name, string Value);

    /// <summary>오간 메시지 한 건, 또는 신호가 바뀐 일 한 건.</summary>
    public sealed class TraceEvent
    {
        public DateTimeOffset At { get; init; }

        /// <summary>프로필에 적힌 연결의 id.</summary>
        public string Link { get; init; } = null!;

        /// <summary>보냈거나 신호를 바꾼 참여자의 id.</summary>
        public string Sender { get; init; } = null!;

        /// <summary>보낸 쪽을 사람에게 보일 이름.</summary>
        public string SenderName { get; init; } = null!;

        /// <summary>시험 대상이 보냈거나 바꿨으면 true. 제품의 로그에 제품 쪽으로 적힌 신호라도 다른 장치가 켜는 것이면 false다.</summary>
        public bool FromTarget { get; init; }

        /// <summary>메시지나 신호의 이름. 예: RGET, S6F13, SendAble.</summary>
        public string Name { get; init; } = null!;

        /// <summary>사람에게 보일 이름. 예: 꺼내기(RGET).</summary>
        public string Title { get; init; } = null!;

        public bool IsSignal { get; init; }

        public bool IsReply { get; init; }

        /// <summary>답이면 그 요청. 요청이 로그에 없으면 null.</summary>
        public TraceEvent? Request { get; internal set; }

        /// <summary>요청이면 그 답. 답이 없으면 null.</summary>
        public TraceEvent? Reply { get; internal set; }

        public IReadOnlyList<TraceValue> Values { get; init; } = null!;

        /// <summary>값의 이름과 순서를 프로필이 아는지. 모르면 다른 값이 정상인지 가릴 수 없다.</summary>
        public bool Known { get; init; } = true;

        /// <summary>본문이 가려졌거나 잘렸거나 틀려서 다 읽지 못한 까닭.</summary>
        public string? Problem { get; init; }

        public string Path { get; init; } = null!;

        /// <summary>파일의 줄 번호. 1부터 센다.</summary>
        public long Line { get; init; }

        /// <summary>로그에 적힌 원문. 전문은 읽을 수 있는 글로 푼 것이다.</summary>
        public string Raw { get; init; } = null!;

        /// <summary>요청과 답을 잇는 번호. 읽는 동안에만 쓴다.</summary>
        internal string? Serial { get; init; }

        /// <summary>전문 머리의 결과 바이트.</summary>
        internal int Result { get; init; }

        /// <summary>접속한 쪽이 보냈는지. 전문의 요청과 답을 이을 때만 쓴다.</summary>
        internal bool ToServer { get; init; }

        public string? ValueOf(string name) => Values.FirstOrDefault(value => value.Name == name)?.Value;
    }

    /// <summary>로그에서 읽은 것을 시각 순서로 늘어놓은 것.</summary>
    /// <param name="Unread">읽지 못한 줄이나 파일. 하나라도 있으면 두 로그가 같다고 판정하지 않는다.</param>
    public sealed record Trace(IReadOnlyList<TraceEvent> Events, IReadOnlyList<string> Files, IReadOnlyList<string> Unread)
    {
        /// <summary>테스터가 시험하면서 남긴 기록에서 읽었는지. 통신을 맺는 S1F13은 여기에 남지 않는다.</summary>
        public bool FromTester { get; init; }

        /// <summary>시험 대상이 쓰는 연결. 로그에 기록이 하나도 없는 연결도 넣는다.</summary>
        public IReadOnlyList<ProfileLink> Links { get; init; } = Array.Empty<ProfileLink>();

        public DateTimeOffset? First => Events.Count == 0 ? null : Events[0].At;

        public DateTimeOffset? Last => Events.Count == 0 ? null : Events[^1].At;
    }
}
