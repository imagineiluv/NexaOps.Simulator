using NexaOps.Common;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using NexaEmulator.Runtime;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;

namespace NexaEmulator.Desktop
{
    /// <summary>
    /// 답을 들어야 하는 물음의 글과 단추. 단추에는 "예/아니요" 대신 하는 일을 적는다.
    /// Esc와 닫기 단추는 늘 취소다. 지우기처럼 잃는 것이 있는 물음은 Enter도 취소다(<see cref="DialogQuestion.IsDestructive"/>).
    /// </summary>
    public static class Questions
    {
        /// <summary>설정 저장을 물을 때 보일 오류의 수. 나머지는 줄임표로 적는다.</summary>
        private const int ErrorLines = 6;

        /// <summary>편집하던 워크플로우를 두고 다른 것을 열거나 닫을 때.</summary>
        public static DialogQuestion SaveWorkflow(string name) => new DialogQuestion("저장 안 한 변경 있음", "'" + name + "'의 변경. 저장하지 않으면 사라짐.")
        {
            Tone = VisualTone.Warning,
            AcceptText = "저장",
            AlternativeText = "저장 안 함",
            CancelText = "취소",
        };

        /// <summary>저장하지 않은 워크플로우를 실행할 때. 엔진은 저장된 파일로 돈다.</summary>
        public static DialogQuestion SaveAndRun() => new DialogQuestion("저장 안 한 변경 있음", "실행은 저장된 내용으로 진행. 변경까지 실행하려면 먼저 저장.")
        {
            Tone = VisualTone.Warning,
            AcceptText = "저장하고 실행",
            AlternativeText = "저장 안 하고 실행",
            CancelText = "취소",
        };

        /// <summary>워크플로우를 지울 때. 무엇이 함께 멈추고 없어지는지 적는다.</summary>
        public static DialogQuestion DeleteWorkflow(string name, string path, bool isRunning, bool losesEdits)
        {
            var lines = new List<string>();
            if (isRunning) lines.Add("진행 중인 실행 정지.");
            if (losesEdits) lines.Add("저장 안 한 변경도 함께 삭제.");
            lines.Add("파일은 휴지통으로 이동(휴지통에서 복원 가능).");
            lines.Add(path);
            return new DialogQuestion("'" + name + "' 워크플로우 삭제", string.Join(Environment.NewLine, lines))
            {
                Tone = VisualTone.Warning,
                AcceptText = "삭제",
                CancelText = "취소",
                IsDestructive = true,
            };
        }

        /// <summary>
        /// 장치를 다시 띄우기 전에 잃는 것: 끊길 클라이언트 연결과 사라질 메모리 값(0이나 빈 글이 아닌 항목). 잃는 것이 없으면 물을 것이 없어 null.
        /// </summary>
        public static DialogQuestion? Restart(IEnumerable<PlcDevice> devices)
        {
            if (devices is null) throw new ArgumentNullException(nameof(devices));
            var running = devices.ToList();
            var clients = running.Sum(d => d.ConnectedClientCount);
            var values = running.Sum(d => d.Catalog.Blocks.Sum(b => b.Items.Count(i => HasValue(d.ReadItem(b, i)))));
            if (clients == 0 && values == 0) return null;
            var lines = new List<string>();
            if (clients > 0) lines.Add("클라이언트 연결 " + clients + "개 끊김.");
            if (values > 0)
            {
                lines.Add("메모리 값 " + values.ToString("N0", CultureInfo.InvariantCulture) + "개 사라짐. 설정에 있는 시작 값만 다시 씀.");
                lines.Add("남길 값은 태그 탭의 '상태 저장'으로 먼저 저장.");
            }

            return new DialogQuestion("장치 다시 시작", string.Join(Environment.NewLine, lines))
            {
                Tone = VisualTone.Warning,
                AcceptText = "다시 시작",
                CancelText = "취소",
                IsDestructive = true,
            };
        }

        private static bool HasValue(string value) =>
            value.Trim().Length > 0 && !(double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) && number == 0);

        /// <summary>오류가 남은 설정을 저장할 때.</summary>
        public static DialogQuestion SaveWithErrors(IReadOnlyCollection<string> errors)
        {
            var lines = errors.Take(ErrorLines).Select(error => "• " + error).ToList();
            if (errors.Count > ErrorLines) lines.Add("…");
            return new DialogQuestion("설정 오류 " + errors.Count + "개", string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine + "오류가 있는 장치는 시작 안 됨.")
            {
                Tone = VisualTone.Warning,
                AcceptText = "그래도 저장",
                CancelText = "취소",
                IsDestructive = true,
            };
        }

        /// <summary>주석이 있는 설정 파일에 저장할 때.</summary>
        public static DialogQuestion SaveWithoutComments() => new DialogQuestion("저장하면 주석 없어짐", "이 파일의 주석(#)은 저장할 때 빠짐.")
        {
            Tone = VisualTone.Warning,
            AcceptText = "저장",
            CancelText = "취소",
        };

        /// <summary>고치던 설정을 두고 다른 것을 열거나 닫을 때.</summary>
        public static DialogQuestion SaveSettings() => new DialogQuestion("저장 안 한 변경 있음", "저장하지 않으면 바꾼 설정이 사라짐.")
        {
            Tone = VisualTone.Warning,
            AcceptText = "저장",
            AlternativeText = "저장 안 함",
            CancelText = "취소",
        };

        /// <summary>처리하지 못한 예외. 글은 Ctrl+C로 복사된다.</summary>
        public static DialogQuestion Crash(Exception error) => new DialogQuestion("처리하지 못한 오류", ErrorText.Of(error) + "\n\n" + error)
        {
            Tone = VisualTone.Danger,
            AcceptText = "닫기",
            CancelText = null,
        };
    }
}
