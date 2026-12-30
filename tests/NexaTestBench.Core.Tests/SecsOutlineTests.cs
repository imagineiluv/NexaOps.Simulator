using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Xunit;

namespace NexaTestBench.Core.Tests
{
    /// <summary>줄로 적은 SECS 본문의 구조.</summary>
    public sealed class SecsOutlineTests
    {
        [Theory]
        [InlineData("[\"DATAID:U1\",[[\"RPTID:U1\",[\"LOT:A28\",\"ON:BOOLEAN\"]],[]],\"END:F4\"]")]
        [InlineData("\"ACKC6:U1\"")]
        [InlineData("[]")]
        public void A_body_comes_back_as_it_was(string json)
        {
            var body = JsonNode.Parse(json);
            (JsonNode? read, string? refused) = SecsOutline.Read(SecsOutline.Write(body));
            Assert.Null(refused);
            Assert.True(JsonNode.DeepEquals(body, read));
        }

        [Fact]
        public void Lists_are_followed_by_indentation()
        {
            Assert.Equal("[\"A:U1\",[\"B:U1\"],\"C:U1\"]", SecsOutline.Read("L\r\n\tA:U1\r\n\r\n  L\r\n      B:U1\r\n  C:U1").Body!.ToJsonString());
            Assert.Equal((null, null), SecsOutline.Read(" \r\n"));
        }

        [Theory]
        [InlineData("L\n  A:U3", "2번째 줄")]
        [InlineData("A:U1\nB:U1", "목록 밖")]
        [InlineData("L\nA:U1", "목록 밖")]
        [InlineData("L\n  A:U1\n    B:U1", "들여쓰기")]
        [InlineData("L\n    A:U1\n  B:U1", "들여쓰기")]
        public void What_cannot_be_read_is_explained(string text, string expected)
        {
            (JsonNode? body, string? refused) = SecsOutline.Read(text);
            Assert.Null(body);
            Assert.Contains(expected, refused, StringComparison.Ordinal);
        }
    }
}
