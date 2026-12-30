using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Nexa.Components.Tcp;
using NexaTestBench.Core;

namespace NexaTestBench.Links
{
    /// <summary>TCP로 메시지를 주고받는다. 프로필의 메시지 형식에 따라 frame이나 한 줄에 하나씩 적은 JSON을 쓴다.</summary>
    internal sealed class TcpLink : SocketLink, IMessageLink
    {
        public TcpLink(LinkSetup setup)
            : base(setup)
        {
            _json = setup.CarriesJson;
        }

        private const int LongestLine = 1 << 20;

        private readonly bool _json;
        private volatile ITcpSession? _session;

        public event Action<LinkMessage>? Received;

        protected override TcpFramingOptions Framing => _json
            ? TcpFramingOptions.DelimiterFramed(new[] { (byte)'\n' }, LongestLine)
            : TcpFramingOptions.LengthPrefixed(2, TcpByteOrder.LittleEndian, lengthIncludesPrefix: true, Frame.HeaderSize, Frame.MaximumSize, TcpLengthPrefixWriteMode.ExpectPreFramed);

        protected override string FormatHint => _json
            ? "한 줄에 JSON 하나를 적고 줄을 바꾸는 형식인지 확인하세요."
            : $"맨 앞 2바이트에 전체 길이를 작은 자리부터 적은 {Frame.HeaderSize}바이트 머리인지 확인하세요.";

        public async Task SendAsync(LinkMessage message, CancellationToken cancellationToken)
        {
            byte[] bytes = message switch
            {
                FrameMessage frame when !_json => frame.Frame.ToBytes(),
                JsonMessage json when _json => Encoding.UTF8.GetBytes(json.Text.ReplaceLineEndings(" ")),
                _ => throw new ArgumentException("이 연결로 보낼 수 없는 형식입니다.", nameof(message)),
            };
            ITcpSession session = _session ?? throw new InvalidOperationException("연결되어 있지 않습니다.");
            await session.SendAsync(bytes, cancellationToken).ConfigureAwait(false);
        }

        protected override async Task ServeAsync(ITcpSession session, CancellationToken stop)
        {
            _session = session;
            Report(ConnectionState.Connected);
            while (true)
            {
                TcpFrame frame = await session.ReadAsync(stop).ConfigureAwait(false);
                if (!_json) Received?.Invoke(new FrameMessage(Frame.Read(frame.Payload.Span)));
                else if (Encoding.UTF8.GetString(frame.Payload.Span).Trim() is { Length: > 0 } text) Received?.Invoke(new JsonMessage(text));
            }
        }

        protected override void Left(ITcpSession session)
        {
            if (_session == session) _session = null;
        }
    }
}
