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
            return BenchProject.Create(parent,name,profiles,links,initializeData:draft=>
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
