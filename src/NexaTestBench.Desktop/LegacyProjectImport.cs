using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NexaTestBench.Core;
using NexaTestBench.Runs;

namespace NexaTestBench.Desktop
{
    /// <summary>Explicit legacy import. Only selected record files are parsed by RunBook;
    /// no inferred traffic attachments, no source writes, no live connections.</summary>
    internal static class LegacyProjectImport
    {
        internal static BenchProject Create(string parent,string name,IEnumerable<string> profiles,string? links,IEnumerable<string> records)
        {
            var paths=records.Select(Path.GetFullPath).ToArray();
            if(paths.Length==0 || paths.Length>500 || paths.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=paths.Length)
                throw new InvalidDataException("Select 1–500 distinct records.");
            var profilePaths=profiles.Select(Path.GetFullPath).ToArray();
            if(profilePaths.Length==0||profilePaths.Length>128||profilePaths.Distinct(StringComparer.OrdinalIgnoreCase).Count()!=profilePaths.Length)
                throw new InvalidDataException("Select 1–128 distinct profiles.");
            string target=Path.GetFullPath(Path.Combine(parent,name));
            var inputs=profilePaths.Concat(paths).Concat(links==null?Array.Empty<string>():new[]{Path.GetFullPath(links)}).ToArray();
            foreach(var input in inputs)
            {
                string directory=Path.GetDirectoryName(input)!.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar;
                if((target.TrimEnd(Path.DirectorySeparatorChar)+Path.DirectorySeparatorChar).StartsWith(directory,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("The new project must be outside the selected source folders.");
            }
            var holds=new List<FileStream>();
            try
            {
                long profileBytes=0;
                foreach(var file in profilePaths.Concat(links==null?Array.Empty<string>():new[]{Path.GetFullPath(links)}))
                {
                    RejectReparsePath(file);
                    var hold=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
                    holds.Add(hold);
                    if(hold.Length<=0||hold.Length>16L*1024*1024||(profileBytes+=hold.Length)>64L*1024*1024)
                        throw new InvalidDataException("Profile or link file exceeds import size limit.");
                }
            return BenchProject.CreateWithData(parent,name,profilePaths,links,finalizeData:draft=>
            {
                var known=ProfileFile.BundledPaths(draft.Profiles).Select(path=>ProfileFile.Open(path).Profile ??
                    throw new InvalidDataException("Invalid destination profile.")).ToArray();
                var book=new RunBook(Path.Combine(draft.Data,"records"));
                long total=0;
                foreach(var path in paths)
                {
                    if(!Path.GetExtension(path).Equals(".json",StringComparison.OrdinalIgnoreCase))
                        throw new InvalidDataException("Select JSON record files only.");
                    RejectReparsePath(path);
                    using var hold=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
                    if(hold.Length<=0 || hold.Length>32*1024*1024 || (total+=hold.Length)>256L*1024*1024)
                        throw new InvalidDataException("Legacy records exceed the import size limit.");
                    // Keep source locked read-only while the existing, authoritative parser reads it.
                    var imported=book.Import(path,known,includeWireRecords:false);
                    if(imported.Session==null || imported.Had || imported.Problem!=null)
                        throw new InvalidDataException(imported.Problem??"Duplicate or invalid selected record.");
                }
            });
            } finally { foreach(var hold in holds)hold.Dispose(); }
        }
        static void RejectReparsePath(string path)
        {
            for(string? current=path;current!=null;current=Path.GetDirectoryName(current))
            {
                if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)
                    throw new InvalidDataException("Linked source paths are not imported.");
            }
        }
    }
}
