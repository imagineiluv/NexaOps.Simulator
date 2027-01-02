using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using NexaTestBench.Core;
using NexaTestBench.Links;

namespace NexaTestBench.ConsoleHost
{
    /// <summary>Explicit local project capability. No paths from tool arguments are passed directly to I/O.</summary>
    internal sealed class McpWorkspace
    {
        public const int MaximumFileBytes = 4 * 1024 * 1024;
        public string Root { get; }
        public McpWorkspace(string root)
        {
            if (!PathTools.IsFullyQualified(root) || Path.GetPathRoot(root) is not { Length: 3 } volume || volume[1] != ':')
                throw new ArgumentException("Root must be an absolute local drive directory.");
            Root = PathTools.TrimEndingSeparator(Path.GetFullPath(root));
            if (new DriveInfo(Path.GetPathRoot(Root)!).DriveType == DriveType.Network) throw new ArgumentException("Mapped network drives are not supported.");
            if (!Directory.Exists(Root)) throw new ArgumentException("Project root does not exist.");
            CheckChain(Root);
        }

        internal static bool IsLocalHost(string host) => host == "127.0.0.1";

        internal static void Guard(LinkSetup setup)
        {
            if (setup.Role == LinkRole.None) return;
            if (!IsLocalHost(setup.Host) || setup.Role is not (LinkRole.Listen or LinkRole.Dial)
                || setup.Link.Kind is not ("hsms" or "mc3e" or "tcp") || setup.PortNumber is null)
                throw new McpPolicyException("MCP run requires literal 127.0.0.1 TCP/HSMS/MC3E endpoints and valid ports (no remote, wildcard, MQTT or DNS).");
        }

