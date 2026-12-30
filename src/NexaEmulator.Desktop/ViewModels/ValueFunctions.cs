using System.Collections.Generic;
using System.Linq;

namespace NexaEmulator.Desktop.ViewModels
{
    /// <summary>함수 넣기 메뉴의 한 줄: 보이는 이름과 칸에 넣을 글.</summary>
    public sealed class ValueFunction
    {
        public ValueFunction(string group, string name, string text)
        {
            Group = group;
            Name = name;
            Text = text;
        }

        public string Group { get; }

        public string Name { get; }

        public string Text { get; }

        /// <summary>메뉴에 보일 것들. 예의 이름은 노드가 다루는 항목으로, 없으면 변수 <c>$count</c>로 적는다.</summary>
        public static IReadOnlyList<ValueFunction> For(string? tag, string? item)
        {
            var name = (tag ?? string.Empty).Trim();
            var part = (item ?? string.Empty).Trim();
            if (name.Length > 0 && part.Length > 0) name += "." + part;
            var r = name.Length == 0 ? "$count" : name.All(c => char.IsLetterOrDigit(c) || c == '_' || c == '.') && !char.IsDigit(name[0]) ? name : "[" + name + "]";
            return new[]
            {
                new ValueFunction("계산", "더하기·빼기", "{=" + r + " + 1}"),
                new ValueFunction("계산", "곱하기·나누기", "{=" + r + " * 2}"),
                new ValueFunction("계산", "나머지", "{=" + r + " % 10}"),
                new ValueFunction("계산", "0~100 안으로 제한", "{=min(max(" + r + ", 0), 100)}"),
                new ValueFunction("계산", "반올림(소수 1자리)", "{=round(" + r + " / 3, 1)}"),
                new ValueFunction("조건", "조건에 따라 다른 값", "{=if(" + r + " > 0, 'OK', 'NG')}"),
                new ValueFunction("조건", "조건 여러 개", "{=if(and(" + r + " >= 1, " + r + " <= 10), 1, 0)}"),
                new ValueFunction("글자", "앞을 0으로 채우기", "{=pad(" + r + ", 4)}"),
                new ValueFunction("글자", "이어 붙이기", "{='LOT-' & " + r + "}"),
                new ValueFunction("글자", "앞 글자만", "{=left(" + r + ", 3)}"),
                new ValueFunction("글자", "가운데 글자만", "{=mid(" + r + ", 2, 3)}"),
                new ValueFunction("글자", "글자 바꾸기", "{=replace(" + r + ", 'A', 'B')}"),
                new ValueFunction("무작위", "무작위 수", "{=random(1, 100)}"),
                new ValueFunction("무작위", "목록에서 하나", "{=pick('A', 'B', 'C')}"),
                new ValueFunction("시각", "날짜와 시각", "{now}"),
                new ValueFunction("시각", "형식 지정", "{now:yyyy-MM-dd HH:mm:ss}"),
                new ValueFunction("비트·16진수", "비트 하나 읽기", "{=bit(" + r + ", 0)}"),
                new ValueFunction("비트·16진수", "비트 하나 켜기", "{=setbit(" + r + ", 0, 1)}"),
                new ValueFunction("비트·16진수", "16진수 글자(4자리)", "{=hex(" + r + ", 4)}"),
            };
        }
    }
}
