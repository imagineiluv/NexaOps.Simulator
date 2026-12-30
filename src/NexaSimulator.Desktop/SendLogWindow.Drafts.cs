using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using System.Xml.Linq;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;
using NexaOps.Common;

namespace NexaSimulator.Desktop
{
    public partial class SendLogWindow
    {
        private readonly DispatcherTimer _autoSave = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        private bool _dirty;

        // 테스트, 화면 캡처는 사용자의 실제 편집본을 건드리지 않는다.
        public string? DraftPath { get; set; }

        private void InitDrafts()
        {
            DraftPath = _host.DraftFolder == null ? null : Path.Combine(_host.DraftFolder, "send-log.draft");
            RecoverButton.IsEnabled = File.Exists(DraftPath);
            _autoSave.Tick += (_, __) => SaveDraft();
        }

        private void QueueDraft()
        {
            if (_restoring || DraftPath == null) return;
            _dirty = true;
            _autoSave.Stop();
            _autoSave.Start();
        }

        public void SaveDraft()
        {
            _autoSave.Stop();
            if (!_dirty || DraftPath == null || _restoring) return;
            if (!HasChanges) { _dirty = false; DraftStatus.Text = ""; return; }
            try
            {
                var doc = new XElement("draft",
                    new XAttribute("writer", Input.Writer), new XAttribute("format", Input.ActiveFormat?.Name ?? LogFormat.Auto.Name),
                    new XAttribute("count", _rows.Count),
                    new XElement("source", Input.SourceTextValue ?? string.Concat(_rows.Select(r => r.Original.ToText()))),
                    new XElement("variables", _variables.Text));
                for (int i = 0; i < _rows.Count; i++)
                {
                    var row = _rows[i];
                    if (row.Changes == 0) continue;
                    doc.Add(new XElement("row", new XAttribute("index", i), new XAttribute("sf", row.SxFy),
                        row.Fields.Where(f => f.Modified).Select(f => new XElement("field",
                            new XAttribute("path", f.Path), new XAttribute("type", f.Type), new XAttribute("original", f.Original), f.Value))));
                }
                var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(doc.ToString(SaveOptions.DisableFormatting)),
                    null, DataProtectionScope.CurrentUser);
                Directory.CreateDirectory(Path.GetDirectoryName(DraftPath)!);
                var temp = DraftPath + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(temp, bytes);
                    if (File.Exists(DraftPath)) File.Replace(temp, DraftPath, null);
                    else File.Move(temp, DraftPath);
                }
                finally { if (File.Exists(temp)) File.Delete(temp); }
                _dirty = false;
                RecoverButton.IsEnabled = true;
                DraftStatus.Text = "수정값 저장됨";
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                ex is CryptographicException || ex is ArgumentException)
            { DraftStatus.Text = "자동 저장 실패"; DraftStatus.ToolTip = ErrorText.Of(ex); }
        }

        private void OnRecover(object sender, RoutedEventArgs e)
        {
            if (DraftPath == null || IsSending || _pending != null) return;
            if (HasChanges && !_host.Confirm(Questions.OpenDraft())) return;
            try { Recover(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is CryptographicException ||
                ex is FormatException || ex is System.Xml.XmlException || ex is ArgumentException || ex is InvalidOperationException)
            { DraftStatus.Text = "복구 실패"; DraftStatus.ToolTip = ErrorText.Of(ex); }
        }

        public void Recover()
        {
            if (DraftPath == null || IsSending || _pending != null) return;
            var doc = XElement.Parse(Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(DraftPath),
                null, DataProtectionScope.CurrentUser)), LoadOptions.PreserveWhitespace);
            var source = doc.Element("source")!.Value;
            var writer = (EquipmentRole)Enum.Parse(typeof(EquipmentRole), doc.Attribute("writer")!.Value);
            var format = Input.Formats.First(f => f.Name == doc.Attribute("format")!.Value);
            var entries = SecsLog.Read(source, format);
            if (entries.Count != (int)doc.Attribute("count")!) throw new FormatException("로그 형식이 바뀜.");
            var restored = entries.Select(en => new SendLogRow(en, _host.Smd, writer, _host.Role)).ToArray();
            foreach (var item in doc.Elements("row"))
            {
                var row = restored.ElementAt((int)item.Attribute("index")!);
                if (row.SxFy != item.Attribute("sf")!.Value) throw new FormatException("메시지 불일치");
                foreach (var f in item.Elements("field"))
                    if (!row.Fields.Any(field => field.Path == f.Attribute("path")!.Value && field.Type == f.Attribute("type")!.Value &&
                        field.Original == f.Attribute("original")!.Value)) throw new FormatException("항목 불일치");
            }
            _restoring = true;
            _autoSave.Stop();
            try
            {
                _dirty = false;
                Input.LoadEntries(entries, "복구한 로그", source, format, writer);
                VariablesBox.Text = doc.Element("variables")!.Value;
                foreach (var row in _rows) row.IsPicked = false;
                foreach (var item in doc.Elements("row"))
                {
                    var row = _rows[(int)item.Attribute("index")!];
                    Prepare(row);
                    foreach (var f in item.Elements("field"))
                        row.Fields.Single(field => field.Path == f.Attribute("path")!.Value).Value = f.Value;
                }
                RowGrid.SelectedItem = _rows.FirstOrDefault(r => r.Changes > 0);
                DraftStatus.Text = "복구 완료 · 재선택 필요";
            }
            finally { _restoring = false; }
        }
    }
}
