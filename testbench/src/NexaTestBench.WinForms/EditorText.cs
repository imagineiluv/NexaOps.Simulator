using System.Text.RegularExpressions;
using NexaTestBench.Core;

namespace NexaTestBench.WinForms;

/// <summary>검사가 파일의 항목 이름으로 적은 말을 화면의 칸 이름으로 바꾼다.</summary>
internal static partial class EditorText
{
    private static readonly Dictionary<string, string> Names = new()
    {
        ["id"] = "id", ["name"] = "이름", ["target"] = "시험 대상", ["hide"] = "숨길 참여자", ["caution"] = "확인 창의 제목",
        ["client"] = "접속하는 쪽", ["server"] = "접속을 받는 쪽", ["via"] = "중계 서버의 이름", ["topic"] = "토픽", ["address"] = "주소", ["options"] = "통신 설정",
        ["links"] = "연결 목록", ["signals"] = "신호 목록", ["messages"] = "메시지 목록", ["participants"] = "참여자 목록", ["modes"] = "시험 방식 목록", ["scenarios"] = "시나리오 목록",
        ["signalsOn"] = "처음부터 켜 둘 신호", ["safetyOn"] = "보내기 직전에 ON인지 볼 신호", ["title"] = "제목", ["fields"] = "본문 칸", ["replyFields"] = "답의 본문 칸", ["vary"] = "시험마다 바뀌는 칸", ["renew"] = "새 번호를 붙일 칸", ["key"] = "다른 메시지와 구별할 값", ["answer"] = "저절로 답하기",
        ["goal"] = "목적", ["prep"] = "먼저 할 일", ["wave"] = "신호 차트에 보일 신호", ["timers"] = "신호 차트의 구간", ["steps"] = "단계",
        ["from"] = "보내는 쪽", ["to"] = "받는 쪽", ["at"] = "하는 쪽", ["link"] = "쓸 연결", ["msg"] = "메시지", ["sig"] = "신호", ["label"] = "표시할 말", ["note"] = "덧붙일 말",
        ["text"] = "설명", ["expect"] = "판정 기준", ["ask"] = "확인할 질문", ["do"] = "할 일", ["check"] = "판정 방법", ["limit"] = "제한 시간", ["since"] = "재기 시작할 단계",
        ["secs"] = "SECS", ["json"] = "JSON", ["items"] = "메시지의 값",
        ["match"] = "프로그램에 맞출 설정", ["see"] = "테스터가 볼 것", ["early"] = "먼저 와도 되는 표시",
        ["wait"] = "기다림", ["off"] = "신호 모두 끄기", ["frame"] = "전문", ["body"] = "본문", ["result"] = "결과 코드", ["type"] = "종류", ["reason"] = "사유 코드",
    };

