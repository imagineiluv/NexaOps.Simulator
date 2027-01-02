using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Xunit;

namespace NexaTestBench.Core.Tests {

public sealed class ProjectLibraryTests : IDisposable
{
    private readonly string root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"))).FullName;
    private static string Example => Path.Combine("profiles", "sample-minimal.json");

    [Fact]
    public void LibraryCreatesIndependentProfilesAndRejectsConflictsBeforeWriting()
    {
        const string request = @"[{""template"":""combined"",""version"":""1.0.0"",""runner"":""testbench.label.tcp"",""name"":""CellA"",""tag"":""ReadyA"",""address"":""M101"",""readerPort"":10301,""printerPort"":9101},
            {""template"":""printer"",""version"":""1.0.0"",""runner"":""testbench.label.tcp"",""name"":""CellB"",""tag"":""ReadyB"",""address"":""M102"",""printerPort"":9102}]";
        Assert.Throws<ArgumentException>(() => BenchProject.Create(root,"bad",Array.Empty<string>(),libraryRequest:request.Replace("9102","9101")));
        Assert.Empty(Directory.GetFileSystemEntries(root));
        var project = BenchProject.Create(root,"cells",Array.Empty<string>(),libraryRequest:request);
        var files = Directory.GetFiles(project.Profiles);
        Assert.Equal(2, files.Length);
        var combined = files.Single(f => f.Contains("combined"));
        Assert.True(ProcessLibrary.Matches(Path.GetFileNameWithoutExtension(combined),LabelTemplate.Combined));
        var printer = files.Single(f => f.Contains("printer"));
        var original = File.ReadAllText(printer);
        File.WriteAllText(combined,File.ReadAllText(combined).Replace("CellA","CellC"));
        BenchProject.Open(project.Folder);
        Assert.Equal(original,File.ReadAllText(printer));
        string package = File.ReadAllText(Path.Combine(project.Folder,"templates.json"));
        Assert.DoesNotContain("CellA",package);
        Assert.Equal(new[] { LabelTemplate.Combined, LabelTemplate.Printer }, ProcessLibrary.ReadPackage(package));
        foreach (var invalid in new[] {
            package.Replace("1.0.0","2.0.0"),
            package.Replace("testbench.label.tcp","other"),
            package.Replace("combined","unknown"),
            package.Replace("combined","combined\",\"address\":\"M10"),
            package.Replace("combined","combined\",\"template\":\"printer"),
            package.Replace("templates\"", "password\":\"secret\",\"templates\"")
        }) Assert.Throws<ArgumentException>(() => ProcessLibrary.ReadPackage(invalid));
    }
    [Fact]
    public void ProjectsIsolateProfileLinksAndRecords()
    {
        var a = BenchProject.Create(root, "라인 A", new[]{Example});
        File.WriteAllText(Path.Combine(a.Data, "links.json"), "{}");
        Directory.CreateDirectory(Path.Combine(a.Data, "records"));
        var b = BenchProject.Create(root, "라인 B", ProfileFile.BundledPaths(a.Profiles));
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(a, BenchProject.Open(a.Folder));
        Assert.Empty(Directory.GetFileSystemEntries(b.Data));
        Assert.Equal(File.ReadAllText(Example), File.ReadAllText(Path.Combine(b.Profiles, Path.GetFileName(Example))));
        Assert.Throws<IOException>(() => BenchProject.Create(root, "라인 A", new[]{Example}));
        Assert.Equal(a, BenchProject.Open(a.Folder));
    }

    [Fact]
    public void InvalidInputsLeaveNoProject()
    {
        File.WriteAllText(Path.Combine(root, "bad.json"), "{}");
        Assert.Throws<InvalidDataException>(() => BenchProject.Create(root, "broken", new[]{Path.Combine(root, "bad.json")}));
        Assert.Throws<InvalidDataException>(() => BenchProject.Create(root, "../escape", new[]{Example}));
        Assert.Empty(Directory.GetDirectories(root));
    }

