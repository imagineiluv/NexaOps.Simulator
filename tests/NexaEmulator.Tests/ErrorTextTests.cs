using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using NexaOps.Common;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>화면에 보일 오류 글. Windows와 .NET의 영어 글을 짧은 한국어로 바꾼다.</summary>
    public class ErrorTextTests
    {
        [Fact]
        public void Our_own_text_is_kept() =>
            Assert.Equal("값 '9'를 읽지 못함", ErrorText.Of(new FormatException("값 '9'를 읽지 못함", new SocketException(10048))));

        [Fact]
        public void A_port_in_use_is_told_in_Korean()
        {
            var first = new TcpListener(IPAddress.Loopback, 0);
            first.Start();
            try
            {
                var error = Assert.Throws<SocketException>(() => new TcpListener(IPAddress.Loopback, ((IPEndPoint)first.LocalEndpoint).Port).Start());
                Assert.Equal("다른 프로그램이 쓰는 포트", ErrorText.Of(error));
            }
            finally
            {
                first.Stop();
            }
        }

        [Theory]
        [InlineData(10061, "상대가 연결을 받지 않음(프로그램이 꺼졌거나 포트가 다름)")]
        [InlineData(10060, "상대가 답하지 않음")]
        [InlineData(10054, "연결이 끊김")]
        [InlineData(10049, "이 PC에 없는 주소")]
        public void Socket_errors_are_found_inside_other_errors(int code, string text) =>
            Assert.Equal(text, ErrorText.Of(new AggregateException(new IOException("Unable to read data.", new SocketException(code)))));

        [Fact]
        public void A_locked_file_and_a_missing_file_are_told_apart()
        {
            var path = Path.GetTempFileName();
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                    Assert.Equal("다른 프로그램이 파일을 쓰는 중", ErrorText.Of(Assert.Throws<IOException>(() => File.ReadAllText(path))));
            }
            finally
            {
                File.Delete(path);
            }

            Assert.Equal("파일 없음: a.yaml", ErrorText.Of(new FileNotFoundException("Could not find file.", "a.yaml")));
        }

        [Fact]
        public void An_unknown_error_keeps_its_original_text() =>
            Assert.Equal("예상하지 못한 오류 (InvalidOperationException: Sequence contains no elements)", ErrorText.Of(new InvalidOperationException("Sequence contains no elements")));
    }
}
