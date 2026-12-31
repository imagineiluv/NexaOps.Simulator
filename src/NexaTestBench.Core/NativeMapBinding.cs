using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NexaEmulator.Tags;

namespace NexaTestBench.Core
{
    public enum NativeMapBindingKind { Signal, Typed }

    /// <summary>Version 1 reference only. Address, representation, points, and multiplier
    /// are intentionally absent: the selected native MAP is their sole authority.</summary>
    public sealed record NativeMapBindingReference(string Alias,string LinkId,string DeviceId,string Block,string Item,NativeMapBindingKind Kind,bool ReadOnly=false);

    /// <summary>Captured bytes supplied by the caller after explicit local path authorization.
    /// The logical MAP identity is relative; an absolute customer path is never stored here.
    /// No file-system or network access occurs in the resolver.</summary>
    public sealed class NativeMapBindingSource
    {
        public const int MaxBytes=16*1024*1024;
        private readonly byte[] _bytes;
        public NativeMapBindingSource(string linkId,string deviceId,string mapIdentity,byte[] bytes)
        {
            if(!NativeMapBindingResolver.ValidName(linkId)||!NativeMapBindingResolver.ValidName(deviceId))
                throw new ArgumentException("Explicit link and device identity required.");
            if(!ValidMapIdentity(mapIdentity))throw new ArgumentException("MAP identity must be a relative XML identifier without traversal.",nameof(mapIdentity));
            if(bytes is null||bytes.Length==0||bytes.Length>MaxBytes)throw new ArgumentException("MAP byte limit exceeded.",nameof(bytes));
            LinkId=linkId;DeviceId=deviceId;MapIdentity=mapIdentity;
            _bytes=(byte[])bytes.Clone();
            MapSha256=Bcl.ToHexString(Bcl.Sha256(_bytes)).ToLowerInvariant();
        }
        internal static bool ValidMapIdentity(string? mapIdentity)=>mapIdentity is not null&&mapIdentity.Length>0&&mapIdentity.Length<=512&&!mapIdentity.Any(char.IsControl)&&
            !mapIdentity.Any(c=>c is '\\' or ':' or '%' or '<' or '>' or '|' or '"' or '*' or '?')&&
            !mapIdentity.Split('/').Any(p=>string.IsNullOrWhiteSpace(p)||p=="."||p==".."||p.Trim()!=p||p.EndsWith(".",StringComparison.Ordinal))&&
            mapIdentity.EndsWith(".xml",StringComparison.OrdinalIgnoreCase);
        public string LinkId { get; }
        public string DeviceId { get; }
        public string MapIdentity { get; }
        public string MapSha256 { get; }
        internal int Bytes=>_bytes.Length;
        internal XDocument Parse()
        {
            var settings=new XmlReaderSettings{DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,MaxCharactersInDocument=MaxBytes};
            // Bound depth/nodes before a native parser performs descendant/group walks.
            using(var preflight=new MemoryStream(_bytes,false))
            using(var scan=XmlReader.Create(preflight,settings))
            {
                int nodes=0;
                while(scan.Read())
                    if(scan.Depth>64||++nodes>500000)throw new InvalidOperationException("Native MAP XML exceeds structural bounds.");
            }
            using var input=new MemoryStream(_bytes,false);
            using var reader=XmlReader.Create(input,settings);
            var xml=XDocument.Load(reader,LoadOptions.SetLineInfo);
            if(xml.Root?.Name.LocalName!="PLCDriver")throw new InvalidOperationException("Expected native PLCDriver MAP.");
            return xml;
        }
    }

