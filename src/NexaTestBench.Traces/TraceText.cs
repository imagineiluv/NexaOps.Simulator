using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace NexaTestBench.Traces
{
    /// <summary>비교 결과를 화면, 보고서, 명령줄에 같은 말로 적는다.</summary>
    public static class TraceText
    {
        /// <summary>읽지 못한 것 하나. 경로가 길어도 사유가 먼저 보이게 파일 이름과 사유를 앞에, 전체 경로를 뒤에 적는다.</summary>
        /// <param name="problem">"경로: 사유"나 "경로:줄: 사유". 이 모양이 아니면 그대로 적는다.</param>
        internal static string Unread(string side, string problem)
        {
            int cut = problem.IndexOf(": ", StringComparison.Ordinal);
            if (cut <= 0) return $"{side} 로그 읽지 못함. {problem}";
            (string place, string reason) = (problem[..cut], problem[(cut + 2)..].TrimEnd('.'));
            string name = PathTools.FileName(place);
            return name.Length == 0 || name == place ? $"{side} 로그 읽지 못함. {place}: {reason}." : $"{side} 로그 읽지 못함. {name}: {reason}. 경로 {place}";
        }

        public static string NameOf(DifferenceKind kind) => kind switch
        {
            DifferenceKind.Missing => "빠짐",
            DifferenceKind.Extra => "더 옴",
            DifferenceKind.Value => "값 다름",
            DifferenceKind.Number => "번호 다름",
            DifferenceKind.Order => "순서 바뀜",
            DifferenceKind.NoReply => "답 없음",
            DifferenceKind.ExtraReply => "답이 더 옴",
            DifferenceKind.Slow => "느려짐",
            DifferenceKind.Gone => "주기 메시지 없음",
            _ => "확인 못 함",
        };

        public static string NameOf(TraceVerdict verdict) => verdict switch
        {
            TraceVerdict.Same => "OK",
            TraceVerdict.Caution => "주의",
            TraceVerdict.Different => "NG",
            TraceVerdict.Accepted => "넘김",
            _ => "확인 못 함",
        };

        public static string Seconds(TimeSpan time) => $"{time.TotalSeconds.ToString(Math.Abs(time.TotalSeconds) < 10 ? "0.00" : "0.0", CultureInfo.InvariantCulture)}초";

        /// <summary>보낸 쪽. 시험 대상의 잘못인지 시험 조건이 달랐던 것인지 여기서 갈리므로 늘 적는다.</summary>
        public static string SenderOf(TraceEvent one) => one.FromTarget ? $"시험 대상 {one.SenderName}" : one.SenderName;
    }
}
