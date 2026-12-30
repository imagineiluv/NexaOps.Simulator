// Compiled by RoslynCodeTaskFactory (VS 2019 or newer). No runtime dependency on this task.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Microsoft.Build.Framework;
using Microsoft.Build.Utilities;

public sealed class NexaStageMcpCompanions : Task
{
    [Required] public ITaskItem[] Outputs { get; set; }
    [Required] public string Destination { get; set; }
    [Required] public string Kind { get; set; }
    [Required] public string Manifest { get; set; }
    public ITaskItem[] DesktopReferences { get; set; } = new ITaskItem[0];
    [Output] public ITaskItem[] GeneratedFiles { get; set; } = new ITaskItem[0];

    static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;
    sealed class Candidate
    {
        public string Source, Hash;
        public bool HostFile;
        public Candidate(string source, bool host) { Source = source; Hash = FileHash(source); HostFile = host; }
    }

    public override bool Execute()
    {
        try { Stage(); return true; }
        catch (Exception e) { Log.LogError("MCP companion staging failed: " + e.Message); return false; }
    }

    void Stage()
    {
        var destination = Path.GetFullPath(Destination);
        if (!Directory.Exists(destination)) throw new IOException("Desktop output does not exist: " + destination);
        RejectLink(destination);
        string[] hosts = Kind == "Legacy"
            ? new[] { "NexaEmulator.Console", "NexaSimulator.Console" }
            : Kind == "TestBench" ? new[] { "NexaTestBench.Cli" }
            : throw new InvalidDataException("Unknown MCP companion kind: " + Kind);
        var byName = new Dictionary<string, string>(Compare);
        foreach (var item in Outputs)
        {
            var file = Path.GetFullPath(item.ItemSpec);
            var name = Path.GetFileNameWithoutExtension(file);
            if (!hosts.Contains(name, Compare) || byName.ContainsKey(name))
                throw new InvalidDataException("Unexpected/duplicate MCP project output: " + file);
            if (!File.Exists(file)) throw new FileNotFoundException("Build the companion project first.", file);
            byName.Add(name, Path.GetDirectoryName(file));
        }

        var candidates = new Dictionary<string, Candidate>(Compare);
        foreach (string host in hosts)
        {
            string folder;
            if (!byName.TryGetValue(host, out folder)) throw new InvalidDataException("Missing companion build: " + host);
            RejectLink(folder);
            var required = Kind == "Legacy" ? new[] { host + ".exe", host + ".exe.config" }
                : new[] { host + ".exe", host + ".dll", host + ".deps.json", host + ".runtimeconfig.json", "NexaTestBench.Mcp.v1" };
            foreach (string name in required)
            {
                string source = Path.Combine(folder, name);
                if (!File.Exists(source)) throw new FileNotFoundException("Missing companion runtime file.", source);
                if (name == "NexaTestBench.Mcp.v1" && File.ReadAllText(source).Trim() != name)
                    throw new InvalidDataException("Invalid TestBench MCP marker.");
                Add(candidates, name, source, true);
            }
            // Only binaries and their runtime subdirectory, never settings/sample files.
            foreach (string dll in Directory.GetFiles(folder, "*.dll", SearchOption.TopDirectoryOnly))
                Add(candidates, Path.GetFileName(dll), dll, Compare.Equals(Path.GetFileName(dll), host + ".dll"));
            string runtimes = Path.Combine(folder, "runtimes");
            if (Directory.Exists(runtimes)) AddTree(candidates, folder, runtimes);
        }

        var protectedFiles = new HashSet<string>(Compare);
        foreach (var reference in DesktopReferences)
        {
            var name = Path.Combine(reference.GetMetadata("DestinationSubDirectory"), Path.GetFileName(reference.ItemSpec));
            protectedFiles.Add(NormalizeRelative(name));
        }

        string manifest = Path.GetFullPath(Manifest);
        var previous = ReadManifest(manifest);
        var owned = new Dictionary<string, string>(Compare);
        var copy = new List<KeyValuePair<string, Candidate>>();
        // Complete validation before touching the output. Existing desktop-owned dependencies are
        // never replaced when hashes differ. Previously generated dependencies may be refreshed.
        foreach (var pair in candidates)
        {
            string target = SafeTarget(destination, pair.Key);
            var c = pair.Value;
            if (Compare.Equals(Path.GetFullPath(c.Source), target)) continue;
            if (!File.Exists(target))
            {
                if (Directory.Exists(target)) throw new IOException("Output file is a directory: " + target);
                copy.Add(pair); owned[pair.Key] = c.Hash; continue;
            }
            RejectLink(target);
            string hash = FileHash(target), old;
            bool wasOwned = previous.TryGetValue(pair.Key, out old) && old == hash && !protectedFiles.Contains(pair.Key);
            if (hash == c.Hash)
            {
                if (wasOwned || (c.HostFile && !protectedFiles.Contains(pair.Key))) owned[pair.Key] = c.Hash;
                continue;
            }
            if (protectedFiles.Contains(pair.Key) || (!wasOwned && !c.HostFile))
                throw new IOException("Conflicting desktop or unowned dependency (not overwritten): " + target);
            if (previous.ContainsKey(pair.Key) && !wasOwned)
                throw new IOException("Previously staged file was changed (not overwritten): " + target);
            copy.Add(pair); owned[pair.Key] = c.Hash;
        }

        foreach (var pair in copy)
        {
            string target = SafeTarget(destination, pair.Key);
            Directory.CreateDirectory(Path.GetDirectoryName(target));
            RejectLink(Path.GetDirectoryName(target));
            File.Copy(pair.Value.Source, target, true);
            if (FileHash(target) != pair.Value.Hash) throw new IOException("Companion source changed during staging: " + target);
        }

        // Remove obsolete files only when generated by this target and unchanged since staging.
        // Keep all unowned, modified or current Desktop files.
        foreach (var pair in previous.Where(p => !candidates.ContainsKey(p.Key) && !protectedFiles.Contains(p.Key)))
        {
            string target = SafeTarget(destination, pair.Key);
            if (File.Exists(target))
            {
                RejectLink(target);
                if (FileHash(target) == pair.Value) File.Delete(target);
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(manifest));
        if (File.Exists(manifest)) RejectLink(manifest);
        File.WriteAllLines(manifest, owned.OrderBy(p => p.Key, Compare).Select(p => p.Value + "\t" + p.Key));
        GeneratedFiles = owned.Keys.Select(p => new TaskItem(SafeTarget(destination, p))).Concat(new[] { new TaskItem(manifest) }).ToArray();
        Log.LogMessage(MessageImportance.High, "MCP hosts ready beside Desktop: " + string.Join(", ", hosts) + " (" + destination + ")");
    }

    static Dictionary<string, string> ReadManifest(string manifest)
    {
        var result = new Dictionary<string, string>(Compare);
        if (!File.Exists(manifest)) return result;
        RejectLink(manifest);
        foreach (var line in File.ReadAllLines(manifest))
        {
            var parts = line.Split(new[] { '\t' }, 2);
            if (parts.Length != 2 || parts[0].Length != 64 || !parts[0].All(Uri.IsHexDigit))
                throw new InvalidDataException("Invalid MCP staging manifest.");
            string relative = NormalizeRelative(parts[1]);
            if (!IsGeneratedRuntimePath(relative)) throw new InvalidDataException("Unexpected file in MCP staging manifest: " + relative);
            result.Add(relative, parts[0]);
        }
        return result;
    }

    static bool IsGeneratedRuntimePath(string name)
    {
        if (name.StartsWith("runtimes/", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.Contains("/")) return false;
        if (name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) return true;
        return new[] { "NexaEmulator.Console.exe", "NexaEmulator.Console.exe.config",
            "NexaSimulator.Console.exe", "NexaSimulator.Console.exe.config", "NexaTestBench.Cli.exe",
            "NexaTestBench.Cli.deps.json", "NexaTestBench.Cli.runtimeconfig.json", "NexaTestBench.Mcp.v1" }.Contains(name, Compare);
    }

    static void AddTree(Dictionary<string, Candidate> candidates, string root, string folder)
    {
        RejectLink(folder);
        foreach (string file in Directory.GetFiles(folder))
            Add(candidates, file.Substring(root.Length + 1), file, false);
        foreach (string child in Directory.GetDirectories(folder)) AddTree(candidates, root, child);
    }

    static void Add(Dictionary<string, Candidate> candidates, string name, string source, bool host)
    {
        RejectLink(source);
        name = NormalizeRelative(name);
        var c = new Candidate(source, host);
        Candidate old;
        if (candidates.TryGetValue(name, out old))
        {
            if (old.Hash != c.Hash) throw new IOException("MCP companion dependencies conflict: " + name);
            old.HostFile |= host;
        }
        else candidates.Add(name, c);
    }

    static string NormalizeRelative(string name)
    {
        name = name.Replace('\\', '/');
        if (name.Length == 0 || Path.IsPathRooted(name) || name.Contains(":") ||
            name.Split('/').Any(p => p == "" || p == "." || p == ".."))
            throw new InvalidDataException("Unsafe relative companion path: " + name);
        return name;
    }

    static string SafeTarget(string root, string name)
    {
        string path = Path.GetFullPath(Path.Combine(root, NormalizeRelative(name)));
        string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new IOException("Path escaped Desktop output.");
        // Check every existing intermediate directory, not merely the final file.
        for (string dir = Path.GetDirectoryName(path); dir != null && !Compare.Equals(dir, root); dir = Path.GetDirectoryName(dir))
            if (Directory.Exists(dir)) RejectLink(dir);
        return path;
    }

    static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("A companion path is a link/reparse point: " + path);
    }

    static string FileHash(string file)
    {
        using (var sha = SHA256.Create())
        using (var stream = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }
}
