using System.Collections.Generic;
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

        public ProcessLibraryDialog() : this(null) { }

        public ProcessLibraryDialog(Profile? profile)
        {
            LoadSignals(profile);
            BenchTheme.Apply(this, false);
            SourceInitialized += (_,__) => { if (Owner != null) BenchTheme.Apply(this, BenchTheme.IsDark(Owner)); };
            Title = "공정 라이브러리 · 모의 TCP";
            Width = 960;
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
            var signals = new Button { Content="프로필 신호 불러오기", Margin=new Thickness(4), Padding=new Thickness(10,6,10,6) };
            signals.Click += (_,__) => BrowseSignals();
            bar.Children.Add(signals);
            bar.Children.Add(import);
            bar.Children.Add(export);
            var hint = new TextBlock { Text="프로필 신호를 선택하면 PLC 주소가 자동으로 연결됩니다.   ·   기본 신호는 주소를 직접 선택할 수 있습니다.", Margin=new Thickness(4,12,4,4), TextWrapping=TextWrapping.Wrap };
            DockPanel.SetDock(hint,Dock.Top);
            root.Children.Add(hint);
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

        void LoadSignals(Profile? profile)
        {
            if (profile?.Signals == null) return;
            var known = new HashSet<string>(mapped.Select(m => m.Tag),StringComparer.OrdinalIgnoreCase);
            foreach (var pair in profile.Signals)
            {
                if (mapped.Count == 4096) break;
                if (System.Text.RegularExpressions.Regex.IsMatch(pair.Key, @"\A[A-Za-z_][A-Za-z0-9_]{0,47}\z") &&
                    System.Text.RegularExpressions.Regex.IsMatch(pair.Value, @"\AM(0|[1-9][0-9]{0,4})\z") &&
                    int.Parse(pair.Value.Substring(1)) <= 65535 && known.Add(pair.Key))
                    mapped.Add(new Signal(pair.Key,pair.Value,pair.Key+" · "+pair.Value));
            }
        }

        void BrowseSignals()
        {
            var file = new OpenFileDialog { Filter="TestBench 프로필 (*.json)|*.json" };
            if (file.ShowDialog(this) != true) return;
            try
            {
                var profile = ProfileFile.Open(file.FileName).Profile ?? throw new ArgumentException("프로필 형식을 확인하세요.");
                int previous=mapped.Count;
                LoadSignals(profile);
                RefreshChoices();
                MessageBox.Show(this, $"새 신호 {mapped.Count-previous}개 · 전체 {mapped.Count}/4096개\nM0~M65535 신호만 지원합니다. 중복 태그는 기존 연결을 유지합니다.\n신호 태그 목록에서 선택하세요.", "프로필 신호");
            }
            catch (Exception e) { MessageBox.Show(this,e.Message,"프로필 신호를 읽지 못했습니다."); }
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
                if (choice == MessageBoxResult.No) { rows.Children.Clear(); refresh.Clear(); serial = 0; }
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
        sealed record Signal(string Tag, string? Address, string Label)
        {
            public override string ToString() => Label;
        }

        readonly List<Signal> mapped = new();
        readonly List<Action> refresh = new();
        bool updating;

        void RefreshChoices()
        {
            if (updating) return;
            updating = true;
            try { foreach (var update in refresh) update(); }
            finally { updating = false; }
            ValidateRows();
        }

        IEnumerable<JsonObject> Bindings => rows.Children.Cast<StackPanel>().Select(r => (JsonObject)r.Tag);

        internal void Add(LabelTemplate type)
        {
            if (rows.Children.Count >= 16) { status.Text = "장비는 최대 16개까지 추가할 수 있습니다."; return; }
            int n = ++serial;
            bool Available(string key, string value) => !Bindings.Any(b => string.Equals((string?)b[key], value, StringComparison.OrdinalIgnoreCase));
            while (!Available("name", "Cell"+n) || !Available("tag","Ready"+n)) n = ++serial;
            int First(int start, Func<int,bool> free) => Enumerable.Range(0,65535).Select(i => (start-1+i)%65535+1).First(free);
            bool PortFree(int p) => !Bindings.Any(b => (int?)b["readerPort"] == p || (int?)b["printerPort"] == p);
            int address = First(n, i => Available("address", "M"+i) && !mapped.Any(s => s.Address=="M"+i));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(4,12,4,4) };
            var data = new JsonObject { ["template"] = type.ToString().ToLowerInvariant(), ["version"] = ProcessLibrary.Version,
                ["runner"] = ProcessLibrary.Runner, ["name"]="Cell"+n, ["tag"]="Ready"+n, ["address"]="M"+address };
            row.Tag = data;
            void Field(string title, Control control)
            {
                var group = new StackPanel { Margin = new Thickness(0,0,8,0) };
                group.Children.Add(new TextBlock { Text = title, Margin = new Thickness(0,0,0,4) });
                group.Children.Add(control);
                row.Children.Add(group);
                System.Windows.Automation.AutomationProperties.SetName(control,title);
            }
            var name = new TextBox { Text="Cell"+n, MaxLength=60, Width=110, Padding=new Thickness(5) };
            name.TextChanged += (_,__) => { data["name"]=name.Text; ValidateRows(); };
            Field(type == LabelTemplate.Combined ? "통합 장비" : type == LabelTemplate.Printer ? "프린터" : "리더",name);
            var tag = new ComboBox { Width=190, MaxDropDownHeight=280 };
            VirtualizingPanel.SetIsVirtualizing(tag,true);
            tag.ItemsPanel=new ItemsPanelTemplate(new FrameworkElementFactory(typeof(VirtualizingStackPanel)));
            Field("신호 태그",tag);
            var plc = new Button { Width=100 };
            Field("PLC 주소",plc);
            void Number(Button button, string key, string title)
            {
                bool bit = key=="address";
                string prefix = bit ? "M" : "";
                button.Content = data[key]!.ToString()+"  ▾";
                button.Click += (_,__) =>
                {
                    var occupied = new HashSet<int>();
                    foreach (var b in Bindings)
                    {
                        if (bit && b != data) occupied.Add(int.Parse(b["address"]!.ToString().Substring(1)));
                        if (!bit)
                            foreach (var k in new[]{"readerPort","printerPort"})
                                if ((k != key || b != data) && (int?)b[k] is int used) occupied.Add(used);
                    }
                    if (bit) foreach (var m in mapped) occupied.Add(int.Parse(m.Address!.Substring(1)));
                    var current = int.Parse(data[key]!.ToString().Substring(prefix.Length));
                    var choice = PickNumber(this,title,prefix,current,occupied);
                    if (choice == null) return;
                    if (bit) data[key]="M"+choice.Value;
                    else data[key]=choice.Value;
                    button.Content=data[key]!.ToString()+"  ▾";
                    RefreshChoices();
                };
            }
            Number(plc,"address","PLC 주소");
            var defaults = new[] { new Signal("Ready"+n,null,"준비 · Ready"+n), new Signal("Busy"+n,null,"가동 · Busy"+n),
                new Signal("Done"+n,null,"완료 · Done"+n), new Signal("Error"+n,null,"오류 · Error"+n) };
            void Update()
            {
                bool Free(Signal s) => !Bindings.Any(b => b != data &&
                    (string.Equals((string?)b["tag"], s.Tag, StringComparison.OrdinalIgnoreCase) ||
                    (s.Address != null && (string?)b["address"] == s.Address)));
                var options = defaults.Concat(mapped).Where(Free).ToArray();
                var selected = tag.SelectedItem as Signal ?? defaults[0];
                tag.ItemsSource=options;
                tag.SelectedItem=selected;
                plc.IsEnabled=selected.Address==null;
                plc.Content=data["address"]!.ToString()+"  ▾";
            }
            tag.SelectionChanged += (_,__) =>
            {
                if (updating || tag.SelectedItem is not Signal s) return;
                data["tag"]=s.Tag;
                if (s.Address!=null) data["address"]=s.Address;
                else if (mapped.Any(m => m.Address==(string?)data["address"]))
                    data["address"]="M"+First(n,i => Available("address","M"+i) && !mapped.Any(m => m.Address=="M"+i));
                RefreshChoices();
            };
            void Port(string key,string title,int start)
            {
                var button = new Button { Width=94 };
                data[key]=First(start+n,PortFree);
                Number(button,key,title);
                Field(title,button);
            }
            if (type!=LabelTemplate.Printer) Port("readerPort","리더 포트",10300);
            if (type!=LabelTemplate.Cognex) Port("printerPort","프린터 포트",9100);
            row.Children.Add(new CheckBox { Content="내보내기", IsChecked=true, VerticalAlignment=VerticalAlignment.Bottom, Margin=new Thickness(4,0,12,6) });
            var remove = new Button { Content="삭제", VerticalAlignment=VerticalAlignment.Bottom, Padding=new Thickness(8,4,8,4) };
            remove.Click += (_,__) => { rows.Children.Remove(row); refresh.Remove(Update); RefreshChoices(); };
            row.Children.Add(remove);
            rows.Children.Add(row);
            refresh.Add(Update);
            RefreshChoices();
        }

        internal static int? PickNumber(Window owner,string title, string prefix, int current, HashSet<int> occupied)
        {
            var dialog = new Window { Owner=owner, Title=title+" 선택", Width=450, Height=435, ResizeMode=ResizeMode.NoResize,
                WindowStartupLocation=WindowStartupLocation.CenterOwner };
            BenchTheme.Apply(dialog,BenchTheme.IsDark(owner));
            dialog.SetResourceReference(BackgroundProperty,"Nx.Window");
            dialog.SetResourceReference(ForegroundProperty,"Nx.Text");
            var panel = new StackPanel { Margin=new Thickness(18) };
            dialog.Content=panel;
            panel.Children.Add(new TextBlock { Text="현재 "+prefix+current+"    ·    사용 중인 번호는 선택할 수 없습니다.", Margin=new Thickness(0,0,0,12) });
            var bar = new StackPanel { Orientation=Orientation.Horizontal };
            var previous = new Button { Content="◀", Width=44 };
            var ranges = new ComboBox { Width=164, Margin=new Thickness(8,0,8,0), MaxDropDownHeight=220 };
            var next = new Button { Content="▶", Width=44 };
            var blocks = new ComboBox { Width=108, Margin=new Thickness(8,0,0,0), MaxDropDownHeight=220 };
            bar.Children.Add(previous); bar.Children.Add(blocks); bar.Children.Add(ranges); bar.Children.Add(next); panel.Children.Add(bar);
            var grid = new System.Windows.Controls.Primitives.UniformGrid { Columns=4, Rows=6, Margin=new Thickness(0,12,0,0) };
            panel.Children.Add(grid);
            int? result=null;
            const int size=24;
            const int perBlock=50;
            int page=0;
            bool loading=false;
            blocks.ItemsSource=Enumerable.Range(0,65535/(size*perBlock)+1).Select(i => prefix+Math.Max(prefix==""?1:0,i*size*perBlock)+"~").ToArray();
            void Go(int index)
            {
                loading=true;
                page=index;
                int block=index/perBlock;
                blocks.SelectedIndex=block;
                ranges.ItemsSource=Enumerable.Range(block*perBlock,Math.Min(perBlock,65535/size+1-block*perBlock))
                    .Select(i => prefix+Math.Max(prefix==""?1:0,i*size)+" – "+prefix+Math.Min(65535,i*size+size-1)).ToArray();
                ranges.SelectedIndex=index%perBlock;
                loading=false;
                Draw();
            }
            blocks.SelectionChanged += (_,__) => { if (!loading && blocks.SelectedIndex>=0) Go(blocks.SelectedIndex*perBlock); };
            ranges.SelectionChanged += (_,__) =>
            {
                if (loading || ranges.SelectedIndex<0) return;
                page=blocks.SelectedIndex*perBlock+ranges.SelectedIndex;
                Draw();
            };
            void Draw()
            {
                previous.IsEnabled=page>0;
                next.IsEnabled=page<65535/size;
                grid.Children.Clear();
                foreach (int value in Enumerable.Range(page*size,size))
                {
                    var button = new Button { Content=prefix+value, Height=39, Margin=new Thickness(2),
                        FontWeight=value==current?FontWeights.Bold:FontWeights.Normal,
                        IsEnabled=value<=65535 && (prefix!="" || value>0) && !occupied.Contains(value) };
                    if (value>65535 || (value==0 && prefix=="")) button.Visibility=Visibility.Hidden;
                    button.Click += (_,__) => { result=value; dialog.DialogResult=true; };
                    grid.Children.Add(button);
                }
            }
            previous.Click += (_,__) => Go(page-1);
            next.Click += (_,__) => Go(page+1);
            Go(current/size);
            dialog.ShowDialog();
            return result;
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
