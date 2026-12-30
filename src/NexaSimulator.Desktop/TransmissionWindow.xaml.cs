using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using NexaOps.Common.Wpf;
using NexaSimulator.Desktop.ViewModels;
using NexaSimulator.Secs;
using NexaOps.Common;

namespace NexaSimulator.Desktop
{
    public partial class TransmissionWindow : Window
    {
        private readonly IReadOnlyList<TransmissionRecord> _rows;

        public void PreviewOnly()
        {
            Title = "전송값 미리보기";
            Hint.Text = "미리보기만, 전송 안 함. 실제로 보낼 때 시각과 임의 값은 새로 생성.";
            Proceed.Visibility = Visibility.Collapsed;
        }

        public TransmissionWindow(IReadOnlyList<TransmissionRecord> rows, string? plan = null)
        {
            InitializeComponent();
            DesignTheme.Follow(this);
            SourceInitialized += (s, e) => ScreenFit.Apply(this);
            if (string.IsNullOrWhiteSpace(plan)) plan = null;
            _rows = rows;
            Title = plan == null ? "전송 이력 · " + rows.Count + "건" : "전송 전 확인";
            Summary.Text = plan ?? ("응답 일치 " + rows.Count(r => r.Compared == ReplyComparison.Same) + "건 · 다름 " +
                rows.Count(r => r.Compared == ReplyComparison.Different) + "건 · 비교 불가 " + rows.Count(r => r.Compared != ReplyComparison.Same && r.Compared != ReplyComparison.Different) + "건");
            GridRows.ItemsSource = rows;
            GridRows.SelectedIndex = 0;
            Proceed.Visibility = plan == null ? Visibility.Collapsed : Visibility.Visible;
            Export.Visibility = plan == null ? Visibility.Visible : Visibility.Collapsed;
            Hint.Text = plan == null ? "창을 연 때까지의 이력. 이후 이력은 창을 다시 열면 표시. 보고서에 주소와 메시지 본문 포함 가능." : "줄마다 실제 전송값 확인 필요. 오류가 나면 남은 요청 중지.";
        }

        private void OnProceed(object sender, RoutedEventArgs e) => DialogResult = true;
        private void OnClose(object sender, RoutedEventArgs e) => Close();

        private void OnExport(object sender, RoutedEventArgs e)
        {
            var dialog = new SaveFileDialog { Filter = "HTML 보고서|*.html", FileName = "SECS-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".html" };
            if (dialog.ShowDialog(this) != true) return;
            try
            {
                File.WriteAllText(dialog.FileName, TransmissionRecord.Report(_rows));
                Hint.Text = "보고서 저장됨: " + dialog.FileName;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Hint.Text = "보고서를 저장하지 못함. " + ErrorText.Of(ex); }
        }
    }
}
