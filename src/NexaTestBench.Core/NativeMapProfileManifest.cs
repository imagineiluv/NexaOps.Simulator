using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace NexaTestBench.Core
{
    internal sealed class NativeMapLocalPathException:InvalidOperationException
    {internal NativeMapLocalPathException(string message):base(message){}}

    internal sealed class NativeMapProfileManifest
    {
        private NativeMapProfileManifest(string linkId,string deviceId,string identity,NativeMapBindingReference[] references)
        {LinkId=linkId;DeviceId=deviceId;Identity=identity;References=references;}
        internal string LinkId {get;}
        internal string DeviceId {get;}
        internal string Identity {get;}
        internal NativeMapBindingReference[] References {get;}

        internal static NativeMapProfileManifest? Read(JsonElement root)
        {
            if(root.ValueKind!=JsonValueKind.Object||!root.TryGetProperty("nativePlcBindings",out var manifest))return null;
            if(!Keys(manifest,"version","references")||!manifest.TryGetProperty("version",out var version)||
                version.ValueKind!=JsonValueKind.Number||!version.TryGetInt32(out int v)||v!=1||
                !manifest.TryGetProperty("references",out var refs)||refs.ValueKind!=JsonValueKind.Array||
                refs.GetArrayLength()<1||refs.GetArrayLength()>5000)
                throw new InvalidOperationException("Native MAP binding v1 requires bounded explicit references.");
            foreach(string name in new[]{"signals","plcItems"})
                if(root.TryGetProperty(name,out var raw)&&(raw.ValueKind!=JsonValueKind.Object||raw.EnumerateObject().Any()))
                    throw new InvalidOperationException("A canonical MAP profile may not duplicate legacy signals or plcItems.");
            if(!root.TryGetProperty("links",out var links)||links.ValueKind!=JsonValueKind.Array)
                throw new InvalidOperationException("A canonical MAP profile requires an explicit PLC link.");
            var signalLinks=links.EnumerateArray().Where(l=>l.ValueKind==JsonValueKind.Object&&l.TryGetProperty("signals",out var s)&&s.ValueKind==JsonValueKind.True).ToArray();
            if(signalLinks.Length!=1||Text(signalLinks[0],"kind")!="mc3e")
                throw new InvalidOperationException("Canonical MAP v1 supports exactly one signal-carrying MC3E link.");
            string linkId=Text(signalLinks[0],"id")??"",identity=Text(signalLinks[0],"nativeDefinition")??"";
            // v1 uses a single file beside the explicitly selected profile. No path override or default.
            if(!NativeMapBindingResolver.ValidName(linkId)||!NativeMapBindingSource.ValidMapIdentity(identity)||identity.Contains('/'))
                throw new InvalidOperationException("Canonical MAP requires one explicit profile-relative XML filename.");
            var references=new List<NativeMapBindingReference>();
            foreach(var r in refs.EnumerateArray())
            {
                if(!Keys(r,"alias","linkId","deviceId","block","item","kind","readOnly"))
                    throw new InvalidOperationException("Unknown canonical MAP reference field.");
                string? alias=Text(r,"alias"),link=Text(r,"linkId"),device=Text(r,"deviceId"),block=Text(r,"block"),item=Text(r,"item"),kind=Text(r,"kind");
                bool readOnly=false;
                if(r.TryGetProperty("readOnly",out var ro))
                {
                    if(ro.ValueKind is not (JsonValueKind.True or JsonValueKind.False))throw new InvalidOperationException("readOnly must be boolean.");
                    readOnly=ro.GetBoolean();
                }
                if(link!=linkId||!NativeMapBindingResolver.ValidName(alias)||!NativeMapBindingResolver.ValidName(device)||
                    !NativeMapBindingResolver.ValidName(block)||!NativeMapBindingResolver.ValidName(item)||kind is not ("signal" or "typed")||
                    kind=="signal"&&readOnly)
                    throw new InvalidOperationException("Canonical MAP reference must name the exact link, device, alias and native item.");
                references.Add(new NativeMapBindingReference(alias!,linkId,device!,block!,item!,kind=="signal"?NativeMapBindingKind.Signal:NativeMapBindingKind.Typed,readOnly));
            }
            if(references.Select(r=>r.DeviceId).Distinct(StringComparer.Ordinal).Count()!=1||
                references.Select(r=>r.Alias).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=references.Count)
                throw new InvalidOperationException("Canonical MAP v1 requires one device and unique aliases.");
            return new NativeMapProfileManifest(linkId,references[0].DeviceId,identity,references.ToArray());
        }

        internal NativeMapBindingSnapshot Capture(IEnumerable<NativeMapBindingSource> sources)
        {
            var actual=sources.Take(2).ToArray();
            if(actual.Length!=1||actual[0] is null||actual[0].LinkId!=LinkId||actual[0].DeviceId!=DeviceId||actual[0].MapIdentity!=Identity)
                throw new InvalidOperationException("The exact canonical MAP link/device/source is missing or differs from the profile.");
            return NativeMapBindingResolver.Capture(References,actual);
        }
        internal bool Matches(NativeMapBindingSnapshot snapshot)
        {
            if(snapshot.Fields.Count!=References.Length)return false;
            var byAlias=snapshot.Fields.ToDictionary(f=>f.Alias,StringComparer.Ordinal);
            return References.All(r=>byAlias.TryGetValue(r.Alias,out var f)&&f.LinkId==LinkId&&f.DeviceId==DeviceId&&
                f.MapIdentity==Identity&&f.Block==r.Block&&f.Item==r.Item&&f.Kind==r.Kind&&f.ReadOnly==r.ReadOnly);
        }

        // Explicit local companion only. Do not follow network shares, mapped network drives,
        // directory junctions, reparse/symlinks, ADS, environment expansions or alternate roots.
        internal NativeMapBindingSource ReadLocal(string profilePath)
        {
            string full=Path.GetFullPath(profilePath);
            string folder=Path.GetDirectoryName(full)??throw new NativeMapLocalPathException("Invalid profile location.");
            string root=Path.GetPathRoot(full)??"";
            if(full.StartsWith(@"\\",StringComparison.Ordinal)||root.Length!=3||root[1]!=':'||
                new DriveInfo(root).DriveType!=DriveType.Fixed)
                throw new NativeMapLocalPathException("Canonical MAP companion must reside on a local fixed drive.");
            string path=Path.Combine(folder,Identity);
            for(DirectoryInfo? d=new DirectoryInfo(folder);d is not null;d=d.Parent)
                if(!d.Exists)throw new DirectoryNotFoundException("Canonical MAP directory missing.");
                else if(d.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new NativeMapLocalPathException("Canonical MAP companion cannot traverse linked directories.");
            if(File.GetAttributes(full).HasFlag(FileAttributes.ReparsePoint)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new NativeMapLocalPathException("Canonical MAP companion cannot be a linked file.");
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
            if(input.Length<1||input.Length>NativeMapBindingSource.MaxBytes)throw new InvalidOperationException("Canonical MAP file exceeds its byte bound.");
            var bytes=new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
            if(input.ReadByte()!=-1)throw new InvalidOperationException("Canonical MAP changed during capture.");
            if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new NativeMapLocalPathException("Canonical MAP file changed into a linked file.");
            return new NativeMapBindingSource(LinkId,DeviceId,Identity,bytes);
        }

        private static bool Keys(JsonElement e,params string[] allowed)=>e.ValueKind==JsonValueKind.Object&&
            e.EnumerateObject().All(p=>allowed.Contains(p.Name,StringComparer.Ordinal));
        private static string? Text(JsonElement e,string name)=>e.ValueKind==JsonValueKind.Object&&
            e.TryGetProperty(name,out var value)&&value.ValueKind==JsonValueKind.String?value.GetString():null;
    }
}
