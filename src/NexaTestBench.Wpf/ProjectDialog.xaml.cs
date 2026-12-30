using Microsoft.Win32;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NexaTestBench.Wpf;

internal partial class ProjectDialog : Window
{
    private readonly ProjectLibrary library;
    private readonly string home;
    private CancellationTokenSource? scan;
    private IReadOnlyList<ProjectEntry> entries = [];
    private sealed record Row(ProjectEntry Entry)
    {
        public string Label => (Entry.Pinned ? "★  " : "") + Entry.Project.Name;
        public string Date => Entry.Opened?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "등록됨";
    }

    internal BenchProject? Choice { get; private set; }

    internal ProjectDialog(string home, string samples, BenchViewModel? source = null)
    {
        this.home = home;
        library = new(home);
        InitializeComponent();
        BenchTheme.Apply(this, false);
        Closed += (_, _) => scan?.Cancel();
        Loaded += (_, _) => Query.Focus();
        if (Directory.Exists(samples))
            foreach (var path in ProfileFile.BundledPaths(samples))
            {
                if (ProfileFile.Open(path).Profile is not { } profile) continue;
                QuickButton(profile.Name, () => Create([path]));
            }
        QuickButton("프로필 파일로 시작", () =>
        {
            var picker = new OpenFileDialog { Filter = "프로필 (*.json)|*.json" };
            if (picker.ShowDialog(this) == true) Create([picker.FileName]);
        });
        if (source?.Profile != null)
            QuickButton("현재 구성 복제", () => Create(source.Profiles.Select(p => p.Path), source.DataFolder));
        Try(Refresh);
    }

