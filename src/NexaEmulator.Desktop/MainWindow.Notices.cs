using System;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NexaEmulator.Desktop.ViewModels;
using NexaEmulator.Runtime;
using NexaOps.Common;
using NexaOps.Common.Wpf;

namespace NexaEmulator.Desktop
{
    /// <summary>메인 창: 알림·기록·화면 갱신.</summary>
    public partial class MainWindow
    {
        /// <summary>상태 줄에 보이고 알림 목록에 남긴다(정보).</summary>
        private void SetStatus(string text) => Notify(NoticeLevel.Info, text);

        /// <summary>
        /// 알린다(메시지 상자 대신). 상태 줄에 보이고 알림 목록에 남는다. 성공·경고·오류는 창 위 알림 막대에도 띄운다.
        /// 경고·오류는 알림 목록을 열어 볼 때까지 상태 줄의 알림 배지에 센다.
        /// </summary>
        private void Notify(NoticeLevel level, string title, string? detail = null)
        {
            var notice = Notices.Add(level, title, detail);
            StatusText.Text = notice.Time.ToString("HH:mm:ss ", CultureInfo.InvariantCulture) + title;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty,
                level == NoticeLevel.Error ? "Nx.Danger" : level == NoticeLevel.Warning ? "Nx.Warning" : "Nx.TextMuted");
            if (notice.ShowsBar) NoticeBar.Show(DesignTheme.ToneOf(level), title, notice.Detail);
        }

        /// <summary>
        /// 에뮬레이터가 삼킨 예외(처리기 오류 등)를 통신 기록에 알림으로 남긴다.
        /// 알림에 어디에 저장됐는지 적으므로 기록 파일의 결과를 잠깐 기다린다. 그 안에 모르면 확인하지 못했다고 적는다.
        /// </summary>
        private async void OnEmulatorLog(object? sender, AppLogEventArgs e)
        {
            var saved = _logFiles?.WhenSaved(e);
            Post(() => InsertComm(CommRow.ForNotice("에뮬레이터", "오류 — " + e.Source + ": " + e.Message)));
            bool? inFile = null;
            if (saved != null)
            {
                await Task.WhenAny(saved, Task.Delay(ErrorNotice.SaveWait)).ConfigureAwait(false);
                inFile = saved.Status == TaskStatus.RanToCompletion && saved.Result;
            }

            Post(() => Notify(NoticeLevel.Error, "에뮬레이터 오류: " + e.Source, ErrorNotice.Detail(e, inFile)));
        }

        /// <summary>
        /// 다른 스레드(통신·워크플로우)에서 온 화면 갱신을 모아 한 번의 디스패처 작업으로 처리한다.
        /// 이벤트마다 디스패처에 올리면 간격 트리거나 클라이언트 쓰기가 몰릴 때 대기열이 쌓여 화면이 멈춘다.
        /// 몰리는 동안에는 입력·그리기가 먼저 돌고(Background 우선순위) 그동안 온 것을 한 번에 처리한다. 창을 닫은 뒤 온 것은 버린다.
        /// </summary>
        private void Post(Action update)
        {
            _posted.Enqueue(update);
            ScheduleFlush();
        }

        private void ScheduleFlush()
        {
            if (Interlocked.Exchange(ref _flushScheduled, 1) == 0) Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(FlushPosted));
        }

        private void FlushPosted()
        {
            Interlocked.Exchange(ref _flushScheduled, 0);
            var budget = MaxPostedPerFlush;
            try
            {
                while (budget-- > 0 && _posted.TryDequeue(out var update))
                {
                    if (!_closed) update();
                }
            }
            finally
            {
                // 다 못 했거나(한 번에 너무 많다) 갱신 하나가 예외를 냈으면 남은 것은 다음 차례에 한다.
                if (!_posted.IsEmpty) ScheduleFlush();
            }
        }
    }
}
