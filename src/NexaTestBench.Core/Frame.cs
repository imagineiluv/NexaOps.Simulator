using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>frame 메시지 한 건. 머리 20바이트와 '|'로 나눈 본문이다.</summary>
    /// <remarks>머리는 길이(2바이트, 작은 자리 먼저, 머리 포함), 결과(1바이트), 구분, 종류, 사유, 메시지 이름 순서다.</remarks>
    public sealed record Frame(string Direction, byte Result, string Type, string Reason, string Name, string Body)
    {
        public const int HeaderSize = 20, MaximumSize = ushort.MaxValue;

        public bool IsRequest => Direction == "REQ";

        /// <summary>0과 48('0')이 수락이고 나머지는 거절이다.</summary>
        public bool Accepted => Result is 0 or 48;

        /// <summary>프로필에 적은 내용으로 만든다.</summary>
        public static Frame Of(string message, FrameContent content) =>
            new(content.Direction, (byte)content.Result, content.Type ?? "CTL", content.Reason ?? "0000", message, content.Body);

        /// <summary>받은 바이트를 푼다. 길이는 머리에 적힌 값과 이미 같아야 한다.</summary>
        public static Frame Read(ReadOnlySpan<byte> bytes)
        {
            if (bytes.Length < HeaderSize) throw new ArgumentException($"메시지가 {HeaderSize}바이트보다 짧습니다.", nameof(bytes));
            return new(Text(bytes, 4), bytes[2], Text(bytes, 8), Text(bytes, 12), Text(bytes, 16), Encoding.UTF8.GetString(bytes[HeaderSize..]).TrimEnd('\0'));

            static string Text(ReadOnlySpan<byte> bytes, int offset) => Bcl.Latin1.GetString(bytes.Slice(offset, 4)).TrimEnd('\0', ' ');
        }

        public byte[] ToBytes()
        {
            byte[] body = Encoding.UTF8.GetBytes(Body);
            var bytes = new byte[HeaderSize + body.Length];
            if (bytes.Length > MaximumSize) throw new InvalidOperationException($"메시지가 {MaximumSize}바이트보다 깁니다.");
            BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)bytes.Length);
            bytes[2] = Result;
            Put(4, Direction);
            Put(8, Type);
            Put(12, Reason);
            Put(16, Name);
            body.CopyTo(bytes, HeaderSize);
            return bytes;

            void Put(int offset, string text)
            {
                if (text.Length > 4) throw new ArgumentException($"머리의 칸은 4바이트입니다({text}).", nameof(text));
                Encoding.ASCII.GetBytes(text, 0, text.Length, bytes, offset);
            }
        }
    }
}