    public sealed record NativeMapFieldEvidence(string Alias,string LinkId,string DeviceId,NativeMapBindingKind Kind,bool ReadOnly,
        string Block,string Item,string MapIdentity,string MapSha256,string Address,string Representation,int Points,double Multiplier,
        int Offset,int? BitOffset,int BlockHead,byte DeviceCode);
    public sealed record NativeMapBindingEvidence(int Version,string EffectiveBindingRevision,IReadOnlyList<NativeMapFieldEvidence> Fields);
    /// <summary>Immutable effective data for one alias. Keep this snapshot with run evidence,
    /// never re-resolve it inside the operation executor.</summary>
    public sealed class NativeMapBoundField
    {
        internal NativeMapBoundField(NativeMapBindingReference reference,NativeMapBindingSource source,
            PlcBlock block,PlcItem item,string address,PlcItemDefinition? definition,long first,long end)
        {
            Alias=reference.Alias;LinkId=reference.LinkId;DeviceId=reference.DeviceId;Kind=reference.Kind;ReadOnly=reference.ReadOnly;
            Block=reference.Block;Item=reference.Item;MapIdentity=source.MapIdentity;MapSha256=source.MapSha256;
            Address=address;Representation=item.Representation.ToString();Points=item.Points;Multiplier=item.Multiplier;
            Offset=item.Offset;BitOffset=item.IsWordBit?item.BitOffset:(int?)null;
            BlockHead=block.HeadDevice;DeviceCode=(byte)block.Device;TypedDefinition=definition;
            First=first;End=end;
        }
        internal NativeMapBoundField(NativeMapFieldEvidence evidence,PlcItemDefinition definition)
        {
            Alias=evidence.Alias;LinkId=evidence.LinkId;DeviceId=evidence.DeviceId;Kind=evidence.Kind;ReadOnly=evidence.ReadOnly;
            Block=evidence.Block;Item=evidence.Item;MapIdentity=evidence.MapIdentity;MapSha256=evidence.MapSha256;
            Address=evidence.Address;Representation=evidence.Representation;Points=evidence.Points;Multiplier=evidence.Multiplier;
            Offset=evidence.Offset;BitOffset=evidence.BitOffset;BlockHead=evidence.BlockHead;DeviceCode=evidence.DeviceCode;
            TypedDefinition=Kind==NativeMapBindingKind.Typed?definition:null;First=definition.PhysicalStart;End=definition.PhysicalEnd;
        }
        internal NativeMapFieldEvidence Evidence()=>new(Alias,LinkId,DeviceId,Kind,ReadOnly,Block,Item,MapIdentity,MapSha256,Address,
            Representation,Points,Multiplier,Offset,BitOffset,BlockHead,DeviceCode);
        public string Alias { get; }
        public string LinkId { get; }
        public string DeviceId { get; }
        public NativeMapBindingKind Kind { get; }
        public bool ReadOnly { get; }
        public string Block { get; }
        public string Item { get; }
        public string MapIdentity { get; }
        public string MapSha256 { get; }
        public string Address { get; }
        public string Representation { get; }
        public int Points { get; }
        public double Multiplier { get; }
        public int Offset { get; }
        public int? BitOffset { get; }
        public int BlockHead { get; }
        public byte DeviceCode { get; }
        [System.Text.Json.Serialization.JsonIgnore] public PlcItemDefinition? TypedDefinition { get; }
        internal long First { get; }
        internal long End { get; }

        // Migration is a comparison only. Callers must surface the result for explicit
        // confirmation before replacing legacy declarations; this API mutates nothing.
        public bool MatchesLegacySignal(string address) =>
            Kind==NativeMapBindingKind.Signal&&address is not null&&NativeMapBindingResolver.LegacyBit.IsMatch(address)&&
            DeviceAddress.TryParse(Address,out var actualDevice,out int actual)&&
            DeviceAddress.TryParse(address,out var oldDevice,out int old)&&actualDevice==oldDevice&&actual==old;
        public bool MatchesLegacyTyped(PlcItemDefinition other)
        {
            var field=TypedDefinition;
            return field is not null&&other is not null&&other.ValidationError is null&&
                field.DeviceCode==other.DeviceCode&&field.Start==other.Start&&field.BitOffset==other.BitOffset&&
                field.WordCount==other.WordCount&&field.Points==other.Points&&field.Multiplier.Equals(other.Multiplier)&&
                field.RepresentationName==other.RepresentationName&&field.ReadOnly==other.ReadOnly;
        }
    }

