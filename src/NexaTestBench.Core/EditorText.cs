using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>프로필 파일의 항목 이름을 화면의 칸 이름으로 바꾼다. 검사가 적은 말도 같은 이름으로 바꾼다.</summary>
    public static partial class EditorText
    {
        private static readonly Dictionary<string, string> Names = new()
        {
            ["nativePlcBindings"] = "PLC MAP 단일 참조",
            ["secsMatch"] = "SECS 수신 검사 방식", ["secsValues"] = "반복 외 고정값 검사", ["secsNative"] = "선택 SMD 검증 정의",
            ["plcItems"] = "PLC 데이터 항목", ["plcItem"] = "PLC 데이터 항목", ["plcValue"] = "PLC 데이터 값",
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

        /// <summary>쓰는 자리에 따라 뜻이 달라지거나, 검사의 말에는 나오지 않는 이름.</summary>
        private static readonly Dictionary<string, string> Labels = new()
        {
            ["profile/note"] = "설명", ["profile/version"] = "버전", ["profile/equipment"] = "설비 이름", ["profile/signalNote"] = "신호 옆에 보일 안내",
            ["profile/safetyOn"] = "실제 설비에 보내기 직전마다 ON인지 확인할 신호", ["profile/signalsOn"] = "테스터가 PLC를 대신할 때 처음부터 켜 둘 신호",
            ["profile/flowSourceRevision"] = "변환 원본의 버전", ["profile/flowSourceStepCount"] = "변환 원본의 단계 수", ["profile/flowOccurrences"] = "변환 원본과 단계의 짝",
            ["participants/sub"] = "이름 아래에 보일 말", ["modes/note"] = "설명",
            ["links/kind"] = "통신 종류", ["links/kindName"] = "화면에 보일 통신 이름", ["links/note"] = "설명", ["links/signals"] = "신호를 주고받는 연결", ["links/ready"] = "연결됐을 때 보일 말",
            ["links/nativeDefinition"] = "MAP/SMD 파일 이름 (프로필과 같은 폴더)", ["links/address"] = "주소와 포트", ["signals/address"] = "PLC 주소",
            ["messages/kind"] = "메시지 형식", ["messages/vary"] = "시험마다 값이 바뀌는 칸", ["messages/renew"] = "보낼 때마다 새 번호를 붙일 칸",
            ["messages/key"] = "다른 메시지와 구별할 칸", ["messages/body"] = "본문의 구조", ["messages/answer"] = "저절로 답할 값",
            ["scenarios/group"] = "묶음", ["scenarios/fresh"] = "시작할 때 연결을 끊고 새로 연결", ["scenarios/replay"] = "로그 재생",
            ["scenarios/logSince"] = "재생한 로그의 시작 시각", ["scenarios/logUntil"] = "재생한 로그의 끝 시각", ["scenarios/modes"] = "쓰는 시험 방식",
            ["steps/t"] = "시각(초)", ["steps/modes"] = "쓰는 시험 방식", ["steps/both"] = "양쪽이 함께 하는 일", ["steps/reply"] = "앞 단계에 대한 답", ["steps/on"] = "켜거나 끄기",
            ["steps/wait"] = "사람이 할 일을 기다리는 단계", ["steps/off"] = "켠 신호를 모두 끄는 단계", ["steps/tone"] = "예상 결과", ["steps/src"] = "근거", ["steps/srcNote"] = "근거 설명",
            ["steps/early"] = "앞 단계보다 먼저 와도 정상", ["steps/skip"] = "계획 SKIP", ["steps/frame"] = "전문의 내용", ["steps/json"] = "메시지의 내용",
        };

        /// <summary>화면에 보일 칸 이름. 모르는 항목이면 파일에 적힌 이름 그대로다.</summary>
        /// <param name="list">어느 목록의 항목인지. 프로필 전체의 것이면 null.</param>
        /// <param name="step">시나리오가 아니라 그 안의 단계인지.</param>
        public static string LabelOf(DraftList? list, bool step, string name)
        {
            if (name is null) throw new ArgumentNullException(nameof(name));
            string page = step ? "steps" : list switch
            {
                null => "profile", DraftList.Participants => "participants", DraftList.Modes => "modes", DraftList.Links => "links",
                DraftList.Signals => "signals", DraftList.Messages => "messages", _ => "scenarios",
            };
            return Labels.GetValueOrDefault($"{page}/{name}") ?? Names.GetValueOrDefault(name) ?? name;
        }

        /// <summary>파일에 적는 모양을 알려 주는 말과, 화면에서 할 일.</summary>
        private static readonly (string File, string Screen)[] Phrases =
        new (string File, string Screen)[] {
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
        };

        /// <summary>고칠 것을 칸 아래에 적을 말.</summary>
        public static string Of(DraftProblem problem)
        {
            if (problem is null) throw new ArgumentNullException(nameof(problem));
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
        private static readonly Regex WordPattern = new(@"(?<![(\w])([A-Za-z]+)(은|는|을|를|이|가|과|와)?(?![A-Za-z0-9_)])", RegexOptions.CultureInvariant);

        private static Regex Word() => WordPattern;
    }
}
