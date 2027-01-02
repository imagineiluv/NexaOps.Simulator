using System;

namespace NexaOps.Common.Tcp
{
    public enum FrameState
    {
        /// <summary>더 받아야 한다.</summary>
        More,

        /// <summary>한 덩어리가 다 왔다.</summary>
        Done,

        /// <summary>읽을 수 없는 형식이다. 어디서부터 다시 읽을지 알 수 없으므로 연결을 끊는다.</summary>
        Bad,
    }

    /// <summary>끝없이 이어지는 TCP 바이트를 메시지 하나씩으로 나눈다.</summary>
    public interface ITcpFraming
    {
        /// <summary>맨 앞의 메시지를 찾는다. 찾으면 메시지의 길이와, 그 뒤에 버릴 바이트까지 더한 길이를 알려 준다.</summary>
        FrameState Find(ReadOnlySpan<byte> bytes, out int length, out int used);

        /// <summary>보낼 메시지를 선에 실을 바이트로 바꾼다.</summary>
        byte[] Wrap(byte[] message);
    }

    /// <summary>한 줄에 하나씩 보낸다.</summary>
    public sealed class LineFraming : ITcpFraming
    {
        private const byte End = (byte)'\n';

        private readonly int _longest;

        public LineFraming(int longest) => _longest = longest;

        public FrameState Find(ReadOnlySpan<byte> bytes, out int length, out int used)
        {
            length = bytes.IndexOf(End);
            used = length + 1;
            if (length < 0) return bytes.Length >= _longest ? FrameState.Bad : FrameState.More;
            return used > _longest ? FrameState.Bad : FrameState.Done;
        }

        public byte[] Wrap(byte[] message)
        {
            if (Array.IndexOf(message, End) >= 0) throw new ArgumentException("한 줄로 보낼 메시지에 줄바꿈이 있습니다.", nameof(message));
            if (message.Length + 1 > _longest) throw new ArgumentException($"메시지가 {_longest}바이트보다 깁니다.", nameof(message));
            var bytes = new byte[message.Length + 1];
            message.CopyTo(bytes, 0);
            bytes[message.Length] = End;
            return bytes;
        }
    }

    /// <summary>맨 앞 2바이트에 전체 길이를 작은 자리부터 적은 메시지.</summary>
    public sealed class LengthFraming : ITcpFraming
    {
        private readonly int _shortest, _longest;

        public LengthFraming(int shortest, int longest)
        {
            (_shortest, _longest) = (shortest, longest);
        }

        public FrameState Find(ReadOnlySpan<byte> bytes, out int length, out int used)
        {
            used = length = 0;
            if (bytes.Length < 2) return FrameState.More;
            used = length = bytes[0] | (bytes[1] << 8);
            if (length < _shortest || length > _longest) return FrameState.Bad;
            return bytes.Length < length ? FrameState.More : FrameState.Done;
        }

        public byte[] Wrap(byte[] message)
        {
            if (message.Length < _shortest || message.Length > _longest || (message[0] | (message[1] << 8)) != message.Length)
                throw new ArgumentException("메시지의 길이와 머리에 적은 길이가 다릅니다.", nameof(message));
            return message;
        }
    }
    /// <summary>Immutable frame boundary options. Length includes start and end bytes.</summary>
    public sealed class DelimitedFraming : ITcpFraming
    {
        private readonly byte[] start, end;
        public int MaximumWireBytes { get; }
        internal int PayloadOffset => start.Length;

        public DelimitedFraming(byte[] start, byte[] end, int maximumWireBytes)
        {
            if (start == null || end == null || end.Length == 0 || start.Length > 64 || end.Length > 64 ||
                maximumWireBytes < start.Length + end.Length || maximumWireBytes > 1024 * 1024)
                throw new ArgumentException("Invalid TCP frame boundary or maximum length.");
            this.start = (byte[])start.Clone(); this.end = (byte[])end.Clone(); MaximumWireBytes = maximumWireBytes;
        }

        public FrameState Find(ReadOnlySpan<byte> bytes, out int length, out int used)
        {
            length = used = 0;
            int prefixBytes = Math.Min(bytes.Length, start.Length);
            if (!bytes.Slice(0, prefixBytes).SequenceEqual(start.AsSpan(0, prefixBytes))) return FrameState.Bad;
            if (bytes.Length < start.Length) return FrameState.More;
            int index = bytes.Slice(start.Length).IndexOf(end.AsSpan());
            if (index < 0) return bytes.Length >= MaximumWireBytes ? FrameState.Bad : FrameState.More;
            used = start.Length + index + end.Length;
            length = index;
            return used <= MaximumWireBytes ? FrameState.Done : FrameState.Bad;
        }

        public byte[] Wrap(byte[] message)
        {
            if (message == null || message.Length > MaximumWireBytes - start.Length - end.Length)
                throw new ArgumentException("TCP payload exceeds frame length.", nameof(message));
            var wire = new byte[start.Length + message.Length + end.Length];
            Buffer.BlockCopy(start, 0, wire, 0, start.Length);
            Buffer.BlockCopy(message, 0, wire, start.Length, message.Length);
            Buffer.BlockCopy(end, 0, wire, start.Length + message.Length, end.Length);
            // Also catch a terminator crossing the payload/suffix boundary.
            if (Find(wire, out int length, out int used) != FrameState.Done || length != message.Length || used != wire.Length)
                throw new ArgumentException("TCP payload contains an ambiguous frame boundary.", nameof(message));
            return wire;
        }
    }

    public sealed class TcpReceivedFrame
    {
        public TcpReceivedFrame(byte[] payload, byte[] wireBytes) { Payload = payload; WireBytes = wireBytes; }
        public byte[] Payload { get; }
        public byte[] WireBytes { get; }
    }
}