    public sealed class NativeMapBindingSnapshot
    {
        internal NativeMapBindingSnapshot(NativeMapBoundField[] fields,string revision)
        {
            Fields=Array.AsReadOnly(fields);EffectiveBindingRevision=revision;
        }
        public const int Version=1;
        public IReadOnlyList<NativeMapBoundField> Fields { get; }
        public string EffectiveBindingRevision { get; }
        public NativeMapBindingEvidence Evidence()=>new(Version,EffectiveBindingRevision,Array.AsReadOnly(Fields.Select(f=>f.Evidence()).ToArray()));
        public IReadOnlyList<NativeMapBoundField> ForLink(string exactLinkId)=>
            Array.AsReadOnly(Fields.Where(field=>field.LinkId==exactLinkId).ToArray());
        public bool MatchesRevision(string revision)=>string.Equals(EffectiveBindingRevision,revision,StringComparison.Ordinal);
        // Caller must take a fresh bounded, authorized read of each source before connection,
        // run or approval. Compare identity and exact raw-byte hash only; execution keeps the
        // original effective snapshot and never silently re-resolves a new address.
        public bool IsCurrent(IEnumerable<NativeMapBindingSource>? sources)
        {
            if(sources is null)return false;
            var candidates=sources.Take(65).ToArray();
            if(candidates.Length>64||candidates.Any(s=>s is null)||
                candidates.Select(s=>s.LinkId).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=candidates.Length)return false;
            return Fields.GroupBy(f=>f.LinkId,StringComparer.Ordinal).All(group=>
            {
                var field=group.First();
                var source=candidates.SingleOrDefault(s=>s.LinkId==field.LinkId);
                return source is not null&&source.DeviceId==field.DeviceId&&source.MapIdentity==field.MapIdentity&&source.MapSha256==field.MapSha256;
            });
        }
    }

