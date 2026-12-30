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
}
