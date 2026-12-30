using NexaOps.Common;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaGEM.Abstractions;
using NexaSimulator.Scenarios;
using NexaSimulator.Secs;

namespace NexaSimulator.Desktop
{
    /// <summary>
    /// 답을 들어야 하는 물음의 글과 단추. 단추에는 "예/아니요" 대신 하는 일을 적는다.
    /// Esc와 닫기 단추는 늘 취소다. 지우기처럼 잃는 것이 있는 물음은 Enter도 취소다(<see cref="DialogQuestion.IsDestructive"/>).
    /// </summary>
    public static class Questions
    {
        /// <summary>지울 메시지의 이름을 이만큼만 적는다. 나머지는 개수로 적는다.</summary>
        private const int NamedMessages = 5;

        /// <summary>저장 안 한 시나리오의 이름을 이만큼만 적는다.</summary>
        private const int NamedScenarios = 10;

        /// <summary>고치던 SMD를 두고 다른 것을 열거나 닫을 때.</summary>
        public static DialogQuestion SaveSmd(string name) => Save("저장 안 한 변경 있음", "'" + name + "'의 변경. 저장하지 않으면 사라짐.");

        /// <summary>고치던 시나리오를 두고 폴더를 바꾸거나 닫을 때.</summary>
        public static DialogQuestion SaveScenarios(IReadOnlyCollection<string> names) =>
            Save("저장 안 한 시나리오 " + names.Count + "개", Lines(names.Take(NamedScenarios).Concat(
                names.Count > NamedScenarios ? new[] { "외 " + (names.Count - NamedScenarios) + "개" } : new string[0]).ToArray()) + "\n저장하지 않으면 변경이 사라짐.");

        /// <summary>
        /// 메시지를 보내기 전. 이 PC 밖의 상대에게 보낼 때와, 답이 없던 요청을 다시 보낼 때 묻는다. 잘못 누른 Enter로 나가지 않게 Enter는 취소다.
        /// </summary>
        public static DialogQuestion Send(string what, SecsPeer peer, SecsSessionSettings settings, Item? body, bool unanswered) =>
            Lose(what + (unanswered ? " 다시 보내기" : " 보내기"), Lines(
                "상대: " + (settings.Role == EquipmentRole.Host ? "장비" : "호스트") + " · " + peer.Address + (peer.IsThisPc ? " (이 PC)" : string.Empty) +
                    " · Device ID " + settings.DeviceId.ToString(CultureInfo.InvariantCulture),
                unanswered ? "같은 요청에 답 없었음. 상대가 이미 처리했으면 같은 동작이 두 번 실행될 수 있음." : null,
                string.Empty,
                body is null ? "본문 없음" : Short(SmlText.Write(body))), unanswered ? "다시 보내기" : "보내기");

        /// <summary>시나리오가 이 PC 밖의 상대에게 처음 보내기 전. 연결을 중지할 때까지 한 번만 묻는다.</summary>
        public static DialogQuestion ScenarioOutside(SecsPeer peer, SecsSessionSettings settings, string first) =>
            Lose("이 PC 밖으로 시나리오 보내기", Lines(
                "상대: " + (settings.Role == EquipmentRole.Host ? "장비" : "호스트") + " · " + peer.Address +
                    " · Device ID " + settings.DeviceId.ToString(CultureInfo.InvariantCulture),
                "첫 메시지: " + first,
                string.Empty,
                "실제 설비면 움직일 수 있음. 허용하면 연결을 중지할 때까지 묻지 않고 보냄. 취소하면 시나리오 모두 중지."), "보내기 허용");

        /// <summary>물음에 보일 본문의 줄 수와 한 줄의 글자 수.</summary>
        private const int BodyLines = 12, BodyWidth = 80;

        private static string Short(string body)
        {
            var lines = body.Replace("\r", string.Empty).TrimEnd('\n').Split('\n');
            var shown = lines.Take(BodyLines).Select(line => line.Length > BodyWidth ? line.Substring(0, BodyWidth) + "…" : line);
            return string.Join("\n", shown) + (lines.Length > BodyLines ? "\n… 외 " + (lines.Length - BodyLines) + "줄" : string.Empty);
        }

        /// <summary>메시지를 지울 때.</summary>
        public static DialogQuestion DeleteMessages(IReadOnlyList<SmdMessage> messages) => messages.Count == 1
            ? Lose("'" + messages[0].Name + "'(" + messages[0].SxFy + ") 삭제", null, "삭제")
            : Lose("메시지 " + messages.Count + "개 삭제", string.Join(", ", messages.Take(NamedMessages).Select(m => m.Name)) +
                (messages.Count > NamedMessages ? " 외 " + (messages.Count - NamedMessages) + "개" : string.Empty), "삭제");

        /// <summary>시나리오를 지울 때. 무엇이 함께 멈추고 없어지는지 적는다.</summary>
        public static DialogQuestion DeleteScenario(string name, string? path, bool isRunning) =>
            Lose("시나리오 '" + name + "' 삭제", Lines(
                isRunning ? "진행 중인 실행 정지." : null,
                path is null ? null : "파일도 함께 삭제, 복원 불가: " + Path.GetFileName(path)), "삭제");