    /// <summary>파일에 적는 모양을 알려 주는 말과, 화면에서 할 일.</summary>
    private static readonly (string File, string Screen)[] Phrases =
    [
        ("신호를 주고받는 연결 하나에 \"signals\": true를 적으세요", "연결 하나에 신호를 주고받는 연결을 켜세요"),
        ("\"signals\": true를 연결 하나에만 적으세요", "연결 하나에만 신호를 주고받는 연결을 켜세요"),
        ("하나씩 끄려면 off 대신 sig와 \"on\": false를 적으세요", "하나씩 끄려면 하는 일을 신호를 켜거나 끄기로 바꾸세요"),
        ("off는 켜진 신호를", "켠 신호를 모두 끄기는 켜진 신호를"),
        ("off는 앞에서 켠 신호를 모두 끄는 at 단계에만 씁니다", "앞에서 켠 신호가 있을 때만 씁니다"),
        ("since는 앞 단계의 순번이어야 합니다. 첫 단계가 0입니다", "이 단계보다 앞의 단계를 고르세요"),
        ("자동으로 판정할 것을 see에 적으세요. 테스터가 볼 수 없으면 check에 manual을 적으세요", "테스터가 무엇을 볼지 정하지 않았습니다. 테스터가 볼 것에서 고르거나, 판정 방법을 사람이 확인으로 바꾸세요"),
        ("see에 볼 것을 적으세요. open, closed, on, off, read, count 가운데 하나입니다", "테스터가 볼 것을 하나 이상 고르세요"),
        ("see의 open과 closed에 같은 연결을 적을 수 없습니다", "연결됨과 끊김에 같은 연결을 고를 수 없습니다"),
        ("see의 on과 off에 같은 신호를 적을 수 없습니다", "켜짐과 꺼짐에 같은 신호를 고를 수 없습니다"),
        ("see의 count에는 frame이나 secs 메시지의 이름과 받은 횟수를 적으세요", "받은 횟수에는 TCP 전문이나 SECS 메시지의 이름과 횟수를 적으세요"),
        ("예: {\"RGET\": 1}", "예: RGET 1"),
        ("see의 count는 지켜볼 시간 for와 함께 적으세요. 예: {\"count\": {\"RGET\": 1}, \"for\": 5}", "받은 횟수를 지켜볼 시간을 0보다 큰 수로 적으세요"),
        ("신호를 see로 바꿀 수 없습니다. 바꿀 신호는 sig로 한 단계씩 적으세요", "신호를 여기서 바꿀 수 없습니다. 신호를 켜거나 끄는 단계로 하나씩 나누세요"),
        ("사람이 판정하려면 check에 manual을 적으세요", "사람이 판정하려면 판정 방법을 사람이 확인으로 바꾸세요"),
        ("check에 none을 적으세요", "판정 방법을 판정하지 않음으로 바꾸세요"),
        ("check에 none을 적거나", "판정 방법을 판정하지 않음으로 바꾸거나"),
        ("none을 적으세요", "판정 방법을 판정하지 않음으로 바꾸세요"),
        ("check를 auto로 적어", "판정 방법을 테스터가 판정으로 바꿔"),
        ("확인할 쪽의 at 단계로", "한쪽에서 하는 일로"),
        ("쓸 연결의 id를 link에 적으세요", "쓸 연결을 고르세요"),
        ("의 topic에 토픽을 적으세요", "의 토픽을 적으세요"),
        ("secs에는 본문의 구조를 body에 적으세요. 예: [\"MODULEID:A28\", \"MCMD:U1\"]", "본문의 구조를 적으세요"),
        ("answer를 지우세요", "저절로 답하기를 끄세요"),
        ("answer는 답인 메시지에만 적습니다", "저절로 답하기는 답인 메시지에서만 켭니다"),
        ("body에 같은 이름이", "본문의 구조에 같은 이름이"),
        ("json에 내용이 없습니다", "메시지의 내용을 적으세요"),
        ("신호가 wave에 없어 신호 차트에 보이지 않습니다", "시나리오의 신호 차트에 보일 신호에서 이 신호를 켜세요"),
    ];

    /// <summary>고칠 것을 칸 아래에 적을 말.</summary>
    public static string Of(DraftProblem problem)
    {
        string text = problem.Text;
        if (text.StartsWith("꼭 적어야 하는 항목이 없습니다", StringComparison.Ordinal) || text.Contains("항목이 비어 있습니다", StringComparison.Ordinal))
            return problem.Field is string field && Names.TryGetValue(field, out string? name) ? $"{Korean.Josa(name, "을", "를")} 적으세요." : "꼭 적어야 합니다.";
        if (text.StartsWith("판정할 기준을 expect에", StringComparison.Ordinal)) return "판정할 기준을 적으세요.";
        if (text.StartsWith("caution이 필요합니다", StringComparison.Ordinal)) return "실제 설비에 보내면 확인 창의 제목을 적으세요.";
        if (text.StartsWith("kind는 ", StringComparison.Ordinal)) return "통신 종류를 고르세요.";
        if (text.EndsWith("에 적은 값이 없습니다.", StringComparison.Ordinal)) return "시험 방식 하나 이상에 적거나, 시험 방식마다 다르게 적을 것에서 끄세요.";
        foreach ((string file, string screen) in Phrases) text = text.Replace(file, screen, StringComparison.Ordinal);
        return Word().Replace(text.Replace("시각 t", "시각", StringComparison.Ordinal), match =>
        {
            if (!Names.TryGetValue(match.Groups[1].Value, out string? label)) return match.Value;
            return match.Groups[2].Value switch
            {
                "은" or "는" => Korean.Josa(label, "은", "는"),
                "을" or "를" => Korean.Josa(label, "을", "를"),
                "이" or "가" => Korean.Josa(label, "이", "가"),
                "과" or "와" => Korean.Josa(label, "과", "와"),
                var rest => label + rest,
            };
        });
    }

    /// <summary>항목의 이름과 바로 뒤의 조사. 괄호 안에 적힌 값은 바꾸지 않는다.</summary>
    [GeneratedRegex(@"(?<![(\w])([A-Za-z]+)(은|는|을|를|이|가|과|와)?(?![A-Za-z0-9_)])", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
