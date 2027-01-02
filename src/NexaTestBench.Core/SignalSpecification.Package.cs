using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace NexaTestBench.Core
{
    public sealed record SignalPackageReceipt(bool Created,bool Reused,Guid ProjectId,string Revision,string DraftRevision)
    {
        public bool Executed=>false;
    }
    /// <summary>Trusted in-process package assembly using BenchProject's staged validation and atomic publish.
    /// No connection, workflow execution, external commands, or user-supplied artifact paths.</summary>
    public static class SignalSpecificationPackage
    {
        static readonly JsonSerializerOptions Json=new(){PropertyNamingPolicy=JsonNamingPolicy.CamelCase};
        static byte[] Utf8(string text)=>new UTF8Encoding(false,true).GetBytes(text);
        static string Hash(byte[] bytes)=>Bcl.ToHexString(Bcl.Sha256(bytes)).ToLowerInvariant();
        public static SignalPackageReceipt Create(string destination,SignalSpecificationReview review,byte[] rawMap,
            Action ensureCurrent,CancellationToken token)
        {
            if(!review.WorkflowValid||review.Issues.Count!=0||review.DraftRevision==null||Hash(rawMap)!=review.MapRevision)
                throw new ArgumentException("Validated current signal draft required.");
            token.ThrowIfCancellationRequested();ensureCurrent();
            var artifacts=new Dictionary<string,byte[]>(StringComparer.Ordinal){
                ["profiles/scenario.json"]=Utf8(review.Draft!),["data/map.xml"]=(byte[])rawMap.Clone(),
                ["data/workflows/reply.workflow"]=Utf8(review.Workflow!),["data/reply.expect.yaml"]=Utf8(review.Expectation!),
                ["data/emulator.yaml"]=Utf8(review.Settings!),
                ["data/evidence.json"]=Utf8(JsonSerializer.Serialize(new{schema=SignalSpecification.ReviewSchema,review.Revision,review.MapRevision,review.DraftRevision,
                    review.Rows,review.CanonicalRows,review.SelectedRows,review.ExcludedRows,review.References},Json))
            };
            const string receiptPath="data/signal-package.json";
            byte[] Receipt(Guid id)=>Utf8(JsonSerializer.Serialize(new{schema="nexa-signal-package/1",projectId=id,review.Revision,review.DraftRevision,
                files=artifacts.ToDictionary(x=>x.Key,x=>Hash(x.Value),StringComparer.Ordinal)},Json));
            string Relative(string folder,string path)=>Path.Combine(folder,path.Replace('/',Path.DirectorySeparatorChar));
            void Safe(string folder,string path)
            {
                string current=folder;
                foreach(string component in path.Split('/'))
                {
                    current=Path.Combine(current,component);
                    if((File.GetAttributes(current)&FileAttributes.ReparsePoint)!=0)throw new IOException("Generated package contains a reparse point.");
                }
            }
            bool SameFile(string folder,string path,byte[] expected)
            {
                Safe(folder,path);using var stream=new FileStream(Relative(folder,path),FileMode.Open,FileAccess.Read,FileShare.Read);
                if(stream.Length!=expected.Length)return false;
                var bytes=new byte[expected.Length];stream.ReadExactly(bytes);
                return stream.ReadByte()==-1&&bytes.SequenceEqual(expected);
            }
            SignalPackageReceipt Existing()
            {
                token.ThrowIfCancellationRequested();ensureCurrent();
                // Check known paths and profile inventory before asking the ordinary project loader to open them.
                Safe(destination,BenchProject.Manifest);Safe(destination,"profiles");Safe(destination,"data");
                if(Directory.EnumerateFileSystemEntries(Relative(destination,"profiles")).Count()!=1)
                    throw new IOException("Existing destination is not the exact generated project.");
                foreach(var artifact in artifacts)
                    if(!SameFile(destination,artifact.Key,artifact.Value))throw new IOException("Existing generated artifact differs; refusing overwrite or duplicate.");
                var existing=BenchProject.Open(destination);
                if(!SameFile(destination,receiptPath,Receipt(existing.Id)))throw new IOException("Existing project receipt differs.");
                ensureCurrent();token.ThrowIfCancellationRequested();
                return new(false,true,existing.Id,review.Revision,review.DraftRevision!);
            }
            if(Directory.Exists(destination))return Existing();
            if(File.Exists(destination))throw new IOException("Destination already exists.");
            string parent=Path.GetDirectoryName(destination)??throw new ArgumentException("Destination must have a parent.");
            string name=Path.GetFileName(destination);
            if(name.Trim()!=name)throw new ArgumentException("Project folder name must not start or end with whitespace.");
            void Prepare(BenchProject staged)
            {
                foreach(var artifact in artifacts)
                {
                    token.ThrowIfCancellationRequested();string path=Relative(staged.Folder,artifact.Key);
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);File.WriteAllBytes(path,artifact.Value);
                }
                File.WriteAllBytes(Relative(staged.Folder,receiptPath),Receipt(staged.Id));
            }
            void Finalize(BenchProject staged)
            {
                foreach(var artifact in artifacts)
                    if(!SameFile(staged.Folder,artifact.Key,artifact.Value))throw new IOException("Staged artifact changed.");
                if(!SameFile(staged.Folder,receiptPath,Receipt(staged.Id)))throw new IOException("Staged receipt changed.");
                token.ThrowIfCancellationRequested();ensureCurrent();
            }
            try
            {
                var project=BenchProject.CreateWithData(parent,name,Array.Empty<string>(),prepareData:Prepare,finalizeData:Finalize);
                return new(true,false,project.Id,review.Revision,review.DraftRevision);
            }
            catch(IOException) when(Directory.Exists(destination))
            {return Existing();} // Another identical approved request may have just published. Never overwrite.
        }
    }
}
