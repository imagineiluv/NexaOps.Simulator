using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Xml;
using NexaEmulator.Configuration;
using NexaEmulator.Desktop.Controls;
using NexaEmulator.Testing;
using NexaEmulator.Workflows;
using NexaFramework.Design;
using NexaFramework.Design.ViewModels;
using NexaOps.Common.Wpf;
using NexaFramework.Design.Wpf;
using NexaOps.Common;

namespace NexaEmulator.Desktop
{
    /// <summary>Local offline source editor. It never creates an emulator host, device, remote server or workflow runtime.
    /// A .workflow uses the original native canvas for graph preview and layout; properties/edges are edited in source.</summary>
    public sealed class OfflineTextEditorWindow : Window
    {
        private const int MaxBytes = 4 * 1024 * 1024;
        private readonly string _path;
        private readonly Encoding _encoding;
        private byte[] _original;
        private readonly TextBox _source;
        private readonly TextBlock _status;
        private WorkflowCanvas? _canvas;
        private TabItem? _graph;
        private bool _dirty;
        private bool _updatingGraph;
        public bool Saved { get; private set; }

        public OfflineTextEditorWindow(string path)
        {
            _path = Path.GetFullPath(path);
            if (!IsSupported(_path)) throw new ArgumentException("Only YAML, XML, JSON and .workflow files can be edited.");
            _original = ReadBounded(_path);
            string text;
            using (var memory = new MemoryStream(_original, false))
            using (var reader = new StreamReader(memory, new UTF8Encoding(false, true), true))
            { text = reader.ReadToEnd(); _encoding = reader.CurrentEncoding; }
            Title = "[오프라인] " + Path.GetFileName(_path);
            Width = 1050; Height = 730; MinWidth = 640; MinHeight = 450;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            var root = new DockPanel { Margin = new Thickness(12) };
            var header = new TextBlock { Text = _path + Environment.NewLine + "원본 편집 · 저장만 수행 (장치/워크플로우 실행 없음)", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
            DockPanel.SetDock(header, Dock.Top); root.Children.Add(header);
            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var save = new Button { Content = "검사 및 저장", MinWidth = 110, Margin = new Thickness(4) };
            var close = new Button { Content = "닫기", MinWidth = 72, Margin = new Thickness(4) };
            save.Click += (s, e) => TrySave(); close.Click += (s, e) => Close();
            footer.Children.Add(save); footer.Children.Add(close); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
            _status = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            DockPanel.SetDock(_status, Dock.Bottom); root.Children.Add(_status);
            _source = new TextBox { Text = text, AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Consolas"),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto };
            _source.SetResourceReference(Control.FontSizeProperty, "Nx.FontSubtitle");
            _source.TextChanged += (s, e) => { _dirty = true; if (!_updatingGraph && _canvas != null) _canvas.Model = null; };
            if (Path.GetExtension(_path).Equals(".workflow", StringComparison.OrdinalIgnoreCase))
            {
                var tabs = new TabControl();
                tabs.Items.Add(new TabItem { Header = "원본 (노드/연결/속성)", Content = _source });
                _canvas = new WorkflowCanvas();
                _canvas.NodeMoved += (s, e) =>
                {
                    if (_canvas.Model is WorkflowModel model)
                    {
                        _updatingGraph = true;
                        try { _source.Text = Encoding.UTF8.GetString(model.Snapshot()); }
                        finally { _updatingGraph = false; }
                    }
                };
                var preview = new DockPanel();
                var refresh = new Button { Content = "원본에서 그래프 읽기", Margin = new Thickness(4) };
                refresh.Click += (s, e) => RefreshGraph(); DockPanel.SetDock(refresh, Dock.Top); preview.Children.Add(refresh);
                preview.Children.Add(new ScrollViewer { Content = _canvas, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                _graph = new TabItem { Header = "그래프 (배치 편집)", Content = preview };
                tabs.Items.Add(_graph); tabs.SelectionChanged += (s, e) => { if (ReferenceEquals(tabs.SelectedItem, _graph) && _canvas.Model is null) RefreshGraph(); };
                root.Children.Add(tabs);
            }
            else root.Children.Add(_source);
            Content = root;
            DesignTheme.Follow(this);
            Closing += (s, e) =>
            {
                if (!_dirty) return;
                var answer = new WindowDialogs(this).Ask(Questions.SaveSettings());
                if (answer == DialogAnswer.Cancel || (answer == DialogAnswer.Accept && !TrySave())) e.Cancel = true;
            };
        }

        private static bool IsSupported(string path) => new[] { ".yaml", ".yml", ".xml", ".json", ".workflow" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        private static byte[] ReadBounded(string path)
        {
            if (new FileInfo(path).Length > MaxBytes) throw new InvalidDataException("File exceeds the 4 MiB offline editor limit.");
            byte[] bytes = File.ReadAllBytes(path);
            if (bytes.Length > MaxBytes) throw new InvalidDataException("File exceeds the 4 MiB offline editor limit.");
            return bytes;
        }

        /// <summary>Syntax/structure check only; no connection, workflow run, or device creation.</summary>
        public static void ValidateText(string path, string text)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".yaml": case ".yml":
                    if (Path.GetFileNameWithoutExtension(path).EndsWith(".expect", StringComparison.OrdinalIgnoreCase)) ExpectationFile.Parse(text);
                    else EmulatorSettings.Parse(text);
                    break;
                case ".xml":
                    using (var reader = XmlReader.Create(new StringReader(text), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null }))
                        while (reader.Read()) { }
                    break;
                case ".json": using (var document = JsonDocument.Parse(text)) { } break;
                case ".workflow":
                    var model = WorkflowModel.ParseText(text, Path.GetFileName(path));
                    var (_, errors) = model.Compile();
                    if (errors.Count > 0) throw new InvalidDataException(string.Join(Environment.NewLine, errors));
                    break;
                default: throw new ArgumentException("Unsupported offline file type.");
            }
        }

        private void RefreshGraph()
        {
            try { if (_canvas != null) _canvas.Model = WorkflowModel.ParseText(_source.Text, Path.GetFileName(_path)); _status.Text = "그래프 배치 가능. 속성 및 연결은 원본 탭에서 편집합니다."; }
            catch (Exception ex) { _status.Text = "그래프를 열 수 없습니다: " + ex.Message; }
        }

        private bool TrySave()
        {
            if (!_dirty) return true;
            try
            {
                if (_encoding.GetByteCount(_source.Text) + _encoding.GetPreamble().Length > MaxBytes) throw new InvalidDataException("File exceeds the 4 MiB offline editor limit.");
                ValidateText(_path, _source.Text);
                // Refuse to overwrite changes made by another editor since this file was opened.
                if (!ReadBounded(_path).SequenceEqual(_original)) throw new IOException("The file changed on disk. Close and reopen before saving.");
                AtomicFile.WriteAllText(_path, _source.Text, _encoding);
                _original = ReadBounded(_path); _dirty = false; Saved = true;
                _status.Text = "저장 완료 (실행하지 않음)"; return true;
            }
            catch (Exception ex) { _status.Text = "저장하지 못했습니다: " + ex.Message; return false; }
        }
    }
}