    private void QuickButton(string text, Action run)
    {
        var button = new ButtonWidget { Content = text };
        button.Click += (_, _) => Try(run);
        Quick.Children.Add(button);
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException
            or System.Text.Json.JsonException or ArgumentException or NotSupportedException)
        {
            Status.Text = e.Message;
        }
    }

    private void Refresh()
    {
        entries = library.List();
        Automatic.IsChecked = library.AutoOpen;
        var last = library.LastOpened();
        ResumeButton.IsEnabled = last != null;
        ResumeButton.ToolTip = last?.Name;
        Filter(null, null);
    }

    private void Filter(object? sender, TextChangedEventArgs? args)
    {
        if (Recent == null) return;
        var term = Query.Text.Trim();
        Recent.ItemsSource = entries.Where(x => (x.Project.Name + " " + x.Project.Folder)
            .Contains(term, StringComparison.OrdinalIgnoreCase)).Select(x => new Row(x)).ToArray();
        Recent.SelectedIndex = Recent.Items.Count > 0 ? 0 : -1;
        Status.Text = Recent.Items.Count == 0 ? "프로젝트를 새로 만들거나 폴더에서 찾아보세요." : $"{Recent.Items.Count}개 프로젝트";
    }

    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected(sender, e);
        if (e.Key is Key.Up or Key.Down && Recent.Items.Count > 0)
        {
            Recent.SelectedIndex = Math.Clamp(Recent.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Recent.Items.Count - 1);
            Recent.ScrollIntoView(Recent.SelectedItem);
            e.Handled = true;
        }
    }

    private void ListKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected(sender, e);
    }

    private void DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Recent, e.OriginalSource as DependencyObject) is ListBoxItem)
            OpenSelected(sender, e);
    }

    private void Selected(Action<ProjectEntry> action)
    {
        if (Recent.SelectedItem is Row r) Try(() => action(r.Entry));
        else Status.Text = "프로젝트를 선택하세요.";
    }

    private void Choose(BenchProject? project)
    {
        Choice = project;
        DialogResult = true;
    }

    private void Resume(object sender, RoutedEventArgs e) => Try(() =>
    {
        if (library.LastOpened() is { } last) Choose(library.Resolve(last));
    });

    private void SetAuto(object sender, RoutedEventArgs e) => Try(() => library.AutoOpen = Automatic.IsChecked == true);

    private void Legacy(object sender, RoutedEventArgs e) => Choose(null);
    private void OpenSelected(object sender, RoutedEventArgs e) => Selected(x =>
    {
        var project = BenchProject.Open(x.Project.Folder);
        if (project.Id != x.Project.Id) throw new InvalidDataException("등록된 프로젝트와 다릅니다.");
        Choose(project);
    });

    private void Pin(object sender, RoutedEventArgs e) => Selected(x =>
    {
        library.Register(x.Project, pinned: !x.Pinned);
        Refresh();
    });

    private void Remove(object sender, RoutedEventArgs e) => Selected(x =>
    {
        library.Remove(x.Project.Id);
        Refresh();
    });

    private void ShowFolder(object sender, RoutedEventArgs e) => Selected(x =>
    {
        if (!Directory.Exists(x.Project.Folder)) throw new DirectoryNotFoundException("폴더의 위치를 다시 지정하세요.");
        Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { x.Project.Folder } });
    });

    private void Browse(object sender, RoutedEventArgs e) => Try(() =>
    {
        var picker = new OpenFileDialog { Filter = "NexaTestBench|project.nexabench" };
        if (picker.ShowDialog(this) != true) return;
        var project = BenchProject.Open(Path.GetDirectoryName(picker.FileName)!);
        library.Register(project);
        Choose(project);
    });

    private void Relocate(object sender, RoutedEventArgs e) => Selected(x =>
    {
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) != true) return;
        var next = BenchProject.Open(picker.FolderName);
        if (next.Id != x.Project.Id) throw new InvalidDataException("다른 프로젝트입니다.");
        if (MessageBox.Show(this, x.Project.Folder + "\n→ " + next.Folder, "위치 다시 지정", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        library.Register(next, relocate: true);
        Refresh();
    });

    private async void Discover(object sender, RoutedEventArgs e)
    {
        if (scan != null) { scan.Cancel(); return; }
        var picker = new OpenFolderDialog();
        if (picker.ShowDialog(this) != true) return;
        var folder = picker.FolderName;
        using var stopping = new CancellationTokenSource();
        scan = stopping;
        FindButton.Content = "검색 취소";
        Status.Text = "하위 폴더 검색 중…";
        try
        {
            var results = await Task.Run(() =>
            {
                var found = new List<string>();
                var options = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint };
                foreach (var file in Directory.EnumerateFiles(folder, BenchProject.Manifest, options))
                {
                    if (stopping.IsCancellationRequested) break;
                    found.Add(Path.GetDirectoryName(file)!);
                }
                return found;
            });
            if (stopping.IsCancellationRequested) { Status.Text = "검색 취소됨"; return; }
            foreach (var path in results)
            {
                if (stopping.IsCancellationRequested) return;
                if (entries.Any(x => string.Equals(x.Project.Folder, path, StringComparison.OrdinalIgnoreCase))) continue;
                var answer = MessageBox.Show(this, path + "\n목록에 추가할까요?", "프로젝트 발견", MessageBoxButton.YesNoCancel);
                if (answer == MessageBoxResult.Cancel) break;
                if (answer == MessageBoxResult.Yes) Try(() => { library.Register(BenchProject.Open(path)); Refresh(); });
            }
            if (results.Count == 0) Status.Text = "프로젝트 파일을 찾지 못했습니다.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status.Text = ex.Message; }
        finally { scan = null; FindButton.Content = "폴더에서 찾기"; }
    }

    private void Rename(object sender, RoutedEventArgs e) => Selected(x =>
    {
        if (AskName(x.Project.Name, null, false) is not { } input) return;
        library.Register(x.Project.Rename(input.Name));
        Refresh();
    });

    private void Create(IEnumerable<string> paths, string? source = null)
    {
        string? links = source == null ? null : Path.Combine(source, "links.json");
        var input = AskName("", Path.Combine(home, "Projects"), File.Exists(links));
        if (input == null) return;
        var project = BenchProject.Create(input.Value.Parent, input.Value.Name, paths, input.Value.Copy ? links : null);
        Choose(project);
    }

    private (string Name, string Parent, bool Copy)? AskName(string original, string? parent, bool hasLinks)
    {
        var prompt = new Window { Title = parent == null ? "이름 변경" : "새 프로젝트", Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 480, SizeToContent = SizeToContent.Height };
        var panel = new StackPanel { Margin = new Thickness(20) };
        var name = new TextBox { Text = original, Margin = new Thickness(0, 6, 0, 12) };
        var location = new TextBox { Text = parent ?? "" };
        var copy = new CheckBox { Content = "연결 주소도 복사", Margin = new Thickness(0, 8, 0, 0) };
        panel.Children.Add(new TextBlock { Text = "프로젝트 이름" });
        panel.Children.Add(name);
        if (parent != null)
        {
            panel.Children.Add(new TextBlock { Text = "저장할 상위 폴더" });
            panel.Children.Add(location);
        }
        if (hasLinks) panel.Children.Add(copy);
        var ok = new Button { Content = parent == null ? "변경" : "만들기", IsDefault = true, Margin = new Thickness(0, 14, 0, 0), Padding = new Thickness(8) };
        ok.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(name.Text) && (parent == null || Path.IsPathFullyQualified(location.Text))) prompt.DialogResult = true;
            else MessageBox.Show(prompt, "이름과 저장할 폴더의 전체 경로를 확인하세요.");
        };
        panel.Children.Add(ok);
        prompt.Content = panel;
        prompt.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return prompt.ShowDialog() == true ? (name.Text, location.Text, copy.IsChecked == true) : null;
    }
}
