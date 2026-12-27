using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using Microsoft.Win32;
using NexaSimulator.Desktop.ViewModels;

namespace NexaSimulator.Desktop
{
    public partial class TransmissionWindow : Window
    {
        private readonly IReadOnlyList<TransmissionRecord> _rows;

        public void PreviewOnly()
        {
            Title = Heading.Text = "전송값 미리보기";
            Hint.Text = "미리보기에서는 송신하지 않습니다. 실제 전송 시 시각과 임의 값은 다시 생성됩니다.";
            Proceed.Visibility = Visibility.Collapsed;
        }

        public TransmissionWindow(IReadOnlyList<TransmissionRecord> rows, string? plan = null)
        {
            InitializeComponent();
            if (string.IsNullOrWhiteSpace(plan)) plan = null;
            _rows = rows;
            Title = Heading.Text = plan == null ? "전송 이력  ·  " + rows.Count + "건" : "전송 전 확인";
            Summary.Text = plan ?? ("응답 일치 " + rows.Count(r => r.Comparison == "일치") + "건  ·  다름 " +
                rows.Count(r => r.Comparison == "다름") + "건  ·  비교 불가 " + rows.Count(r => r.Comparison != "일치" && r.Comparison != "다름") + "건");
            GridRows.ItemsSource = rows;
            GridRows.SelectedIndex = 0;
            Proceed.Visibility = plan == null ? Visibility.Collapsed : Visibility.Visible;
            Export.Visibility = plan == null ? Visibility.Visible : Visibility.Collapsed;
            Hint.Text = plan == null ? "현재 이력 스냅샷입니다. 다시 열면 영속 이력을 새로 확인합니다. 보고서에 주소와 메시지 본문이 포함될 수 있습니다." : "각 행의 실제 전송값을 확인하세요. 오류가 발생하면 남은 요청을 중지합니다.";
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
                Hint.Text = "저장 완료 · " + dialog.FileName;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Hint.Text = ex.Message; }
        }
    }
}
