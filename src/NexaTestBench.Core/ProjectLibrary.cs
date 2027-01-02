using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Text.Json;

namespace NexaTestBench.Core {

public sealed record BenchProject(Guid Id, string Name, string Folder)
{
    public const string Manifest = "project.nexabench";
    public string Profiles => Path.Combine(Folder, "profiles");
    public string Data => Path.Combine(Folder, "data");
    private sealed record Metadata(int Version, Guid Id, string Name);

    private static string ValidName(string name)
    {
        name = name.Trim();
        if (name.Length is 0 or > 100 || name.EndsWith(".",StringComparison.Ordinal) || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new InvalidDataException("프로젝트 이름과 사용할 수 없는 문자를 확인하세요.");
        return name;
    }

    public static BenchProject Open(string folder)
    {
        folder = PathTools.TrimEndingSeparator(Path.GetFullPath(folder));
        var meta = JsonSerializer.Deserialize<Metadata>(File.ReadAllText(Path.Combine(folder, Manifest)));
        if (meta is not { Version: 1 } || meta.Id == Guid.Empty || string.IsNullOrWhiteSpace(meta.Name))
            throw new InvalidDataException("지원하지 않는 프로젝트 형식입니다.");
        var project = new BenchProject(meta.Id, ValidName(meta.Name), folder);
        var files = ProfileFile.BundledPaths(project.Profiles).ToArray();
        if (files.Length == 0) throw new InvalidDataException("프로필이 없습니다.");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in files)
        {
            var result = ProfileFile.Open(file);
            if (result.Profile is null)
                throw new InvalidDataException(Path.GetFileName(file) + ": " + string.Join("\n", result.Problems));
            if (!ids.Add(result.Profile.Id)) throw new InvalidDataException("프로필 ID가 중복됩니다.");
        }
        return project;
    }

    public static BenchProject Create(string parent,string name,IEnumerable<string> profiles,string? links=null,LabelTemplate? template=null,string? libraryRequest=null)
        => CreateWithData(parent,name,profiles,links,template,libraryRequest);

    // Trusted in-process staged creation: prepare writes the package, then normal
    // validation runs; finalize is for data-only import or a last read-only guard.
    // The staging directory is never published if either hook throws.
    public static BenchProject CreateWithData(string parent,string name,IEnumerable<string> profiles,string? links=null,
        LabelTemplate? template=null,string? libraryRequest=null,Action<BenchProject>? prepareData=null,Action<BenchProject>? finalizeData=null)
    {
        name = ValidName(name);
        parent = Path.GetFullPath(parent);
        string target = Path.Combine(parent, name);
        if (Directory.Exists(target) || File.Exists(target)) throw new IOException("같은 이름의 경로가 이미 있습니다.");
        var id = Guid.NewGuid();
        var draft = new BenchProject(id, name, Path.Combine(parent, ".creating-" + id.ToString("N")));
        var instances = libraryRequest == null ? null : ProcessLibrary.Prepare(libraryRequest);
        if (instances != null && (template.HasValue || links != null || profiles.Any()))
            throw new ArgumentException("라이브러리 프로젝트는 별도 구성으로 생성하세요.");
        Directory.CreateDirectory(draft.Folder);
        try
        {
            Directory.CreateDirectory(draft.Profiles);
            Directory.CreateDirectory(draft.Data);
            if (template.HasValue) File.WriteAllText(Path.Combine(draft.Profiles,"label.json"),LabelProject.Sample(template.Value));
            foreach (string path in profiles)
                File.Copy(path, Path.Combine(draft.Profiles, Path.GetFileName(path)));
            if (links != null) File.Copy(links, Path.Combine(draft.Data, "links.json"));
            if (instances != null)
            {
                foreach (var instance in instances)
                    File.WriteAllText(Path.Combine(draft.Profiles, instance.Id + ".json"), instance.ProfileJson);
                SaveJson(Path.Combine(draft.Folder, "templates.json"), ProcessLibrary.Package(instances));
            }
            prepareData?.Invoke(draft);
            draft.WriteMetadata();
            Open(draft.Folder);
            finalizeData?.Invoke(draft);
            Directory.Move(draft.Folder, target);
            return draft with { Folder = target };
        }
        finally
        {
            if (Directory.Exists(draft.Folder)) Directory.Delete(draft.Folder, true);
        }
    }

