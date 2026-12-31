using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using NexaGEM.Abstractions;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>연결로 주고받는 메시지 한 건.</summary>
    public abstract record LinkMessage
    {
        /// <summary>기록에 남길 이름과 내용.</summary>
        public abstract string Summary { get; }

        /// <summary>상대가 답을 기다리는 메시지인지 알려 준다.</summary>
        public abstract bool NeedsAnswer { get; }
    }

    /// <summary>머리 20바이트와 본문으로 된 TCP 메시지.</summary>
    public sealed record FrameMessage(Frame Frame) : LinkMessage
    {
        public override string Summary => $"{Frame.Name} {Frame.Direction} {Frame.Body}";
        public override bool NeedsAnswer => Frame.IsRequest;
    }

    /// <summary>JSON 메시지. TCP로는 한 줄에 하나씩 적고, MQTT로는 <see cref="Topic"/>에 보낸다. 받은 글자를 그대로 둔다.</summary>
    /// <param name="Topic">MQTT의 전체 토픽. TCP로 주고받으면 null.</param>
    public sealed record JsonMessage(string Text, string? Topic = null) : LinkMessage
    {
        public override string Summary => Topic is null ? Text : $"{Topic} {Text}";
        public override bool NeedsAnswer => false;
    }

    /// <summary>SECS-II 메시지. 받은 메시지에 답할 때는 <see cref="SecsMessage.CreateReply"/>로 만든 것을 보낸다.</summary>
    public sealed record HsmsMessage(SecsMessage Message) : LinkMessage
    {
        /// <summary>Local identity of the actual TCP/GEM connection, never configured DeviceId or transmitted field.</summary>
        public Guid? SessionEpoch { get; init; }
        /// <summary>Request identity echoed only by the response of that native GEM SendAsync operation.</summary>
        public Guid? OperationId { get; init; }
        /// <summary>Explicit local SECS role of the actual opened session for incoming wire messages only; not TCP dial/listen and not mutable editor settings.</summary>
        public string? LocalSecsRole { get; init; }
        public override string Summary => Message.Root is null ? Message.ToSxFy() : $"{Message.ToSxFy()} {Message.Root}";
        public override bool NeedsAnswer => Message.IsPrimary && Message.ReplyExpected;
    }
}
