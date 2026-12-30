using System;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using NexaOps.Common;

namespace NexaOps.Common.Wpf
{
    /// <summary>상태 줄의 알림 단추와 지나간 알림 목록. 안 본 경고·오류 수를 배지로 보인다.</summary>
    public partial class NoticeCenter : UserControl
    {
        private readonly NoticeLog _log = new NoticeLog();
        private DateTime _closedAt;

        public NoticeCenter()
        {
            InitializeComponent();
            _log.Changed += (s, e) => ShowBadge();
        }

        /// <summary>목록을 지웠다. 창 위 알림 막대도 같이 닫는다.</summary>
        public event EventHandler? Cleared;

        /// <summary>남은 알림. 새 것이 앞이다.</summary>
        public NoticeLog Log => _log;

        /// <summary>알림을 목록에 남긴다.</summary>
        public Notice Add(NoticeLevel level, string title, string? detail = null)
        {
            var notice = _log.Add(level, title, detail);
            if (NoticePopup.IsOpen) ShowList();
            return notice;
        }

        /// <summary>목록을 연다. 안 본 수는 0이 된다.</summary>
        public void Open()
        {
            ShowList();
            NoticePopup.IsOpen = true;
            _log.MarkAllRead();
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (NoticeList.Items.Count > 0 && NoticeList.ItemContainerGenerator.ContainerFromIndex(0) is ListBoxItem first) first.Focus();
                else ClearNoticesButton.Focus();
            }), DispatcherPriority.Input);
        }

        private void ShowBadge()
        {
            var text = _log.BadgeText();
            NoticeBadge.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            NoticeBadgeText.Text = text;
            NoticeBadge.SetResourceReference(Border.BackgroundProperty, _log.UnreadErrors > 0 ? "Nx.Danger" : "Nx.Warning");
            AutomationProperties.SetName(NoticeButton, text.Length == 0 ? "알림 목록" : "알림 목록, 안 본 " + text);
        }

        private void ShowList()
        {
            var count = _log.Items.Count;
            NoticeList.ItemsSource = _log.Items.Select(n => new NoticeRow(n)).ToList();
            var problems = _log.Problems;
            NoticeCountText.Text = count == 0 ? string.Empty : count + "개" + (problems > 0 ? " · 경고·오류 " + problems + "개" : string.Empty);
            NoNoticeText.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
            NoticeList.Visibility = count == 0 ? Visibility.Collapsed : Visibility.Visible;
        }

        private void OnButton(object sender, RoutedEventArgs e)
        {
            // 열린 목록 밖(이 단추)을 누르면 목록이 먼저 닫힌다. 그 누름으로 다시 열지 않는다.
            if ((DateTime.UtcNow - _closedAt).TotalMilliseconds < 300) return;
            Open();
        }

        private void OnClear(object sender, RoutedEventArgs e)
        {
            _log.Clear();
            ShowList();
            Cleared?.Invoke(this, EventArgs.Empty);
            ClearNoticesButton.Focus();
        }

        private void OnPopupKey(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape) return;
            NoticePopup.IsOpen = false;
            NoticeButton.Focus();
            e.Handled = true;
        }

        private void OnPopupClosed(object? sender, EventArgs e)
        {
            _closedAt = DateTime.UtcNow;
            // 목록을 연 동안 온 경고·오류도 본 것으로 한다.
            _log.MarkAllRead();
        }
    }
}
