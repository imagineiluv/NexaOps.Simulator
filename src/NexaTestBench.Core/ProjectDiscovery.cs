using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.Json;

namespace NexaTestBench.Core {

public enum DiscoveryState { New, Registered, Relocated, Review }

public sealed record Discovery(string Path, BenchProject? Project, DiscoveryState State, string Detail, string? PreviousFolder = null)
{
    public bool Selectable => State is DiscoveryState.New or DiscoveryState.Relocated;
}

public sealed partial class ProjectLibrary
{
    public IReadOnlyList<Discovery> Discover(string root, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var known = List();
        var results = new List<Discovery>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(root));
        bool IsLink(string path) => (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        while(pending.Count>0)
        {
            var folder=pending.Pop();
            token.ThrowIfCancellationRequested();
            try
            {
                if(IsLink(folder)) continue;
                foreach (var child in Directory.EnumerateDirectories(folder))
                {
                    token.ThrowIfCancellationRequested();
                    if (!Path.GetFileName(child).StartsWith(".creating-", StringComparison.OrdinalIgnoreCase))
                        pending.Push(child);
                }
                if (!Directory.EnumerateFiles(folder, BenchProject.Manifest).Any(path=>!IsLink(path))) continue;
                var project = BenchProject.Open(folder);
                var existing = known.FirstOrDefault(e => e.Project.Id == project.Id);
                if (existing != null && Same(existing.Project.Folder, project.Folder))
                    results.Add(new(folder, project, DiscoveryState.Registered, "이미 등록됨"));
                else if (known.Any(e => Same(e.Project.Folder, project.Folder)))
                    results.Add(new(folder, project, DiscoveryState.Review, "등록된 경로의 프로젝트 ID가 변경되었습니다."));
                else if (existing == null)
                    results.Add(new(folder, project, DiscoveryState.New, "새로 발견"));
                else if (Directory.Exists(existing.Project.Folder))
                    results.Add(new(folder, project, DiscoveryState.Review, "동일 ID가 이미 있습니다. " + existing.Project.Folder));
                else
                    results.Add(new(folder, project, DiscoveryState.Relocated, "이동 후보 · 기존 위치 " + existing.Project.Folder, existing.Project.Folder));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                results.Add(new(folder, null, DiscoveryState.Review, AvailabilityText(AvailabilityOf(ex,folder))+": "+ex.Message));
            }
        }
        token.ThrowIfCancellationRequested();
        var duplicates = results.Where(r => r.Project != null).GroupBy(r => r.Project!.Id)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return results.Select(row => row.Selectable && duplicates.Contains(row.Project!.Id)
            ? row with { State = DiscoveryState.Review, Detail = "동일 ID의 복사본이 여러 개입니다." } : row)
            .OrderBy(r => r.State).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToArray();
    }

    // Validate the whole selection against the latest library before replacing a single file.
    public void AddSelected(IEnumerable<Discovery> selection)
    {
        var entries = List().ToList();
        var ids = new HashSet<Guid>();
        foreach (var row in selection)
        {
            if (!row.Selectable || row.Project == null || !ids.Add(row.Project.Id))
                throw new InvalidDataException("등록할 수 없는 항목입니다.");
            var project = Resolve(row.Project);
            var previous = entries.FirstOrDefault(e => e.Project.Id == project.Id);
            if (entries.Any(e => Same(e.Project.Folder, project.Folder)))
                throw new InvalidDataException("이미 등록된 경로입니다. 다시 검색하세요.");
            if (row.State == DiscoveryState.Relocated)
            {
                if (previous == null || !Same(previous.Project.Folder, row.PreviousFolder ?? "") || Directory.Exists(previous.Project.Folder))
                    throw new InvalidDataException("기존 위치가 변경되었습니다. 다시 검색하세요.");
                entries.Remove(previous);
                entries.Add(previous with { Project = project });
            }
            else if (previous == null) entries.Add(new(project, null, false));
            else throw new InvalidDataException("같은 프로젝트가 등록되었습니다. 다시 검색하세요.");
        }
        if (ids.Count > 0) BenchProject.SaveJson(file, entries);
    }
}
}
