using System;
using System.Linq;
using NexaGEM.Abstractions;

namespace NexaSimulator.Secs
{
    /// <summary>받은 요청에 스스로 답하는 방식.</summary>
    public enum AutoReplyMode
    {
        /// <summary>답하지 않는다. 사람이 응답 메시지를 골라 보낸다.</summary>
        Off,

        /// <summary>SMD에서 그 요청에 AutoReply가 켜져 있을 때만 답한다.</summary>
        Marked,

        /// <summary>SMD에 응답 정의가 있으면 답한다. 없으면 S1F1과 S1F13에만 기본 답을 보낸다.</summary>
        All,
    }

    /// <summary>받은 요청에 보낼 답을 SMD에서 찾는다.</summary>
    public static class ReplyFinder
    {
        /// <summary>S1F13과 S1F14에 넣는 이름표. 호스트는 빈 리스트를 보낸다(E5).</summary>
        public static Item Identity(EquipmentRole role) =>
            Identity(role, "NEXASIM", "1.0");

        /// <summary>Shared identity shape, with the caller's unchanged product/model values.</summary>
        public static Item Identity(EquipmentRole role, string model, string revision) =>
            role == EquipmentRole.Host ? Item.L() : Item.L(Item.A(model), Item.A(revision));

        /// <summary>Build only the native S1F1/S1F13 fallback reply, preserving request correlation.
        /// The caller still owns policy about whether the received request should be answered.</summary>
        public static SecsMessage? DefaultReply(SecsMessage request, EquipmentRole role, string model = "NEXASIM", string revision = "1.0")
        {
            if (request.Stream != 1) return null;
            if (request.Function == 1) return request.CreateReply(Identity(role, model, revision));
            return request.Function == 13 ? request.CreateReply(Item.L(Item.B(0), Identity(role, model, revision))) : null;
        }

        /// <summary>SMD에 있는 답을 쓴다. <see cref="AutoReplyMode.All"/>에서는 정의가 없어도 S1F1과 S1F13에 기본 답을 만든다.</summary>
        public static SecsMessage? Find(SmdFile file, SecsMessage request, EquipmentRole role, AutoReplyMode mode = AutoReplyMode.All)
        {
            if (mode == AutoReplyMode.Off || !request.IsPrimary) return null;
            if (mode == AutoReplyMode.Marked &&
                !file.Messages.Any(m => m.Stream == request.Stream && m.Function == request.Function && m.AutoReply && !SentOnlyBy(m, role)))
                return null;

            var definition = file.Messages.FirstOrDefault(m => m.Stream == request.Stream && m.Function == request.Function + 1 && m.IsSentBy(role));
            if (definition is not null) return request.CreateReply(definition.Body?.ToItem(sending: true));
            return mode == AutoReplyMode.All ? DefaultReply(request, role) : null;
        }

        /// <summary>이 요청의 정의에 적힌 응답 지연. 없으면 0.</summary>
        public static TimeSpan DelayFor(SmdFile file, SecsMessage request, EquipmentRole role) =>
            TimeSpan.FromMilliseconds(file.Messages
                .Where(m => m.Stream == request.Stream && m.Function == request.Function && !SentOnlyBy(m, role))
                .Select(m => m.ReplyDelayMs).FirstOrDefault(ms => ms > 0));

        /// <summary>이 역할만 보내는 메시지인지(그러면 이 역할이 받을 요청이 아니다).</summary>
        private static bool SentOnlyBy(SmdMessage message, EquipmentRole role)
        {
            var other = role == EquipmentRole.Host ? EquipmentRole.Equipment : EquipmentRole.Host;
            return message.IsSentBy(role) && !message.IsSentBy(other);
        }
    }
}
