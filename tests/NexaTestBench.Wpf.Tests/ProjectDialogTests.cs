using System.IO;
using System.Windows;
using NexaTestBench.Core;
using Xunit;

namespace NexaTestBench.Wpf.Tests;

public sealed class ProjectDialogTests
{
    [Fact]
    public void SearchSelectsMatchingProjectWithoutOpeningOrConnecting() => PreviewTests.OnSta(() =>
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var samples = Path.Combine(AppContext.BaseDirectory, "profiles");
            var example = ProfileFile.BundledPaths(samples).First();
            var library = new ProjectLibrary(home);
            var a = BenchProject.Create(home, "Line A", [example]);
            var b = BenchProject.Create(home, "Line B", [example]);
            library.Register(a, pinned: true);
            library.Register(b, opened: true);
            var dialog = new ProjectDialog(home, samples);
            EmulatorShellTests.Arrange((FrameworkElement)dialog.Content, 880, 620);
            Assert.Equal(2, dialog.Recent.Items.Count);
            Assert.True(dialog.Quick.Children.Count > 1);
            dialog.Query.Text = "line b";
            Assert.Single(dialog.Recent.Items.Cast<object>());
            Assert.Equal(0, dialog.Recent.SelectedIndex);
            dialog.Query.Text = "no such project";
            Assert.Empty(dialog.Recent.Items.Cast<object>());
            Assert.Null(dialog.Choice);
            Assert.Null(library.List().First().Opened);
            dialog.Close();
        }
        finally { Directory.Delete(home, true); }
    });
    [Fact]
    public void OpeningAReplacementChecksIdentityBeforeClosingCurrentWindow() => PreviewTests.OnSta(() =>
    {
        string home = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var samples = Path.Combine(AppContext.BaseDirectory, "profiles");
            var profile = ProfileFile.BundledPaths(samples).First();
            var candidate = BenchProject.Create(home, "Existing", [profile]);
            Directory.Move(candidate.Folder, Path.Combine(home, "Archive"));
            var replacement = BenchProject.Create(home, "Existing", [profile]);
            Assert.Throws<InvalidDataException>(() => MainWindow.PrepareProject(candidate, home, samples));
            var window = MainWindow.PrepareProject(replacement, home, samples);
            Assert.Equal(replacement.Data, window.Model.DataFolder);
            Assert.Equal(replacement.Profiles, window.Model.ProfileFolder);
            Assert.False(window.Model.IsRunning);
            Assert.Contains(replacement.Name, window.Title);
            window.Model.DisposeAsync().AsTask().GetAwaiter().GetResult();
            window.Close();
        }
        finally { Directory.Delete(home, true); }
    });

    [Fact]
    public void ScanRequiresExplicitSelectionAndProtectsAmbiguousCopies() => PreviewTests.OnSta(() =>
    {
        var entry = new BenchProject(Guid.NewGuid(), "Sample", @"C:\sample");
        var dialog = new DiscoveryDialog([
            new(entry.Folder, entry, DiscoveryState.New, "새로 발견"),
            new(@"C:\copy", null, DiscoveryState.Review, "확인 필요")]);
        var root = (FrameworkElement)dialog.Content;
        EmulatorShellTests.Arrange(root, 760, 520);
        var boxes = EmulatorShellTests.Descendants(root).OfType<System.Windows.Controls.CheckBox>().ToArray();
        Assert.Empty(dialog.Selection);
        Assert.Equal(2, boxes.Length);
        Assert.False(boxes[1].IsEnabled);
        boxes[0].IsChecked = true;
        Assert.Equal(entry, Assert.Single(dialog.Selection).Project);
        dialog.Close();
    });
}
