using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using NexaFramework.Design.Wpf;
using NexaOps.Common.Wpf;
using NexaSimulator.Secs;
using NexaOps.Common;

namespace NexaSimulator.Desktop
{
    public partial class LogFormatWindow : Window
    {
        private readonly IReadOnlyList<LogFormat> _known;
        public LogFormat? Result { get; private set; }
        public string SampleText => Sample.Text;

        public LogFormatWindow(string text, IReadOnlyList<LogFormat> known)
        {
            InitializeComponent();
            DesignTheme.Follow(this);
            SourceInitialized += (s, e) => ScreenFit.Apply(this);
            _known = known;
            Sample.Text = text.Substring(0, Math.Min(text.Length, 64000));
            OnGuess(this, new RoutedEventArgs());
        }

        private void OnGuess(object sender, RoutedEventArgs e)
        {
            var vendor = Regex.IsMatch(Sample.Text, @"Stream\s*[:=]\s*\d+\s+Function", RegexOptions.IgnoreCase);
            var guess = SecsLog.Detect(Sample.Text, _known).Format;
            HeaderRule.Text = vendor && guess == LogFormat.Auto
                ? @"(?:\[(?<time>[\d:. -]+)\]\s*)?(?<dir>\S+)\s+Stream\s*[:=]\s*(?<s>\d+)\s+Function\s*[:=]\s*(?<f>\d+)(?:\s+Wbit=(?:(?<w>1)|0))?(?:\s+TxID=(?<sb>\w+))?"
                : guess.Header;
            Tx.Text = vendor && guess == LogFormat.Auto ? @"^(EQ|TX|SEND)" : guess.Sent ?? "";
            Rx.Text = vendor && guess == LogFormat.Auto ? @"^(HOST|RX|RECV)" : guess.Received ?? "";
            Prefix.Text = vendor && guess == LogFormat.Auto ? @"^\[[\d:. -]+\]" : guess.BodyPrefix ?? "";
            Hex.IsChecked = vendor && guess == LogFormat.Auto ? false : guess.SystemBytesHex;
            Preview();
        }

        private void OnPreview(object sender, RoutedEventArgs e) => Preview();

        private LogFormat? Preview()
        {
            PreviewText.Clear();
            try
            {
                var name = FormatName.Text.Trim();
                var format = LogFormat.Parse(new LogFormat(name.Length == 0 ? "미리보기" : name,
                    HeaderRule.Text, Tx.Text, Rx.Text, Prefix.Text.Length == 0 ? null : Prefix.Text, Hex.IsChecked == true).ToJson());
                if (string.IsNullOrWhiteSpace(Tx.Text) || string.IsNullOrWhiteSpace(Rx.Text) ||
                    string.Equals(Tx.Text.Trim(), Rx.Text.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    Say("송신 패턴과 수신 패턴이 비었거나 같음. 서로 다르게 입력.", isError: true);
                    return null;
                }
                var entries = SecsLog.Read(Sample.Text, format);
                var bad = entries.Count(r => r.Problem != null || r.Direction == LogDirection.Unknown || r.Notes.Count != 0);
                Say("인식 " + entries.Count + "건 · 본문 또는 방향 확인 필요 " + bad + "건", entries.Count == 0 || bad != 0);
                PreviewText.Text = string.Join("\n", entries.Take(60).Select(r => r.DirectionText + "  " + r.SxFy +
                    "  SB " + r.SystemBytesText + "  " + (r.Problem ?? (r.Body == null ? "본문 없음" : SmlText.WriteLine(r.Body.Item)))));
                if (entries.Count == 0 || bad != 0) return null;
                return format;
            }
            catch (Exception ex) when (ex is FormatException || ex is RegexMatchTimeoutException || ex is ArgumentException)
            { Say(ErrorText.Of(ex), isError: true); return null; }
        }

        private void OnSave(object sender, RoutedEventArgs e)
        {
            var format = Preview();
            if (format == null) { Status.Text = "저장 안 됨. " + Status.Text + " 시작 규칙과 송수신 패턴 확인 필요."; return; }
            if (FormatName.Text.Trim().Length == 0) { Say("저장 안 됨. 형식 이름 입력 필요.", isError: true); FormatName.Focus(); return; }
            if (_known.Any(f => f.Name.Equals(format.Name, StringComparison.OrdinalIgnoreCase)))
            { Say("저장 안 됨. 이미 있는 이름이라 다른 이름 필요.", isError: true); FormatName.Focus(); return; }
            try
            {
                var folder = SecsCommands.DefaultFormatFolders()[0];
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "format-" + Guid.NewGuid().ToString("N") + ".json"), format.ToJson());
                Result = format;
                DialogResult = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Say("저장하지 못함. " + ErrorText.Of(ex), isError: true); }
        }

        private void Say(string text, bool isError)
        {
            Status.Text = text;
            Status.SetResourceReference(TextBlock.ForegroundProperty, isError ? ThemeKeys.DangerText : ThemeKeys.MutedText);
        }
    }
}