        public string File(string path, bool mustExist = true)
        {
            string full = Resolve(path);
            if (!Path.GetExtension(full).Equals(".json", StringComparison.OrdinalIgnoreCase)
                && !new[] { ".jsonl", ".log", ".txt", ".csv" }.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Unsupported file type.");
            if (mustExist)
            {
                var info = new FileInfo(full);
                if (!info.Exists || info.Length > MaximumFileBytes) throw new ArgumentException("File is missing or exceeds 4 MiB.");
            }
            else if (!Directory.Exists(Path.GetDirectoryName(full))) throw new ArgumentException("Parent directory does not exist.");
            return full;
        }

        internal string[] WorkflowInventory(string folder, CancellationToken stop)
        {
            string prefix = Root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!folder.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Invalid device folder.");
            var directory = Resolve(folder.Substring(prefix.Length));
            var files = new List<string>();
            foreach (var file in Directory.EnumerateFiles(directory,"*.workflow",SearchOption.TopDirectoryOnly))
            {
                stop.ThrowIfCancellationRequested();
                if (files.Count >= 128) throw new ArgumentException("Workflow inventory limit exceeded.");
                var relative = file.Substring(prefix.Length);
                Resolve(relative);
                files.Add(relative.Replace('\\','/'));
            }
            files.Sort(StringComparer.OrdinalIgnoreCase);
            return files.ToArray();
        }

        internal string ProjectDestination(string path)
        {
            string full=Resolve(path);
            if(!Directory.Exists(Path.GetDirectoryName(full)))throw new ArgumentException("Project parent does not exist.");
            return full;
        }

        private string Resolve(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || Path.IsPathRooted(path) || path.Contains(':') || path.Length > 512)
                throw new ArgumentException("Use a project-relative path.");
            string[] parts = path.Split(new[] { '/', '\\' }, StringSplitOptions.None);
            foreach (string part in parts)
            {
                if (part.Length == 0 || part.StartsWith('.') || part.EndsWith('.') || part.EndsWith(' ')
                    || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
                    || part.Equals("links.json", StringComparison.OrdinalIgnoreCase)
                    || part.Contains("secret", StringComparison.OrdinalIgnoreCase)
                    || part.Contains("credential", StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("Unsafe project path component.");
                string stem = part.Split('.')[0];
                if (new[] { "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
                            "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9" }.Contains(stem, StringComparer.OrdinalIgnoreCase))
                    throw new ArgumentException("Unsafe device path.");
            }
            string full = Path.GetFullPath(Path.Combine(Root, path));
            string prefix = PathTools.EndsInSeparator(Root) ? Root : Root + Path.DirectorySeparatorChar;
            if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Path is outside project.");
            CheckChain(full);
            return full;
        }

        // Check ancestors too, not merely the final file, to reject junctions and symlinks.
        private static void CheckChain(string full)
        {
            var ancestors = new Stack<string>();
            for (string? at = full; at is not null; at = Path.GetDirectoryName(at)) ancestors.Push(at);
            foreach (string at in ancestors)
            {
                try
                {
                    if ((System.IO.File.GetAttributes(at) & FileAttributes.ReparsePoint) != 0)
                        throw new ArgumentException("Reparse points are not allowed.");
                }
                catch (FileNotFoundException) { }
                catch (DirectoryNotFoundException) { }
            }
        }

        // Limit actual reads as well as the initial path stat. A changing file is not stable evidence.
        public byte[] ReadBytes(string path) => ReadBoundedFile(File(path));

        private static byte[] ReadBoundedFile(string full)
        {
            using var stream = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
            long length = stream.Length;
            if (length < 0 || length > MaximumFileBytes) throw new ArgumentException("File exceeds 4 MiB.");
            byte[] bytes = new byte[(int)length];
            stream.ReadExactly(bytes);
            if (stream.ReadByte() != -1) throw new ArgumentException("File changed while reading.");
            return bytes;
        }

        // Separate, narrow importer read capability; never broadens the log/profile file allowlist.
        // Only the explicitly selected artifact is read; source-internal references are never resolved here.
        public NativeImportArtifact ReadNativeArtifact(string path, params string[] extensions) => ReadNativeArtifact(path,out _,extensions);
        public NativeImportArtifact ReadNativeArtifact(string path,out string revision,params string[] extensions) => ReadNativeArtifact(path,out revision,out _,extensions);
        public NativeImportArtifact ReadNativeArtifact(string path,out string revision,out byte[] bytes,params string[] extensions)
        {
            string full = Resolve(path);
            if (!extensions.Contains(Path.GetExtension(full), StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("Unsupported native source extension for this parameter.");
            string name = Path.GetFileName(full);
            if (new[] { "password", "passwd", "token", "authorization", "api_key", "private_key" }
                .Any(word => path.Contains(word, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Credential-like source names are not allowed.");
            bytes = ReadBoundedFile(full);
            revision=Bcl.ToHexString(Bcl.Sha256(bytes)).ToLowerInvariant();
            try
            {
                // Native XML/YAML/workflow text: strict UTF-8 or BOM-declared UTF-16. No ANSI guess.
                string text = bytes.AsSpan().StartsWith(new byte[] { 0xff, 0xfe })
                    ? new UnicodeEncoding(false, true, true).GetString(bytes, 2, bytes.Length - 2)
                    : bytes.AsSpan().StartsWith(new byte[] { 0xfe, 0xff })
                        ? new UnicodeEncoding(true, true, true).GetString(bytes, 2, bytes.Length - 2)
                        : bytes.AsSpan().StartsWith(new byte[] { 0xef, 0xbb, 0xbf })
                            ? new UTF8Encoding(false, true).GetString(bytes, 3, bytes.Length - 3)
                            : new UTF8Encoding(false, true).GetString(bytes);
                return new NativeImportArtifact(name, text);
            }
            catch (DecoderFallbackException) { throw new ArgumentException("Native source is not supported UTF-8 or BOM-declared UTF-16 text."); }
        }

        public ProfileReadResult ReadProfile(string path)
        {
            if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Profile must be JSON.");
            string full=File(path);
            string raw;
            try
            {
                raw=ReadProfileBytes(path);
                string? identity;
                try { identity=ProfileFile.RequiredNativeMapIdentity(raw); } catch(JsonException) { return ProfileFile.Read(raw); }
                if(identity is null)return ProfileFile.Read(raw);
                string relative=PathTools.Relative(Root,Path.Combine(Path.GetDirectoryName(full)!,identity));
                return ProfileFile.ReadWithNativeMapBytes(raw,identity,ReadMapBytes(relative));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException)
            {return new ProfileReadResult(null,new[]{"Canonical MAP/profile source is invalid or unavailable."});}
        }

        // Narrow canonical MAP companion read; do not broaden generic File()/log policy.
        private byte[] ReadMapBytes(string relative)
        {
            string full=Resolve(relative);
            if(!Path.GetExtension(full).Equals(".xml",StringComparison.OrdinalIgnoreCase)||
                new[]{"password","passwd","token","authorization","api_key","private_key"}.Any(word=>relative.Contains(word,StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("Unsafe native MAP companion.");
            return ReadBoundedFile(full);
        }
        private string ReadProfileBytes(string path)
        {
            byte[] bytes=ReadBytes(path);
            int start=bytes.AsSpan().StartsWith(new byte[]{0xef,0xbb,0xbf})?3:0;
            return new UTF8Encoding(false,true).GetString(bytes,start,bytes.Length-start);
        }
        internal bool NativeMapCurrent(string path,Profile profile)
        {
            try
            {
                string full=File(path);string raw=ReadProfileBytes(path);
                if(raw!=profile.Written)return false;
                string? identity;
                try { identity=ProfileFile.RequiredNativeMapIdentity(raw); } catch(JsonException) { return false; }
                if(identity is null)return false;
                string relative=PathTools.Relative(Root,Path.Combine(Path.GetDirectoryName(full)!,identity));
                return ProfileFile.IsNativeMapCurrentFromBytes(profile,identity,ReadMapBytes(relative));
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or JsonException or InvalidOperationException){return false;}
        }
        public object[] Profiles(CancellationToken stop)
        {
            var files = new List<string>();
            files.AddRange(Directory.EnumerateFiles(Root, "*.json").Take(128));
            foreach (string candidate in new[] { "profiles", "samples/testbench" })
            {
                string folder = Resolve(candidate);
                if (Directory.Exists(folder)) files.AddRange(Directory.EnumerateFiles(folder, "*.json").Take(128));
            }
            return files.Select(path => PathTools.Relative(Root, path)).SelectMany(path =>
            {
                stop.ThrowIfCancellationRequested();
                try
                {
                    if (ReadProfile(path).Profile is Profile profile)
                        return new object[] { new { path, profile.Id, profile.Name, modes = profile.Modes.Select(mode => mode.Id).ToArray() } };
                }
                catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { }
                return Array.Empty<object>();
            }).ToArray();
        }

        public void CreateDraft(string path, string json)
        {
            if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Draft must be JSON.");
            if (Encoding.UTF8.GetByteCount(json) > MaximumFileBytes) throw new ArgumentException("Draft too large.");
            var read = ProfileFile.Read(json);
            if (read.Profile is null) throw new ArgumentException("Draft is not a valid profile. Use tb_validate with json to see validation errors.");
            string full = File(path, false);
            using var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            using var writer = new StreamWriter(stream, new UTF8Encoding(false));
            writer.Write(json);
        }

        // New, per-run project child. Caller never supplies the output location.
        public string NewRunFolder(string id)
        {
            string parent = Resolve("mcp-results");
            Directory.CreateDirectory(parent);
            string folder = Resolve(Path.Combine("mcp-results", id));
            if (Directory.Exists(folder) || System.IO.File.Exists(folder)) throw new IOException("Run path already exists.");
            Directory.CreateDirectory(folder);
            return folder;
        }
    }

    internal sealed class McpPolicyException : InvalidOperationException
    {
        public McpPolicyException(string message)
            : base(message)
        {
        }
    }
}
