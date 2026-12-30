using Xunit;

namespace NexaTestBench.Core.Tests;

public sealed class ProjectLibraryTests : IDisposable
{
    private readonly string root = Directory.CreateTempSubdirectory().FullName;
    private static string Example => Path.Combine("profiles", "sample-minimal.json");

    [Fact]
    public void ProjectsIsolateProfileLinksAndRecords()
    {
        var a = BenchProject.Create(root, "라인 A", [Example]);
        File.WriteAllText(Path.Combine(a.Data, "links.json"), "{}");
        Directory.CreateDirectory(Path.Combine(a.Data, "records"));
        var b = BenchProject.Create(root, "라인 B", ProfileFile.BundledPaths(a.Profiles));
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(a, BenchProject.Open(a.Folder));
        Assert.Empty(Directory.GetFileSystemEntries(b.Data));
        Assert.Equal(File.ReadAllText(Example), File.ReadAllText(Path.Combine(b.Profiles, Path.GetFileName(Example))));
        Assert.Throws<IOException>(() => BenchProject.Create(root, "라인 A", [Example]));
        Assert.Equal(a, BenchProject.Open(a.Folder));
    }

    [Fact]
    public void InvalidInputsLeaveNoProject()
    {
        File.WriteAllText(Path.Combine(root, "bad.json"), "{}");
        Assert.Throws<InvalidDataException>(() => BenchProject.Create(root, "broken", [Path.Combine(root, "bad.json")]));
        Assert.Throws<InvalidDataException>(() => BenchProject.Create(root, "../escape", [Example]));
        Assert.Empty(Directory.GetDirectories(root));
    }

    [Fact]
    public void PinAndLastOpenedSurviveMoveAndRename()
    {
        var library = new ProjectLibrary(root);
        var a = BenchProject.Create(root, "First", [Example]);
        library.Register(a, opened: true, pinned: true);
        var time = library.List().Single().Opened;
        Assert.NotNull(time);
        var b = BenchProject.Create(root, "Second", [Example]);
        library.Register(b);
        Assert.Null(library.List().Last().Opened);
        Directory.Move(a.Folder, Path.Combine(root, "new"));
        var next = BenchProject.Open(Path.Combine(root, "new")).Rename("Updated");
        Assert.Throws<InvalidDataException>(() => library.Register(next));
        library.Register(next, relocate: true);
        Assert.Equal(new ProjectEntry(next, time, true), new ProjectLibrary(root).List().First());
        library.Remove(next.Id);
        Assert.Equal(next, BenchProject.Open(next.Folder));
        Assert.Equal(b, library.List().Single().Project);
    }

    [Fact]
    public void ResumeUsesLastOpenedIdentityInsteadOfPinnedOrReplacedFolder()
    {
        var library = new ProjectLibrary(root);
        Assert.False(library.AutoOpen);
        library.AutoOpen = true;
        Assert.True(new ProjectLibrary(root).AutoOpen);
        var a = BenchProject.Create(root, "Pinned", [Example]);
        var b = BenchProject.Create(root, "Latest", [Example]);
        library.Register(a, pinned: true);
        library.Register(b, opened: true);
        Assert.Equal(b, library.LastOpened());
        Directory.Move(b.Folder, Path.Combine(root, "Archive"));
        BenchProject.Create(root, "Latest", [Example]);
        Assert.Throws<InvalidDataException>(() => library.Resolve(b));
    }

    public void Dispose() => Directory.Delete(root, true);
}
