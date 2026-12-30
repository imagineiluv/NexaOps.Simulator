using System;
using NexaOps.Common;

namespace NexaEmulator.Desktop.ViewModels
{
    /// <summary>에뮬레이터 오류 알림의 글: 오류와, 그 오류가 저장된 곳.</summary>
    public static class ErrorNotice
    {
        /// <summary>기록 파일에 남았는지 기다리는 시간. 디스크가 막혀도 알림은 떠야 한다.</summary>
        public static readonly TimeSpan SaveWait = TimeSpan.FromSeconds(1);

        /// <param name="inFile">기록 파일에 남았으면 true, 못 남겼거나 확인하지 못했으면 false, 기록 파일을 쓰지 않으면 null.</param>
        public static string Detail(AppLogEventArgs error, bool? inFile)
        {
            if (error is null) throw new ArgumentNullException(nameof(error));
            var where = inFile == true ? "통신 기록과 기록 파일에도 저장됨"
                : inFile == false ? "통신 기록에만 저장됨. 기록 파일 저장은 확인 안 됨"
                : "통신 기록에만 저장됨. 기록 파일 없음";
            return (error.Exception is null ? error.Message : ErrorText.Of(error.Exception)) + Environment.NewLine + where;
        }
    }
}