    /// <summary>Native parser owns radix, item groups, offset normalization and representation.
    /// This layer rejects missing/ambiguous references and native tolerant fallback for the
    /// exact chosen item before admitting it into a read-only snapshot.</summary>
    public static class NativeMapBindingResolver
    {
        internal static readonly Regex LegacyBit=new(@"^(?:(?:SM|M|L)[0-9]{1,7}|[XYB][0-9A-F]{1,6})\z",RegexOptions.CultureInvariant);
        internal static bool ValidName(string? name)=>name is not null&&name.Length<=160&&
            !string.IsNullOrWhiteSpace(name)&&name.Trim()==name&&!name.Any(c=>char.IsControl(c)||c is '\\' or '/' or ':' or '%');
        private static bool IsElement(XElement e,string kind)=>string.Equals(e.Name.LocalName,kind,StringComparison.OrdinalIgnoreCase);
        // Native reader accepts case-folded attribute/child names and Key aliases. Index those
        // possible identities solely to detect ambiguity; only canonical exact attributes may bind.
        private static string? PossibleValue(XElement e,string key)=>
            e.Attributes().FirstOrDefault(a=>string.Equals(a.Name.LocalName,key,StringComparison.OrdinalIgnoreCase))?.Value??
            e.Elements().FirstOrDefault(c=>IsElement(c,key)&&!c.HasElements)?.Value;
        private static string? PossibleName(XElement e)=>(PossibleValue(e,"Name")??PossibleValue(e,"Key"))?.Trim();
        private static bool OnlyAttributes(XElement element,params string[] allowed)=>
            element.Attributes().All(a=>a.IsNamespaceDeclaration||a.Name.Namespace==XNamespace.None&&allowed.Contains(a.Name.LocalName,StringComparer.Ordinal));
        private static InvalidOperationException Invalid(string alias,string reason)=>new("Native MAP binding "+alias+": "+reason);
        private sealed class Parsed
        {
            private readonly Dictionary<string,XElement[]> _rawBlocks,_groups;
            private readonly Dictionary<string,PlcBlock> _nativeBlocks;
            private readonly Dictionary<string,ParsedBlock> _selected=new(StringComparer.Ordinal);
            public Parsed(NativeMapBindingSource source,XDocument xml,MapReadResult native)
            {
                Source=source;
                _rawBlocks=Index(xml.Descendants().Where(e=>IsElement(e,"Block")&&PossibleValue(e,"DeviceCode") is not null));
                _groups=Index(xml.Descendants().Where(e=>IsElement(e,"ItemGroup")&&
                    !e.Ancestors().Any(a=>IsElement(a,"Block"))&&e.Elements().Any(c=>IsElement(c,"Item"))));
                _nativeBlocks=native.Blocks.ToDictionary(b=>b.Name,StringComparer.Ordinal);
            }
            public NativeMapBindingSource Source { get; }
            public ParsedBlock Block(string name,string alias)
            {
                if(_selected.TryGetValue(name,out var cached))return cached;
                if(!_rawBlocks.TryGetValue(name,out var blocks)||blocks.Length!=1||(string?)blocks[0].Attribute("Name")!=name)
                    throw Invalid(alias,"Referenced block must match the exact, unambiguous MAP name.");
                var raw=blocks[0];
                if(!OnlyAttributes(raw,"Name","DeviceCode","HeadDevice","Points","Description","Comment","Note")||
                    raw.Attribute("HeadDevice") is null||raw.Attribute("Points") is null||raw.Name.LocalName!="Block"||
                    raw.Elements().Any(e=>e.Name.LocalName is not ("Item" or "ItemGroup" or "Description" or "Comment" or "Note")))
                    throw Invalid(alias,"Unsupported or implicit native block declaration.");
                if(!_nativeBlocks.TryGetValue(name,out var native))throw Invalid(alias,"The native parser rejected the selected block.");
                var items=raw.Elements().Where(e=>IsElement(e,"Item")).ToList();
                foreach(var group in raw.Elements().Where(e=>IsElement(e,"ItemGroup")))
                {
                    if(group.Elements().Any(e=>IsElement(e,"Item")))
                    {items.AddRange(group.Elements().Where(e=>IsElement(e,"Item")));continue;}
                    string? groupName=(string?)group.Attribute("Name");
                    if(!ValidName(groupName)||!OnlyAttributes(group,"Name","Description","Comment","Note")||!_groups.TryGetValue(groupName!,out var definitions)||definitions.Length!=1||
                        (string?)definitions[0].Attribute("Name")!=groupName)
                        throw Invalid(alias,"Missing or ambiguous native item-group reference.");
                    items.AddRange(definitions[0].Elements().Where(e=>IsElement(e,"Item")));
                    if(items.Count>50000)throw Invalid(alias,"Expanded native block exceeds item bound.");
                }
                if(items.Count>50000)throw Invalid(alias,"Expanded native block exceeds item bound.");
                cached=new ParsedBlock(native,Index(items),native.Items.ToDictionary(i=>i.Name,StringComparer.Ordinal));
                _selected.Add(name,cached);return cached;
            }
            private static Dictionary<string,XElement[]> Index(IEnumerable<XElement> entries)=>
                entries.Select(e=>(Element:e,Name:PossibleName(e))).Where(e=>!string.IsNullOrEmpty(e.Name)).GroupBy(e=>e.Name!,StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(g=>g.Key,g=>g.Select(e=>e.Element).ToArray(),StringComparer.OrdinalIgnoreCase);
        }
        private sealed record ParsedBlock(PlcBlock Block,Dictionary<string,XElement[]> RawItems,Dictionary<string,PlcItem> NativeItems);
        public static NativeMapBindingSnapshot Capture(IEnumerable<NativeMapBindingReference> references,IEnumerable<NativeMapBindingSource> sources)
        {
            if(references is null)throw new ArgumentNullException(nameof(references));
            if(sources is null)throw new ArgumentNullException(nameof(sources));
            var refs=references.Take(50001).ToArray();var src=sources.Take(65).ToArray();
            if(refs.Length==0||refs.Length>50000||src.Length==0||src.Length>64||src.Any(s=>s is null)||src.Sum(s=>(long)s.Bytes)>64L*1024*1024)
                throw new InvalidOperationException("Native MAP source or binding bounds exceeded.");
            if(refs.Any(r=>r is null||!ValidName(r.Alias)||!ValidName(r.LinkId)||!ValidName(r.DeviceId)||!ValidName(r.Block)||!ValidName(r.Item)||
                !Enum.IsDefined(typeof(NativeMapBindingKind),r.Kind)||r.Kind==NativeMapBindingKind.Signal&&r.ReadOnly)||
                refs.Select(r=>r.Alias).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=refs.Length)
                throw new InvalidOperationException("Native MAP aliases and exact identifiers must be unique and valid.");
            // One transport link owns exactly one native device source. Never use the first
            // match or select another device when a source is ambiguous or unavailable.
            if(src.Select(s=>s.LinkId).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=src.Length)
                throw new InvalidOperationException("Native MAP source identity is ambiguous for a link.");
            var parsed=new Dictionary<string,Parsed>(StringComparer.Ordinal);
            var fields=new List<NativeMapBoundField>();
            foreach(var reference in refs.OrderBy(r=>r.Alias,StringComparer.Ordinal))
            {
                if(!parsed.TryGetValue(reference.LinkId,out var map))
                {
                    var source=src.SingleOrDefault(s=>s.LinkId==reference.LinkId&&s.DeviceId==reference.DeviceId)
                        ??throw Invalid(reference.Alias,"Exact link/device MAP source is missing.");
                    try
                    {
                        var xml=source.Parse();
                        map=new Parsed(source,xml,PlcMapReader.Read(xml));parsed.Add(reference.LinkId,map);
                    }
                    catch(Exception error) when(error is XmlException or ArgumentException or FormatException or OverflowException)
                    {throw Invalid(reference.Alias,"Invalid or unsupported native MAP XML.");}
                }
                if(map.Source.DeviceId!=reference.DeviceId)throw Invalid(reference.Alias,"Native device mismatch.");
                fields.Add(Resolve(reference,map));
            }
            CheckOverlaps(fields);
            return new NativeMapBindingSnapshot(fields.ToArray(),Fingerprint(fields));
        }

