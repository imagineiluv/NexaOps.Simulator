using System;
using System.Collections.Generic;
using System.Linq;
using NexaTestBench.Core;

namespace NexaTestBench.Runs
{
    /// <summary>NG와 중단에 붙는 표시 하나의 원인과 할 일.</summary>
    public sealed record Trouble(string Mark, string Cause, string Action);

    /// <summary>단계의 표시(<see cref="StepRecord.Mark"/>)마다 무엇을 보고 무엇을 할지 적은 도움말.</summary>
    public static class TroubleHelp
    {
        /// <summary>시험 대상의 잘못으로 세는 것.</summary>
        public static IReadOnlyList<Trouble> Fails { get; } = new Trouble[]
        {
            new("오지 않음", "제한 시간과 그 뒤 5초까지 메시지나 신호가 없음", "시험 대상의 실행과 시작 상태 확인. 통신 기록에서 대신 온 메시지 확인."),
            new("늦게 옴", "제한 시간을 넘긴 뒤 5초 안에 옴", "시험 대상이 늦은 사유 확인. 제한이 사양과 다르면 프로필의 시간 제한 수정."),
            new("내용 다름", "메시지는 왔지만 값이 프로필의 조건과 다름", "기대와 실제에서 다른 항목 확인. 사양과 비교해 시험 대상이나 프로필 수정."),
            new("순서 다름", "앞 단계보다 먼저 옴", "통신 기록의 시각 확인. 먼저 와도 되는 단계면 프로필에 표시."),
            new("신호 다름", "제한 시간까지 신호가 기대한 ON, OFF가 아님", "연결 화면의 지금 신호와 설비의 신호 주소 확인."),
            new("끊기지 않음", "제한 시간까지 시험 대상이 연결을 끊지 않음", "시험 대상의 종료와 연결 끊기 순서 확인."),
            new("읽지 않음", "제한 시간까지 시험 대상이 신호를 읽지 않음", "시험 대상의 PLC 주소와 읽는 간격 확인."),
            new("횟수 다름", "받은 횟수가 정한 횟수와 다름", "통신 기록에서 빠지거나 두 번 온 메시지 확인."),
            new("다름", "사람이 다름으로 판정", "판정할 때 적은 메모 확인."),
        };

        /// <summary>시험 대상의 NG로 세지 않는 것.</summary>
        public static IReadOnlyList<Trouble> Stops { get; } = new Trouble[]
        {
            new("접속 못 함", "시험 대상에 연결하지 못함", "시험 대상의 실행, 주소와 포트, 방화벽 확인."),
            new("연결 끊김", "시험하는 동안 연결이 끊김", "연결 기록의 사유와 네트워크 확인 뒤 다시 연결."),
            new("보내지 않음", "안전 신호가 OFF라 테스터가 명령을 보내지 않음", "설비의 안전 상태 확인. 안전 신호가 ON이 된 뒤 다시 시험."),
            new("안전 확인 못 함", "안전 신호를 읽지 못해 보내지 않음", "설비 PLC의 연결과 신호 주소 확인."),
            new("보내지 못함", "메시지 보내기 실패", "연결 상태와 프로필의 메시지 형식 확인."),
            new("쓰지 못함", "PLC에 신호 쓰기 실패", "PLC의 쓰기 허용과 신호 주소 확인."),
            new("아직 ON", "신호를 껐지만 다시 읽으니 ON", "같은 주소를 쓰는 다른 프로그램 확인. 남은 신호부터 끄기."),
            new("아직 OFF", "신호를 켰지만 다시 읽으니 OFF", "같은 주소를 쓰는 다른 프로그램 확인."),
            new("답이 늦음", "사람의 답이 제한 시간을 넘김", "할 일을 미리 준비한 뒤 다시 시험."),
            new("답할 사람 없음", "사람의 확인이 필요한 단계를 콘솔에서 시험함", "창에서 다시 시험."),
            new("오래 기다림", "제한 시간이 없는 단계를 콘솔에서 정한 시간까지 기다림", "시험 대상의 상태 확인. 콘솔에 적은 기다릴 시간 확인."),
            new("중지함", "사람이 시험 중지", "설비가 멈춘 상태인지 확인한 뒤 다시 시험."),
            new("중단", "테스터의 오류로 시험이 끝남", "결과에 적힌 사유 확인 뒤 다시 시험."),
            new("확인 못 함", "사람이 확인하지 못했거나 확인할 사람이 없음", "창에서 다시 시험하며 확인."),
        };

        /// <summary>표시의 원인과 할 일. 표시가 없거나 모르는 것이면 null.</summary>
        public static Trouble? Of(string? mark)
        {
            if (mark is null) return null;
            if (Fails.Concat(Stops).FirstOrDefault(trouble => trouble.Mark == mark) is Trouble known) return known;
            // "늦게 접속", "늦게 꺼짐"처럼 무엇이 늦었는지에 따라 말만 다르다.
            return mark.StartsWith("늦게 ", StringComparison.Ordinal) ? Fails.First(trouble => trouble.Mark == "늦게 옴") with { Mark = mark } : null;
        }

        /// <summary>시험이 OK로 끝나지 않은 단계의 원인과 할 일. 없으면 null.</summary>
        public static Trouble? Of(RunRecord? record) =>
            Of(record?.Steps.LastOrDefault(step => step.Result is StepResult.Fail or StepResult.Stopped or StepResult.Unchecked && step.Mark != "SKIP")?.Mark);
    }
}