    [Fact]
    public void PinAndLastOpenedSurviveMoveAndRename()
    {
        var library = new ProjectLibrary(root);
        var a = BenchProject.Create(root, "First", new[]{Example});
        library.Register(a, opened: true, pinned: true);
        var time = library.List().Single().Opened;
        Assert.NotNull(time);
        var b = BenchProject.Create(root, "Second", new[]{Example});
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
        var a = BenchProject.Create(root, "Pinned", new[]{Example});
        var b = BenchProject.Create(root, "Latest", new[]{Example});
        library.Register(a, pinned: true);
        library.Register(b, opened: true);
        Assert.Equal(b, library.LastOpened());
        Directory.Move(b.Folder, Path.Combine(root, "Archive"));
        BenchProject.Create(root, "Latest", new[]{Example});
        Assert.Throws<InvalidDataException>(() => library.Resolve(b));
    }

    [Fact]
    public void DiscoverySeparatesMovedDamagedAndNewAndOnlyRegistersSelected()
    {
        var library = new ProjectLibrary(root);
        var original = BenchProject.Create(root, "old", new[]{Example});
        library.Register(original, opened: true, pinned: true);
        var before = library.List().Single();
        Directory.Move(original.Folder, Path.Combine(root, "moved"));
        var fresh = BenchProject.Create(root, "new", new[]{Example});
        var broken = BenchProject.Create(root, "broken", new[]{Example});
        File.WriteAllText(Path.Combine(broken.Folder, BenchProject.Manifest), "{");
        var rows = library.Discover(root, default);
        Assert.Equal(3, rows.Count);
        Assert.Single(rows, r => r.State == DiscoveryState.Review);
        Assert.Equal(before, library.List().Single());
        var move = Assert.Single(rows, r => r.State == DiscoveryState.Relocated);
        library.AddSelected(new[]{move});
        Assert.Equal(before with { Project = move.Project! }, library.List().Single());
        var second = library.Discover(root, default);
        Assert.Single(second, r => r.State == DiscoveryState.Registered);
        library.AddSelected(second.Where(r => r.State == DiscoveryState.New));
        Assert.Equal(fresh, library.List().Last().Project);
        Assert.Null(library.List().Last().Opened);
    }

    [Fact]
    public void CancelAndAmbiguousCopiesLeaveLibraryUntouched()
    {
        var library = new ProjectLibrary(root);
        var a = BenchProject.Create(root, "a", new[]{Example});
        var b = BenchProject.Create(root, "b", new[]{Example});
        var rows = library.Discover(root, default);
        File.Copy(Path.Combine(a.Folder, BenchProject.Manifest), Path.Combine(b.Folder, BenchProject.Manifest), true);
        Assert.Throws<InvalidDataException>(() => library.AddSelected(rows));
        Assert.All(library.Discover(root, default), r => Assert.False(r.Selectable));
        Assert.Throws<OperationCanceledException>(() => library.Discover(root, new CancellationToken(true)));
        Assert.Empty(library.List());
    }
    [Fact]
    public void ProfileSearchAndAvailabilityProbeDoNotChangeRecentList()
    {
        var project=BenchProject.Create(root,"anonymous",new[]{Example});
        var library=new ProjectLibrary(root);
        library.Register(project,opened:true);
        var entry=Assert.Single(library.List());
        var profile=ProfileFile.Open(Example).Profile!;
        var probe=library.Probe(entry);
        Assert.Equal(ProjectAvailability.Available,probe.Availability);
        Assert.True(probe.Matches(profile.Id));
        Assert.True(probe.Matches(profile.Name));
        Assert.Equal(entry,Assert.Single(library.List()));
        string manifest=Path.Combine(project.Folder,BenchProject.Manifest);
        File.WriteAllText(manifest,"{\"Version\":\"wrong\",\"Id\":42,\"Name\":{}}");
        Assert.Equal(ProjectAvailability.Invalid,library.Probe(entry).Availability);
        File.WriteAllText(manifest,"{");
        Assert.Equal(ProjectAvailability.Invalid,library.Probe(entry).Availability);
        Directory.Move(project.Folder,Path.Combine(root,"gone"));
        Assert.Equal(ProjectAvailability.Missing,library.Probe(entry).Availability);
        Assert.Equal(entry,Assert.Single(library.List()));
    }
    public void Dispose() => Directory.Delete(root, true);
}
}
