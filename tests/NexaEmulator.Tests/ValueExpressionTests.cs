using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Runtime;
using NexaEmulator.Tags;
using NexaEmulator.Workflows;
using Xunit;

namespace NexaEmulator.Tests
{
    /// <summary>값 칸의 계산식 {=…}과 시각 {now}.</summary>
    public class ValueExpressionTests
    {
        private static TagCatalog Catalog() => TagCatalog.Load(TestSupport.Sample("EQ01_PLC_MAP.xml"), null, "EQ01_PLC");

        private static string Run(string text)
        {
            var device = new PlcDevice("EQ01_PLC", IPAddress.Loopback, 0, Catalog());
            device.WriteItem("LOT_START_REQ", "QTY", "24");
            device.WriteItem("LOT_START_REQ", "LOT_ID", "LOT-0007");
            var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["n"] = "5", ["port"] = "START", ["name"] = "a{b}" };
            return ValueTemplate.Expand(text, device, variables);
        }

        [Theory]
        [InlineData("{=1 + 2 * 3}", "7")]
        [InlineData("{=(1 + 2) * 3 - -1}", "10")]
        [InlineData("{=10 / 4}", "2.5")]
        [InlineData("{=1 / 3}", "0.3333333333")]
        [InlineData("{=-1 % 10}", "9")]
        [InlineData("{=LOT_START_REQ.QTY * 2 + $n}", "53")]
        [InlineData("{=LOT_START_REQ.QTY-1}", "23")]
        [InlineData("{=[LOT_START_REQ.QTY] / 2}", "12")]
        [InlineData("{=LOT_{$port}_REQ.QTY + 1}", "25")]
        [InlineData("수량 {=$n * 2}개, {LOT_START_REQ.QTY+1}", "수량 10개, 25")]
        [InlineData("{=if($n > 3, 'NG', 'OK')}", "NG")]
        [InlineData("{=if(and($n >= 1, $n <= 4), 1, 0)}", "0")]
        [InlineData("{=if($n = 5, 1, 1 / 0)}", "1")]
        [InlineData("{=or($n = 1, not(0))}", "1")]
        [InlineData("{=min(max($n, 7), 100)}", "7")]
        [InlineData("{=round(2.45, 1)} {=floor(-1.5)} {=ceil(1.2)} {=abs(-3)}", "2.5 -2 2 3")]
        [InlineData("{='LOT-' & pad($n, 4)}", "LOT-0005")]
        [InlineData("{=left(LOT_START_REQ.LOT_ID, 3)}{=right(LOT_START_REQ.LOT_ID, 2)}{=mid(LOT_START_REQ.LOT_ID, 4, 2)}", "LOT07-0")]
        [InlineData("{=mid(LOT_START_REQ.LOT_ID, 5, 4) + 1}", "8")]
        [InlineData("{=replace(LOT_START_REQ.LOT_ID, 'LOT', 'BOX')}{=len('abc')}{=upper('a')}{=lower('B')}{=trim(' c ')}", "BOX-00073Abc")]
        [InlineData("{=hex(255)} {=hex(10, 4)} {=dec('FF')}", "FF 000A 255")]
        [InlineData("{=bit(5, 0)}{=bit(5, 1)} {=setbit(0, 3, 1)} {=setbit(15, 0, 0)}", "10 8 14")]
        [InlineData("{='}'}{{=1}}", "}{=1}")]
        [InlineData("{=$name & '!'}", "a{b}!")]
        public void Expressions_give_their_value(string text, string expected) => Assert.Equal(expected, Run(text));

        [Theory]
        [InlineData("{=}", "값이 빠짐")]
        [InlineData("{=1 +}", "값이 빠짐")]
        [InlineData("{=(1 + 2}", "닫는 ')' 없음")]
        [InlineData("{=1 2}", "'2'를 읽지 못함")]
        [InlineData("{=foo(1)}", "함수 'foo' 없음")]
        [InlineData("{=if(1, 2)}", "3개 필요")]
        [InlineData("{=1 / 0}", "0으로 나눌 수 없음")]
        [InlineData("{='a' * 2}", "값 'a'이 수가 아니라")]
        [InlineData("{=9999999999999999999999999999 * 10}", "너무 큼")]
        public void Wrong_expressions_say_why(string text, string expected) =>
            Assert.Contains(expected, Assert.Throws<FormatException>(() => Run(text)).Message);

        [Fact]
        public void Deep_parentheses_are_refused() =>
            Assert.Contains("너무 깊음", Assert.Throws<FormatException>(() => Run("{=" + new string('(', 5000) + "1}")).Message);

        [Fact]
        public void Now_is_the_time()
        {
            Assert.InRange(DateTime.ParseExact(Run("{now}"), "yyyyMMddHHmmss", null), DateTime.Now.AddSeconds(-10), DateTime.Now.AddSeconds(1));
            Assert.Equal(10, Run("{now:yyyy-MM-dd}").Length);
            Assert.Equal(4, Run("{=now('yyyy')}").Length);
        }

        [Fact]
        public void Names_in_expressions_are_checked_and_renamed()
        {
            Assert.Empty(ValueTemplate.Find("값", "{=LOT_START_REQ.QTY + $n}", Catalog()));
            Assert.Contains("QTTY", Assert.Single(ValueTemplate.Find("값", "{=LOT_START_REQ.QTTY + 1}", Catalog())).ToString());
            var renamed = ValueTemplate.Rewrite("{=A.X + $A + max(A.X, B.X) & 'A.X'}", (tag, item) => (tag == "A" ? "EQ-1" : tag, item));
            Assert.Equal("{=[EQ-1.X] + $A + max([EQ-1.X], B.X) & 'A.X'}", renamed);
        }

        [Fact]
        public void Commas_inside_expressions_do_not_split_block_values()
        {
            Assert.Equal(new[] { "1", "{=max(1, 2)}", "{{", "}}" }, ValueTemplate.SplitValues("1,{=max(1, 2)},{{,}}"));
            Assert.Equal(new[] { "{=if(1, ',', '}')}", "" }, ValueTemplate.SplitValues("{=if(1, ',', '}')},"));
        }

        [Theory]
        [InlineData("LOT_START_REQ", "QTY")]
        [InlineData("", "")]
        public void Every_menu_function_can_be_read(string tag, string item)
        {
            var functions = ValueFunction.For(tag, item);
            Assert.Equal(functions.Count, functions.Select(f => f.Name).Distinct().Count());
            foreach (var function in functions) Assert.Empty(ValueTemplate.Find("값", function.Text, Catalog()));
        }
    }
}
