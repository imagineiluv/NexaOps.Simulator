using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    /// <summary>기록 보내기에서 요청 하나를 보낸 결과. 화면의 글자와 색은 이 값에서 정한다.</summary>
    public enum SendState
    {
        /// <summary>보냈고, 답이 있으면 받아들였다(결과 코드 0).</summary>
        Ok,

        /// <summary>답은 받았지만 성공인지 판정하지 않는다(결과 코드가 없는 답, 연습 모드).</summary>
        Unjudged,

        /// <summary>아직 끝나지 않았다(보내는 중, 접수만 됨).</summary>
        Pending,

        /// <summary>사람이 확인해야 한다(답 없음, 거절 코드, 차단).</summary>
        NeedsCheck,

        /// <summary>보내지 못했다.</summary>
        Failed,
    }

    /// <summary>이번에 받은 답과 로그에 기록된 답을 견준 결과.</summary>
    public enum ReplyComparison
    {
        /// <summary>이번에 받은 답이 없다.</summary>
        NoReply,

        /// <summary>로그에 기록된 답이 없다.</summary>
        NoBaseline,

        /// <summary>로그에 기록된 답을 읽지 못했다.</summary>
        BaselineUnreadable,

        Same,

        Different,
    }

    /// <summary>기록 보내기가 답을 견주고, 남은 요청을 더 보낼지 정하는 규칙.</summary>
    public static class ReplayRule
    {
        /// <summary>SxFy와 본문을 견준다. SystemBytes와 시각은 보낼 때마다 달라 보지 않는다.</summary>
        public static ReplyComparison Compare(LogEntry? recorded, SecsMessage? reply)
        {
            if (reply is null) return ReplyComparison.NoReply;
            if (recorded is null) return ReplyComparison.NoBaseline;
            if (recorded.Problem != null) return ReplyComparison.BaselineUnreadable;
            return recorded.Stream == reply.Stream && recorded.Function == reply.Function && Equals(recorded.Body?.Item, reply.Root)
                ? ReplyComparison.Same
                : ReplyComparison.Different;
        }

        /// <summary>
        /// 요청 하나를 보낸 뒤 남은 요청을 보내지 않고 멈추는지. 결과를 확인해야 하거나, 답이 기록과 다르거나, 사용자가 멈췄으면 멈춘다.
        /// 판정하지 않은 답과 견줄 기록이 없는 답은 이어 보낸다.
        /// </summary>
        public static bool StopsAfter(SendState state, ReplyComparison comparison, bool stopRequested) =>
            stopRequested
            || state == SendState.NeedsCheck || state == SendState.Failed || state == SendState.Pending
            || comparison == ReplyComparison.Different;
    }
}