    public BenchProject Rename(string name)
    {
        var current = Open(Folder);
        if (current.Id != Id) throw new InvalidDataException("다른 프로젝트입니다.");
        var next = current with { Name = ValidName(name) };
        next.WriteMetadata();
        return next;
    }

    private void WriteMetadata() => SaveJson(Path.Combine(Folder, Manifest), new Metadata(1, Id, Name));

    internal static void SaveJson<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(value));
            if(File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
        }
        finally { File.Delete(temp); }
    }
}

public sealed record ProjectEntry(BenchProject Project, DateTimeOffset? Opened, bool Pinned);

public sealed partial class ProjectLibrary
{
    private readonly string dataFolder;
    public ProjectLibrary(string dataFolder)
    {
        this.dataFolder=dataFolder;
        file=Path.Combine(dataFolder,"recent-projects.json");
    }
    private readonly string file;

    public IReadOnlyList<ProjectEntry> List()
    {
        if (!File.Exists(file)) return Array.Empty<ProjectEntry>();
        var entries = JsonSerializer.Deserialize<ProjectEntry[]>(File.ReadAllText(file));
        if (entries == null || entries.Any(e => e?.Project == null || string.IsNullOrWhiteSpace(e.Project.Name)
            || string.IsNullOrWhiteSpace(e.Project.Folder) || !PathTools.IsFullyQualified(e.Project.Folder) || e.Project.Id == Guid.Empty) || entries.Select(e => e.Project.Id).Distinct().Count() != entries.Length)
            throw new InvalidDataException("최근 프로젝트 목록을 읽을 수 없습니다.");
        return entries.OrderByDescending(e => e.Pinned).ThenByDescending(e => e.Opened).ToArray();
    }

    public BenchProject? LastOpened() => List().Where(e => e.Opened != null).OrderByDescending(e => e.Opened).FirstOrDefault()?.Project;

    public BenchProject Resolve(BenchProject entry)
    {
        var loaded = BenchProject.Open(entry.Folder);
        if (loaded.Id != entry.Id) throw new InvalidDataException("등록한 프로젝트와 ID가 다릅니다.");
        return loaded;
    }

    private string PreferencePath => Path.Combine(dataFolder, "auto-open.json");
    public bool AutoOpen
    {
        get => File.Exists(PreferencePath) && File.ReadAllText(PreferencePath).Trim() == "true";
        set => BenchProject.SaveJson(PreferencePath, value);
    }

    public void ValidateRegistration(BenchProject project,bool relocate=false) => CheckRegistration(List(),project,relocate);

    private static void CheckRegistration(IEnumerable<ProjectEntry> entries,BenchProject project,bool relocate)
    {
        var previous=entries.SingleOrDefault(e=>e.Project.Id==project.Id);
        if(previous!=null && !Same(previous.Project.Folder,project.Folder) && !relocate)
            throw new InvalidDataException("같은 ID의 프로젝트가 있습니다. 위치 다시 지정을 확인하세요.");
        if(entries.Any(e=>e.Project.Id!=project.Id && Same(e.Project.Folder,project.Folder)))
            throw new InvalidDataException("이 경로에는 다른 프로젝트가 등록되어 있습니다.");
    }

    public void Register(BenchProject project, bool opened = false, bool? pinned = null, bool relocate = false)
    {
        var entries=List().ToList();
        CheckRegistration(entries,project,relocate);
        var previous=entries.SingleOrDefault(e=>e.Project.Id==project.Id);
        if(previous!=null)entries.Remove(previous);
        entries.Add(new(project,opened?DateTimeOffset.UtcNow:previous?.Opened,pinned??previous?.Pinned??false));
        BenchProject.SaveJson(file,entries);
    }