        private static void CheckOverlaps(IEnumerable<NativeMapBoundField> fields)
        {
            foreach(var group in fields.Where(f=>!f.ReadOnly).GroupBy(f=>(f.LinkId,f.DeviceCode)))
            {
                long end=-1;
                foreach(var field in group.OrderBy(f=>f.First))
                {
                    if(field.First<end)throw Invalid(field.Alias,"Overlapping physical MAP aliases.");
                    end=field.End;
                }
            }
        }
        // For historical evidence ONLY. This method validates structure and digest, not
        // authority to perform hardware I/O. ProfileFile.ReadHistoricalMap sets the lock.
        internal static NativeMapBindingSnapshot Restore(NativeMapBindingEvidence evidence)
        {
            if(evidence is null||evidence.Version!=NativeMapBindingSnapshot.Version||evidence.Fields is null||
                evidence.Fields.Count<1||evidence.Fields.Count>50000||!Digest(evidence.EffectiveBindingRevision))
                throw new InvalidOperationException("Invalid historical MAP binding evidence.");
            var fields=new List<NativeMapBoundField>();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var f in evidence.Fields.OrderBy(x=>x?.Alias,StringComparer.Ordinal))
            {
                if(f is null||!ValidName(f.Alias)||!ValidName(f.LinkId)||!ValidName(f.DeviceId)||!ValidName(f.Block)||!ValidName(f.Item)||
                    !names.Add(f.Alias)||!NativeMapBindingSource.ValidMapIdentity(f.MapIdentity)||!Digest(f.MapSha256)||
                    !Enum.IsDefined(typeof(NativeMapBindingKind),f.Kind)||f.Offset<0||f.BlockHead<0||f.BitOffset<0||f.Address is null)
                    throw new InvalidOperationException("Invalid historical MAP field.");
                var value=new PlcItemDefinition(f.Address,f.Representation,f.Points,f.Multiplier,f.ReadOnly);
                if(value.ValidationError is not null||value.DeviceCode!=f.DeviceCode||
                    f.Kind==NativeMapBindingKind.Signal&&(!value.IsBitDevice||f.Points!=1||f.ReadOnly||!LegacyBit.IsMatch(f.Address))||
                    (f.BitOffset is int bit? !value.IsWordBit||value.Start!=(long)f.BlockHead+f.Offset+bit/16||value.BitOffset!=bit%16:
                        value.IsWordBit||value.Start!=(long)f.BlockHead+f.Offset))
                    throw new InvalidOperationException("Invalid historical MAP field semantics.");
                fields.Add(new NativeMapBoundField(f,value));
            }
            CheckOverlaps(fields);
            if(fields.GroupBy(f=>(f.LinkId,f.DeviceId,f.MapIdentity)).Any(g=>g.Select(f=>f.MapSha256).Distinct(StringComparer.Ordinal).Count()!=1))throw new InvalidOperationException("Historical MAP source identities disagree.");
            string revision=Fingerprint(fields);
            if(revision!=evidence.EffectiveBindingRevision)throw new InvalidOperationException("Historical MAP fingerprint mismatch.");
            return new NativeMapBindingSnapshot(fields.ToArray(),revision);
        }
        private static bool Digest(string? text)=>text is not null&&text.Length==64&&text.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
        private static NativeMapBoundField Resolve(NativeMapBindingReference reference,Parsed map)
        {
            string alias=reference.Alias;
            var parsedBlock=map.Block(reference.Block,alias);
            var block=parsedBlock.Block;
            if(!parsedBlock.RawItems.TryGetValue(reference.Item,out var items)||items.Length!=1||(string?)items[0].Attribute("Name")!=reference.Item)
                throw Invalid(alias,"Referenced item must match the exact, unambiguous MAP name.");
            var raw=items[0];
            if(!OnlyAttributes(raw,"Name","Offset","Points","Representation","Multiplier","Description","Comment","Note")||
                raw.HasElements||raw.Name.LocalName!="Item"||raw.Attribute("Offset") is null||raw.Attribute("Points") is null)
                throw Invalid(alias,"Unsupported or implicit native item declaration.");
            if(!parsedBlock.NativeItems.TryGetValue(reference.Item,out var item))
                throw Invalid(alias,"The native parser rejected the selected field.");
            if((string?)raw.Attribute("Representation")!=item.Representation.ToString()||
                !Bcl.IsFinite(item.Multiplier)||item.Multiplier==0||
                raw.Attribute("Multiplier") is XAttribute multiplier&&
                    (!double.TryParse(multiplier.Value,NumberStyles.Float,CultureInfo.InvariantCulture,out double scale)||!scale.Equals(item.Multiplier)))
                throw Invalid(alias,"Representation or multiplier would rely on a native fallback.");
            long firstBit=(long)item.Offset*16+Math.Max(item.BitOffset,0);
            long offset=item.IsWordBit?firstBit/16:item.Offset;
            long endOffset=item.IsWordBit?(firstBit+item.Points+15)/16:(long)item.Offset+item.Points;
            long start=(long)block.HeadDevice+offset;
            if(start<0||start>0xFFFFFF||endOffset<=offset||endOffset>block.Points||
                (long)block.HeadDevice+endOffset-1>0xFFFFFF||item.IsWordBit&&firstBit>int.MaxValue)
                throw Invalid(alias,"Selected field exceeds its native block or device address range.");
            string address=block.ItemAddress(item);
            PlcItemDefinition? definition=null;
            if(reference.Kind==NativeMapBindingKind.Signal)
            {
                if(!block.IsBitDevice||item.IsWordBit||item.Representation!=ItemRepresentation.BIT||
                    item.Points!=1||item.Multiplier!=1||!LegacyBit.IsMatch(address))
                    throw Invalid(alias,"Signal needs one unscaled native bit-device item.");
            }
            else
            {
                if(block.IsBitDevice&&item.Representation!=ItemRepresentation.BIT||!block.IsBitDevice&&item.IsWordBit!=(item.Representation==ItemRepresentation.BIT)||
                    item.IsWordBit&&(string?)raw.Attribute("Points")!=item.Points.ToString(CultureInfo.InvariantCulture)+":"+item.Points.ToString(CultureInfo.InvariantCulture))
                    throw Invalid(alias,"Typed binding needs an explicit native field; word-bit Points must specify equal driver/emulator bit counts.");
                definition=new PlcItemDefinition(address,item.Representation.ToString(),item.Points,item.Multiplier,reference.ReadOnly);
                if(definition.ValidationError is not null)throw Invalid(alias,"Native typed field is unsupported.");
            }
            long first=block.IsBitDevice?start:item.IsWordBit?(long)block.HeadDevice*16+firstBit:start*16;
            long end=first+(block.IsBitDevice||item.IsWordBit?item.Points:(long)definition!.WordCount*16);
            return new NativeMapBoundField(reference,map.Source,block,item,address,definition,first,end);
        }

        private static string Fingerprint(IEnumerable<NativeMapBoundField> fields)
        {
            // Length-delimited UTF8 + invariant scalar encoding; no public path or original
            // XML bytes enter evidence. Order is canonical before this function is called.
            using var stream=new MemoryStream();
            using(var writer=new BinaryWriter(stream,new UTF8Encoding(false,true),true))
            {
                writer.Write("nexa-native-map-binding");writer.Write(NativeMapBindingSnapshot.Version);
                foreach(var f in fields)
                {
                    writer.Write(f.Alias);writer.Write(f.LinkId);writer.Write(f.DeviceId);writer.Write(f.MapIdentity);
                    writer.Write(f.MapSha256);writer.Write(f.Block);writer.Write(f.Item);writer.Write((int)f.Kind);writer.Write(f.ReadOnly);
                    writer.Write(f.Address);writer.Write(f.Representation);writer.Write(f.Points);
                    writer.Write(f.Multiplier);writer.Write(f.Offset);writer.Write(f.BitOffset??-1);writer.Write(f.BlockHead);writer.Write(f.DeviceCode);
                }
            }
            return Bcl.ToHexString(Bcl.Sha256(stream.ToArray())).ToLowerInvariant();
        }
    }
}
