using System.IO;
using System.Linq;
using Microsoft.Win32;
using System;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using NexaTestBench.Core;

namespace NexaTestBench.Desktop
{
    internal sealed class ProcessLibraryDialog : Window
    {
        readonly StackPanel rows = new();
        readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6,14,6,14) };
        readonly Button accept = new() { Content = "프로젝트 설정으로", IsDefault = true, Padding = new Thickness(14,7,14,7) };
        int serial;
        public string Request { get; private set; } = "";

        public ProcessLibraryDialog()
        {
            BenchTheme.Apply(this, false);
            SourceInitialized += (_,__) => { if (Owner != null) BenchTheme.Apply(this, BenchTheme.IsDark(Owner)); };
            Title = "공정 라이브러리 · 모의 TCP";
            Width = 910;
            Height = 480;
            MinWidth = 540;
            MinHeight = 340;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            SetResourceReference(BackgroundProperty, "Nx.Window");
            SetResourceReference(ForegroundProperty, "Nx.Text");
            var root = new DockPanel { Margin = new Thickness(20) };
            Content = root;
            var bar = new WrapPanel();
            DockPanel.SetDock(bar, Dock.Top);
            root.Children.Add(bar);
            foreach (LabelTemplate type in Enum.GetValues(typeof(LabelTemplate)))
            {
                var button = new Button { Content = "+  " + LabelProject.Title(type), Margin = new Thickness(4), Padding = new Thickness(10,6,10,6) };
                button.Click += (_,__) => Add(type);
                bar.Children.Add(button);
            }
            var import = new Button { Content = "가져오기", Margin = new Thickness(4), Padding = new Thickness(10,6,10,6) };
            var export = new Button { Content = "선택 내보내기", Margin = new Thickness(4), Padding = new Thickness(10,6,10,6),
                ToolTip = "템플릿 및 버전만 저장합니다. 이름, 신호, 주소, 포트는 제외합니다." };
            import.Click += (_,__) => ImportPackage();
            export.Click += (_,__) => ExportPackage();
            bar.Children.Add(import);
            bar.Children.Add(export);
            var bottom = new DockPanel();
            DockPanel.SetDock(bottom, Dock.Bottom);
            root.Children.Add(bottom);
            DockPanel.SetDock(accept, Dock.Right);
            accept.Click += (_,__) => { ValidateRows(); if (accept.IsEnabled) DialogResult = true; };
            bottom.Children.Add(accept);
            bottom.Children.Add(status);
            root.Children.Add(new ScrollViewer { Content = rows, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto });
            Add(LabelTemplate.Combined);
        }

        void ImportPackage()
        {
            var picker = new OpenFileDialog { Filter = "공정 템플릿 (*.json)|*.json" };
            if (picker.ShowDialog(this) != true) return;
            try
            {
                if (new FileInfo(picker.FileName).Length > 65536) throw new ArgumentException("패키지가 너무 큽니다.");
                var types = ProcessLibrary.ReadPackage(File.ReadAllText(picker.FileName));
                var summary = string.Join(Environment.NewLine, types.GroupBy(t => t).Select(g => LabelProject.Title(g.Key) + " × " + g.Count()));
                var choice = MessageBox.Show(this, summary + "\n\n이름과 신호, 포트는 새로 지정합니다.\n예 — 현재 목록에 추가\n아니요 — 현재 목록 교체",
                    "공정 가져오기 · v" + ProcessLibrary.Version, MessageBoxButton.YesNoCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
                if (choice != MessageBoxResult.Yes && choice != MessageBoxResult.No) return;
                if (choice == MessageBoxResult.No) { rows.Children.Clear(); serial = 0; }
                if (rows.Children.Count + types.Count > 16) throw new ArgumentException("기존 장비 포함 최대 16개까지 추가할 수 있습니다.");
                foreach (var type in types) Add(type);
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, "가져오기 실패"); }
        }

        void ExportPackage()
        {
            try
            {
                var selected = new JsonArray();
                foreach (StackPanel row in rows.Children)
                    if (row.Children.OfType<CheckBox>().Single().IsChecked == true)
                        selected.Add(((JsonObject)row.Tag).DeepClone());
                if (selected.Count == 0) throw new ArgumentException("내보낼 장비를 선택하세요.");
                var package = ProcessLibrary.Package(ProcessLibrary.Prepare(selected.ToJsonString()));
                var picker = new SaveFileDialog { FileName = "templates.json", Filter = "공정 템플릿 (*.json)|*.json", OverwritePrompt = true };
                if (picker.ShowDialog(this) == true)
                    File.WriteAllText(picker.FileName, System.Text.Json.JsonSerializer.Serialize(package));
            }
            catch (Exception e) { MessageBox.Show(this, e.Message, "내보내기 실패"); }
        }
        void Add(LabelTemplate type)
        {
            if (rows.Children.Count >= 16) return;
            int n = ++serial;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4,12,4,4) };
            var data = new JsonObject { ["template"] = type.ToString().ToLowerInvariant(), ["version"] = ProcessLibrary.Version, ["runner"] = ProcessLibrary.Runner };
            row.Tag = data;
            void Field(string key, string title, string value, bool port = false)
            {
                var box = new TextBox { Width = port ? 98 : 134, Padding = new Thickness(5) };
                var group = new StackPanel { Margin = new Thickness(0,0,8,0) };
                group.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0,0,0,4) });
                group.Children.Add(box);
                row.Children.Add(group);
                box.TextChanged += (_,__) =>
                {
                    if (port) data[key] = int.TryParse(box.Text, out int p) ? p : 0;
                    else data[key] = box.Text;
                    ValidateRows();
                };
                box.Text = value;
            }
            Field("name", type + " · 이름", "Cell" + n);
            Field("tag", "신호 태그", "Ready" + n);
            Field("address", "PLC 주소", "M" + n);
            if (type != LabelTemplate.Printer) Field("readerPort", "리더 포트", (10300+n).ToString(), true);
            if (type != LabelTemplate.Cognex) Field("printerPort", "프린터 포트", (9100+n).ToString(), true);
            row.Children.Add(new CheckBox { Content = "내보내기", IsChecked = true, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(4,0,12,6) });
            var remove = new Button { Content = "삭제", VerticalAlignment = VerticalAlignment.Bottom, Padding = new Thickness(8,4,8,4) };
            remove.Click += (_,__) => { rows.Children.Remove(row); ValidateRows(); };
            row.Children.Add(remove);
            rows.Children.Add(row);
            ValidateRows();
        }

        void ValidateRows()
        {
            accept.IsEnabled = false;
            var array = new JsonArray();
            foreach (StackPanel row in rows.Children) array.Add(((JsonObject)row.Tag).DeepClone());
            Request = array.ToJsonString();
            try
            {
                var items = ProcessLibrary.Prepare(Request);
                status.Text = $"v{ProcessLibrary.Version}   ·   독립 프로필 {items.Count}/16   ·   127.0.0.1 모의 통신 전용";
                accept.IsEnabled = true;
            }
            catch (ArgumentException e) { status.Text = array.Count == 0 ? "위에서 장비를 추가하세요." : e.Message; }
        }
    }
}
