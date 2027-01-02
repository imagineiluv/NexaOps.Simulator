using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using NexaEmulator.Desktop;
using Microsoft.Win32;
using NexaFramework.Design.Wpf;
using NexaTestBench.Core;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NexaTestBench.Desktop {

internal partial class ProjectDialog : Window
{
    private readonly ProjectLibrary library;
    private readonly string home;
    private CancellationTokenSource? scan;
    private CancellationTokenSource? probing;
    private readonly Dictionary<Guid,ProjectProbe> probes=new();
    private string? filterMessage;
    private IReadOnlyList<ProjectEntry> entries = Array.Empty<ProjectEntry>();
    private sealed record Row(ProjectEntry Entry,ProjectProbe? Probe)
    {
        public string Label => (Entry.Pinned ? "★  " : "") + Entry.Project.Name;
        public string Detail => Probe==null?"확인 중":Probe.Profiles.Length>0?Probe.Profiles+" · "+Probe.Detail:Probe.Detail;
        public string Date => Entry.Opened?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "등록됨";
    }

    internal BenchProject? Choice { get; private set; }

    internal ProjectDialog(string home, string samples, BenchViewModel? source = null)
    {
        this.home = home;
        library = new(home);
        InitializeComponent();
        BenchTheme.Apply(this, false);
        Closed += (_, _) => {scan?.Cancel();probing?.Cancel();};
        Loaded += (_, _) => Query.Focus();
        QuickButton("공정 라이브러리", () =>
        {
            var dialog = new ProcessLibraryDialog(source?.Profile?.Profile) { Owner = this };
            if (dialog.ShowDialog() == true) Create(Array.Empty<string>(), libraryRequest: dialog.Request);
        });
        foreach (var template in (LabelTemplate[])Enum.GetValues(typeof(LabelTemplate)))
            QuickButton(LabelProject.Title(template), () => Create(Array.Empty<string>(), template: template));
        if (Directory.Exists(samples))
            foreach (var path in ProfileFile.BundledPaths(samples))
            {
                if (ProfileFile.Open(path).Profile is not { } profile) continue;
                QuickButton(profile.Name, () => Create(new[]{path}));
            }
        QuickButton("프로필 파일로 시작", () =>
        {
            var picker = new OpenFileDialog { Filter = "프로필 (*.json)|*.json" };
            if (picker.ShowDialog(this) == true) Create(new[]{picker.FileName});
        });
        QuickButton("기존 프로필 · 시험 기록 가져오기", ImportLegacy);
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
        RefreshProbes(entries.ToArray());
    }

    private async void RefreshProbes(ProjectEntry[] snapshot)
    {
        probing?.Cancel();
        using var stop=new CancellationTokenSource();probing=stop;
        probes.Clear();
        Filter(null,null);
        try
        {
            // Only the background reader can wait on an unavailable path; name/path
            // search and opening other entries remain usable throughout the probe.
            foreach(var entry in snapshot.OrderBy(x=>x.Project.Folder.StartsWith(@"\\",StringComparison.Ordinal)))
            {
                var result=await Task.Run(()=>library.Probe(entry),stop.Token);
                if(stop.IsCancellationRequested||!ReferenceEquals(probing,stop))return;
                probes[entry.Project.Id]=result;
                RenderRows(updateStatus:false);
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        finally{if(ReferenceEquals(probing,stop))probing=null;}
    }

    private void Filter(object? sender, TextChangedEventArgs? args)
    {
        RenderRows(updateStatus:true);
    }

    private void RenderRows(bool updateStatus)
    {
        if(Recent==null)return;
        Guid? selected=(Recent.SelectedItem as Row)?.Entry.Project.Id;
        var term=Query.Text.Trim();
        var rows=entries.Select(x=>new Row(x,probes.TryGetValue(x.Project.Id,out var probe)?probe:null))
            .Where(x=>x.Probe?.Matches(term)??(x.Entry.Project.Name+" "+x.Entry.Project.Folder).Contains(term,StringComparison.OrdinalIgnoreCase)).ToArray();
        Recent.ItemsSource=rows;
        Recent.SelectedIndex=Array.FindIndex(rows,x=>x.Entry.Project.Id==selected);
        if(Recent.SelectedIndex<0 && rows.Length>0)Recent.SelectedIndex=0;
        if(updateStatus || Status.Text==filterMessage)
        {
            filterMessage=rows.Length==0?"프로젝트를 새로 만들거나 폴더에서 찾으세요.":$"{rows.Length}개 프로젝트";
            Status.Text=filterMessage;
        }
    }

    private void ImportLegacy()
    {
        var profilePicker=new OpenFileDialog{Title="복사할 기존 프로필 선택",Filter="프로필 (*.json)|*.json",Multiselect=true};
        if(profilePicker.ShowDialog(this)!=true)return;
        var recordPicker=new OpenFileDialog{Title="가져올 시험 기록 선택 (원본은 유지, 통신 첨부 제외)",Filter="시험 기록 (*.json)|*.json",Multiselect=true};
        string records=Path.Combine(home,"records");
        if(Directory.Exists(records))recordPicker.InitialDirectory=records;
        if(recordPicker.ShowDialog(this)!=true)return;
        string links=Path.Combine(home,"links.json");
        var input=AskName("",Path.Combine(home,"Projects"),File.Exists(links));
        if(input==null)return;
        var project=LegacyProjectImport.Create(input.Value.Parent,input.Value.Name,profilePicker.FileNames,input.Value.Copy?links:null,recordPicker.FileNames);
        Choose(project);
    }

    private void SearchKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) OpenSelected(sender, e);
        if (e.Key is Key.Up or Key.Down && Recent.Items.Count > 0)
        {
            Recent.SelectedIndex = Math.Min(Recent.Items.Count-1,Math.Max(0,Recent.SelectedIndex + (e.Key == Key.Down ? 1 : -1)));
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
        Process.Start(new ProcessStartInfo("explorer.exe", "\""+x.Project.Folder+"\""));
    });

    private void Browse(object sender, RoutedEventArgs e) => Try(() =>
    {
        var picker = new OpenFileDialog { Filter = "NexaTestBench|project.nexabench" };
        if (picker.ShowDialog(this) != true) return;
        var project = BenchProject.Open(Path.GetDirectoryName(picker.FileName)!);
        library.ValidateRegistration(project);
        Choose(project);
    });

    private void Relocate(object sender, RoutedEventArgs e) => Selected(x =>
    {
        if (FolderPicker.Pick(this,"프로젝트 폴더 선택",null) is not string folder) return;
        var next = BenchProject.Open(folder);
        if (next.Id != x.Project.Id) throw new InvalidDataException("다른 프로젝트입니다.");
        if (MessageBox.Show(this, x.Project.Folder + "\n→ " + next.Folder, "위치 다시 지정", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        library.Register(next, relocate: true);
        Refresh();
    });

    private async void Discover(object sender, RoutedEventArgs e)
    {
        if (scan != null) { scan.Cancel(); return; }
        if (FolderPicker.Pick(this,"프로젝트 폴더 선택",null) is not string folder) return;

        using var stopping = new CancellationTokenSource();
        scan = stopping;
        FindButton.Content = "검색 취소";
        Status.Text = "하위 폴더 검색 중…";
        try
        {
            var results = await Task.Run(() => library.Discover(folder, stopping.Token));
            if (stopping.IsCancellationRequested) return;
            if (results.Count == 0) { Status.Text = "프로젝트 파일을 찾지 못했습니다."; return; }
            var review = new DiscoveryDialog(results) { Owner = this };
            if (review.ShowDialog() != true) return;
            var chosen = review.Selection;
            if (chosen.Any(row => row.State == DiscoveryState.Relocated) &&
                MessageBox.Show(this, "선택한 이동 후보의 기존 경로를 새 위치로 바꿀까요?",
                    "위치 다시 지정", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            Try(() =>
            {
                library.AddSelected(chosen);
                Query.Clear();
                Refresh();
                Status.Text = $"{chosen.Count}개 프로젝트를 등록했습니다.";
            });
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested) { Status.Text = "검색 취소됨"; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException)
        {
            Status.Text = ex.Message;
        }
        finally { scan = null; FindButton.Content = "폴더에서 찾기"; }
    }

    private void Rename(object sender, RoutedEventArgs e) => Selected(x =>
    {
        if (AskName(x.Project.Name, null, false) is not { } input) return;
        library.Register(x.Project.Rename(input.Name));
        Refresh();
    });

    private void Create(IEnumerable<string> paths, string? source = null, LabelTemplate? template = null, string? libraryRequest = null)
    {
        string? links = source == null ? null : Path.Combine(source, "links.json");
        var input = AskName("", Path.Combine(home, "Projects"), File.Exists(links));
        if (input == null) return;
        var project = BenchProject.Create(input.Value.Parent, input.Value.Name, paths, input.Value.Copy ? links : null, template, libraryRequest);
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
            if (!string.IsNullOrWhiteSpace(name.Text) && (parent == null || PathTools.IsFullyQualified(location.Text))) prompt.DialogResult = true;
            else MessageBox.Show(prompt, "이름과 저장할 폴더의 전체 경로를 확인하세요.");
        };
        panel.Children.Add(ok);
        prompt.Content = panel;
        prompt.Loaded += (_, _) => { name.Focus(); name.SelectAll(); };
        return prompt.ShowDialog() == true ? (name.Text, location.Text, copy.IsChecked == true) : null;
    }
}
}