    // This is a search/availability probe, not an admission check for execution.
    // Read only bounded manifest/profile index headers; never resolve native MAP references.
    public ProjectProbe Probe(ProjectEntry entry)
    {
        try
        {
            var folder=Path.GetFullPath(entry.Project.Folder);
            RejectLink(folder);
            using(var manifest=ReadIndex(Path.Combine(folder,BenchProject.Manifest),64*1024))
            {
                var root=manifest.RootElement;
                if(root.ValueKind!=JsonValueKind.Object || !root.TryGetProperty("Version",out var version) || version.ValueKind!=JsonValueKind.Number || !version.TryGetInt32(out var v) || v!=1 ||
                    !root.TryGetProperty("Id",out var identity)||identity.ValueKind!=JsonValueKind.String||!identity.TryGetGuid(out var id)||id!=entry.Project.Id||
                    !root.TryGetProperty("Name",out var name)||name.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(name.GetString()))
                    throw new InvalidDataException("프로젝트 메타데이터 또는 ID가 다릅니다.");
            }
            string profiles=Path.Combine(folder,"profiles");
            RejectLink(profiles);
            var labels=new List<string>();long bytes=0;
            foreach(var path in Directory.EnumerateFiles(profiles,"*.json"))
            {
                if(labels.Count>=512)throw new InvalidDataException("프로필 검색 한도(512개)를 초과했습니다.");
                bytes+=new FileInfo(path).Length;
                if(bytes>64*1024*1024)throw new InvalidDataException("프로필 검색 크기 한도를 초과했습니다.");
                using var profile=ReadIndex(path,16*1024*1024);
                var value=profile.RootElement;
                if(value.ValueKind!=JsonValueKind.Object || !value.TryGetProperty("schema",out var schema)||schema.ValueKind!=JsonValueKind.String||schema.GetString()!=ProfileFile.Schema||
                    !value.TryGetProperty("id",out var id)||id.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(id.GetString())||
                    !value.TryGetProperty("name",out var name)||name.ValueKind!=JsonValueKind.String||string.IsNullOrWhiteSpace(name.GetString()))
                    throw new InvalidDataException("프로필 제목을 읽을 수 없습니다: "+Path.GetFileName(path));
                labels.Add(name.GetString()+" ("+id.GetString()+")");
            }
            if(labels.Count==0)throw new InvalidDataException("프로필이 없습니다.");
            return new(entry,ProjectAvailability.Available,string.Join(" · ",labels),"메타데이터 확인");
        }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or ArgumentException or NotSupportedException)
        {
            var state=AvailabilityOf(error,entry.Project.Folder);
            return new(entry,state,"",AvailabilityText(state)+": "+error.Message);
        }
    }
    internal static ProjectAvailability AvailabilityOf(Exception error,string path)
    {
        if(error is UnauthorizedAccessException || (error.HResult&0xffff)==5)return ProjectAvailability.Denied;
        if(error is InvalidDataException or JsonException or ArgumentException or NotSupportedException)return ProjectAvailability.Invalid;
        if(error is FileNotFoundException or DirectoryNotFoundException)
            return path.StartsWith(@"\\",StringComparison.Ordinal)?ProjectAvailability.Unavailable:ProjectAvailability.Missing;
        return ProjectAvailability.Unavailable;
    }
    public static string AvailabilityText(ProjectAvailability state)=>state switch
    {
        ProjectAvailability.Available=>"메타데이터 확인",
        ProjectAvailability.Missing=>"위치 확인 필요",
        ProjectAvailability.Denied=>"접근 권한 부족",
        ProjectAvailability.Invalid=>"메타데이터 손상 또는 확인 필요",
        _=>"경로 접근 불가 (오프라인 또는 I/O 오류)"
    };
    private static void RejectLink(string path)
    {
        for(string? current=path;current!=null;current=Path.GetDirectoryName(current))
            if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("연결된 경로는 검색하지 않습니다.");
    }
    private static JsonDocument ReadIndex(string path,int bound)
    {
        RejectLink(path);
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(input.Length>bound)throw new InvalidDataException("검색 파일 크기 한도를 초과했습니다.");
        return JsonDocument.Parse(input,new JsonDocumentOptions{AllowDuplicateProperties=false});
    }

    public void Remove(Guid id) => BenchProject.SaveJson(file, List().Where(e => e.Project.Id != id).ToArray());
    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}
public enum ProjectAvailability { Available, Missing, Denied, Invalid, Unavailable }
public sealed record ProjectProbe(ProjectEntry Entry,ProjectAvailability Availability,string Profiles,string Detail)
{
    public bool Matches(string term)=>(Entry.Project.Name+" "+Entry.Project.Folder+" "+Profiles).Contains(term,StringComparison.OrdinalIgnoreCase);
}
}
