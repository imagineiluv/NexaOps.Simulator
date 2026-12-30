using System.Globalization;
using NexaFramework.Design;
using NexaOps.Common;

namespace NexaOps.Common.Wpf
{
    /// <summary>알림 목록 한 줄.</summary>
    public sealed class NoticeRow
    {
        public NoticeRow(Notice notice)
        {
            Notice = notice;
            Tone = DesignTheme.ToneOf(notice.Level);
            Time = notice.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        }

        public Notice Notice { get; }

        public VisualTone Tone { get; }

        public string Time { get; }

        public string Title => Notice.Title;

        public string? Detail => Notice.Detail;

        public bool HasDetail => Notice.Detail != null;

        /// <summary>화면 읽기 프로그램이 읽는 글.</summary>
        public string SpokenText =>
            (Notice.Level == NoticeLevel.Error ? "오류, " : Notice.Level == NoticeLevel.Warning ? "경고, " : string.Empty) + Time + ", " + Title +
            (Detail is null ? string.Empty : ". " + Detail);
    }
}