        /// <summary>연 뒤에 다른 곳에서 바뀐 시나리오 파일에 저장할 때.</summary>
        public static DialogQuestion OverwriteScenario(string path) =>
            Lose("다른 곳에서 바뀐 파일", Path.GetFileName(path) + "\n연 뒤에 바뀐 내용은 저장하면 지워짐.", "덮어쓰기");

        /// <summary>주석이 있는 시나리오 파일에 저장할 때.</summary>
        public static DialogQuestion SaveWithoutComments(string path) =>
            Lose("저장하면 주석 없어짐", Path.GetFileName(path) + "\n이 파일의 주석(#)은 저장하면 지워짐.", "저장");

        /// <summary>로그 전체로 SMD와 시나리오를 만들 때.</summary>
        public static DialogQuestion MakeSimulation(string preview) =>
            Do("전체 로그로 시뮬레이터 만들기", preview + "\n\n현재 SMD를 교체하고 세션별로 요청을 순서대로 구성.\n자동 저장, 연결, 실행은 안 함.", "만들기", VisualTone.Warning);

        /// <summary>
        /// 결과를 모르는 전송이 남았는데 다시 보내려 할 때. 사람이 상대 쪽을 직접 확인하기 전에는 보내지 않는다.
        /// </summary>
        public static DialogQuestion ReplayAfterUnknown(ReplayReceipt pending) =>
            Lose("결과를 모르는 전송 있음", Lines(
                "S" + pending.Stream + "F" + pending.Function + " · " + pending.Endpoint,
                "상태 " + pending.State + " · SB=" + (pending.SystemBytes is uint bytes ? "0x" + bytes.ToString("X8") : "없음"),
                "보낸 시각(UTC) " + pending.CreatedUtc.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                "전송 번호 " + pending.Id,
                string.Empty,
                "장비나 호스트에서 이 메시지의 처리 여부 확인 필요. 동작을 시킨 메시지면 실제 완료도 확인.",
                "확인하지 않고 다시 보내면 같은 동작이 두 번 실행될 수 있음."), "확인함, 다시 전송");

        /// <summary>고친 값이 있는데 자동 저장본을 열 때.</summary>
        public static DialogQuestion OpenDraft() => Lose("마지막 자동 저장본 열기", "지금 고친 값은 사라짐.", "열기");

        /// <summary>고친 값이 있는데 다른 로그를 열 때.</summary>
        public static DialogQuestion OpenOtherLog() => Lose("다른 로그 열기", "지금 로그에서 고친 값은 사라짐.", "열기");

        /// <summary>고친 값을 모두 되돌릴 때.</summary>
        public static DialogQuestion ResetAll() => Lose("모든 수정값 되돌리기", "모든 요청의 고친 값을 로그의 원래 값으로 되돌림.", "되돌리기");

        /// <summary>한 항목의 값을 다른 요청에도 넣을 때.</summary>
        public static DialogQuestion ApplyToOthers(string sxfy, string field, string value, int targets, int excluded) =>
            Do("다른 요청에도 적용", sxfy + "  " + field + " → " + value + "\n적용 " + targets + "건 · 제외 " + excluded + "건", "적용", VisualTone.Info);

        /// <summary>고른 로그로 시나리오를 만들 때.</summary>
        public static DialogQuestion MakeScenario(int sent, int received, int excluded, string excludedText, int redefined) =>
            Do("시나리오 만들기", Lines(
                "송신 " + sent + "건 · 수신 대기 " + received + "건을 로그 순서대로 추가.",
                excluded == 0 ? null : "제외 " + excluded + "건: " + excludedText,
                "응답은 따로 단계가 되지 않고 요청 단계에 연결. 없는 메시지는 SMD에 추가.",
                redefined == 0 ? null : "SMD 정의와 형식이 다른 송신 " + redefined + "건은 로그의 본문으로 새 정의 추가.",
                "변수는 지금 편집한 값 사용, 반복 설정은 제외."), "만들기", VisualTone.Info);

        /// <summary>처리하지 못한 예외. 글은 Ctrl+C로 복사된다.</summary>
        public static DialogQuestion Crash(Exception error) => new DialogQuestion("처리하지 못한 오류", ErrorText.Of(error) + "\n\n" + error)
        {
            Tone = VisualTone.Danger,
            AcceptText = "닫기",
            CancelText = null,
        };

        private static DialogQuestion Save(string title, string detail) => new DialogQuestion(title, detail)
        {
            Tone = VisualTone.Warning,
            AcceptText = "저장",
            AlternativeText = "저장 안 함",
            CancelText = "취소",
        };

        private static DialogQuestion Do(string title, string detail, string accept, VisualTone tone) => new DialogQuestion(title, detail)
        {
            Tone = tone,
            AcceptText = accept,
            CancelText = "취소",
        };

        private static DialogQuestion Lose(string title, string? detail, string accept) => new DialogQuestion(title, string.IsNullOrEmpty(detail) ? null : detail)
        {
            Tone = VisualTone.Warning,
            AcceptText = accept,
            CancelText = "취소",
            IsDestructive = true,
        };

        private static string Lines(params string?[] lines) => string.Join("\n", lines.Where(line => line != null));
    }
}
