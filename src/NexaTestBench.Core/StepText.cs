using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Core
{
    /// <summary>단계를 화면에 적는 말.</summary>
    public static class StepText
    {
        /// <summary>메시지가 아닌 부분의 이름: 하는 일, 신호의 변화, 메시지의 뜻.</summary>
        public static string NameOf(Step step, Profile profile) =>
            step.Label ?? (step.PlcItem is not null ? $"{step.PlcItem} = {step.PlcValue}" : step.Signal is not null
                ? $"{step.Signal} {(step.On == true ? "ON" : "OFF")}"
                : $"{step.Message} {TitleOf(step, profile)}");

        /// <summary>메시지 이름 뒤에 적는 뜻과 덧붙일 말.</summary>
        public static string TitleOf(Step step, Profile profile) =>
            profile.Messages[step.Message!].Title + (step.Note is null ? string.Empty : $" · {step.Note}");

        public static string KindOf(Step step, StepKind kind, TestMode mode) => kind switch
        {
            StepKind.Auto => "테스터가 자동으로 판정",
            StepKind.Manual => "사람이 확인해 판정",
            StepKind.Send when step.Signal is not null || step.PlcItem is not null => "테스터가 신호를 바꿈 · 판정하지 않음",
            StepKind.Send when step.Message is not null => "테스터가 보냄 · 판정하지 않음",
            StepKind.Send or StepKind.Self => "테스터가 처리 · 판정하지 않음",
            StepKind.Wait => "기다림 · 판정하지 않음",
            _ => step.Do?.For(mode) is not null ? "작업을 기다림 · 판정하지 않음" : "흐름만 표시 · 판정하지 않음",
        };

        /// <summary>표의 좁은 칸에 적는 짧은 말.</summary>
        public static string ShortKindOf(StepKind kind) => kind switch
        {
            StepKind.Auto => "자동 판정",
            StepKind.Manual => "사람 판정",
            StepKind.Send => "송신",
            StepKind.Self => "처리",
            StepKind.Wait => "대기",
            _ => "표시만",
        };

        public static string Of(RunVerdict verdict) => verdict switch
        {
            RunVerdict.Pass => "OK",
            RunVerdict.Fail => "NG",
            RunVerdict.Stopped => "중단",
            _ => "확인 필요",
        };

        public static string SourceOf(Step step) => step.Source switch
        {
            null or "미정" => step.Source is null ? "미정" : "규격 확인 필요",
            "코드" => "프로그램 코드",
            "설정" => "현장 설정 예시값",
            "협의" => "협의 필요",
            "예시" => "작성 예시",
            string other => other,
        };

        /// <summary>아직 정하지 못한 규격인지 알려 준다.</summary>
        public static bool IsUndecided(Step step) => step.Source is "협의" or "미정";

        /// <summary>MQTT로 보내는 메시지의 전체 토픽. 다른 통신이면 null.</summary>
        public static string? TopicOf(Step step, Profile profile, TestMode mode) =>
            step.Message is not null && ScenarioPlan.LinksOf(profile, mode, step).FirstOrDefault() is { Kind: "mqtt" } link
                ? string.Join("/", new[] { link.Topic, profile.Messages[step.Message].Topic }.Where(part => part is not null))
                : null;
    }
}
