using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using NexaGEM.Abstractions;
using NexaSimulator.Secs;

namespace NexaTestBench.Core
{
    public sealed record NativeSecsLiteralCheck(string Name, string Expected, string Actual, bool Matches);
    public sealed record NativeSecsObservation(bool Valid, IReadOnlyList<KeyValuePair<string,string>> Fields,
        IReadOnlyList<NativeSecsLiteralCheck> Literals, string? Problem);

    /// <summary>Bounded local execution snapshot of one explicitly selected native receive definition.</summary>
    public sealed class NativeSecsShapeContract
    {
        public const int SnapshotCharsLimit = 65536;
        private const int ScalarLimit = 4096;
        private const int ActualCharsLimit = 1024 * 1024;
        private static readonly Regex Hash = new(@"^[0-9a-f]{64}\z",RegexOptions.CultureInvariant);
        private static readonly Regex Name = new(@"^[\p{L}_][\p{L}\p{N}_]{0,63}\z",RegexOptions.CultureInvariant);
        private readonly SmdMessage _native;
        private readonly JsonNode _descriptor;

        private NativeSecsShapeContract(string sourceSha256,string selector,string snapshot,bool values,SmdMessage native,JsonNode descriptor,SecsShape shape)
        {
            SourceSha256=sourceSha256;Selector=selector;Snapshot=snapshot;SnapshotSha256=Digest(snapshot);
            Values=values;_native=native;_descriptor=descriptor;Shape=shape;
        }

        public string SourceSha256 { get; }
        public string Selector { get; }
        public string SnapshotSha256 { get; }
        public string Snapshot { get; }
        public bool Values { get; }
        public SecsShape Shape { get; }
        public JsonNode Descriptor => _descriptor.DeepClone();
        public string Code => _native.SxFy;
        public byte Stream => _native.Stream;
        public byte Function => _native.Function;
        public string Direction => _native.Direction;
        public bool Wait => _native.Wait;

        /// <summary>Wire direction is determined by the explicit local SECS role, not TCP listen/dial.</summary>
        public bool AllowsIncomingTo(string? localSecsRole) => localSecsRole switch
        {
            "host" => Direction is "H<-E" or "H<->E",
            "equipment" => Direction is "H->E" or "H<->E",
            _ => false
        };

        public JsonObject ToJson() => new()
        {
            ["sourceSha256"]=SourceSha256,["selector"]=Selector,["snapshotSha256"]=SnapshotSha256,
            ["snapshot"]=Snapshot,["values"]=Values
        };

        public bool CompatibleWith(SecsShape? declared) => declared is not null && Same(Shape,declared);
        private static bool Same(SecsShape a,SecsShape b)
        {
            if (a.RepeatItem is SecsShape repeat)
                return b.RepeatItem is SecsShape other && a.RepeatName==b.RepeatName && a.MinimumRepeat==b.MinimumRepeat &&
                    a.MaximumRepeat==b.MaximumRepeat && Same(repeat,other);
            if (a.Items is { } items)
                return b.Items is { } list && items.Count==list.Count && items.Zip(list).All(pair=>Same(pair.First,pair.Second));
            return b.Items is null && b.RepeatItem is null && a.Name==b.Name && a.Type==b.Type;
        }

        public static bool TryCreate(string selectedSmd,string sourceSha256,string selector,bool values,
            out NativeSecsShapeContract? contract,out string? problem)
        {
            contract=null;problem=null;
            if (selectedSmd is null || selectedSmd.Length>SnapshotCharsLimit || Encoding.UTF8.GetByteCount(selectedSmd)>SnapshotCharsLimit || sourceSha256 is null || !Hash.IsMatch(sourceSha256) ||
                string.IsNullOrWhiteSpace(selector) || selector.Length>160 || selector.Any(char.IsControl))
            {problem="Invalid selected native SMD source or provenance.";return false;}
            try
            {
                var settings=new XmlReaderSettings { DtdProcessing=DtdProcessing.Prohibit,XmlResolver=null,
                    MaxCharactersInDocument=SnapshotCharsLimit,MaxCharactersFromEntities=0,IgnoreComments=true,IgnoreProcessingInstructions=true };
                XDocument doc;
                using(var reader=XmlReader.Create(new StringReader(selectedSmd),settings))doc=XDocument.Load(reader);
                if(doc.Root is not XElement root || root.Name!="SECSMessage" || root.HasAttributes || root.Elements().Count()!=1)
                    throw new InvalidOperationException();
                XElement message=root.Elements().Single();
                if(message.Elements("Header").Count()!=1 || message.Elements("DataItem").Count()!=1)
                    throw new InvalidOperationException();
                XElement header=message.Element("Header")!,body=message.Element("DataItem")!;
                string[] headerFields={"MessageName","Stream","Function","Direction","Wait"};
                if(headerFields.Any(key=>header.Elements(key).Count()!=1 || header.Element(key)!.HasElements) || body.Elements().Count()!=1)
                    throw new InvalidOperationException();
                SmdMessage native=SmdFile.Parse(root.ToString(SaveOptions.DisableFormatting)).Messages.Single();
                if(native.Name!=selector || native.Stream>127 || native.Function==0 || native.Direction is not ("H->E" or "H<-E" or "H<->E") ||
                    !bool.TryParse(header.Element("Wait")!.Value.Trim(),out bool wait) || wait!=native.Wait || native.Body is null)
                    throw new InvalidOperationException();
                int visited=0;
                var tree=Canonical(body.Elements().Single(),native.Body,false,0);
                var snapshot=new XElement("SECSMessage",new XElement("Message",
                    new XElement("Header",new XElement("MessageName",native.Name),new XElement("Stream",native.Stream),
                        new XElement("Function",native.Function),new XElement("Direction",native.Direction),new XElement("Wait",native.Wait?"True":"False")),
                    new XElement("DataItem",tree.Xml))).ToString(SaveOptions.DisableFormatting);
                if(snapshot.Length>SnapshotCharsLimit || Encoding.UTF8.GetByteCount(snapshot)>SnapshotCharsLimit || SecsShape.Read(JsonSerializer.SerializeToElement(tree.Descriptor)) is not { HasRepeats:true } shape)
                    throw new InvalidOperationException();
                SmdMessage selected=SmdFile.Parse(snapshot).Messages.Single();
                contract=new NativeSecsShapeContract(sourceSha256,selector,snapshot,values,selected,tree.Descriptor,shape);
                return true;

                (XElement Xml,JsonNode Descriptor) Canonical(XElement raw,SmdItem item,bool underRepeat,int depth)
                {
                    if(++visited>SecsShape.ExpansionNodeLimit || depth>SecsShape.RepeatDepthLimit ||
                        raw.Name.Namespace!=XNamespace.None || raw.Attributes().Any(a=>a.Name.Namespace!=XNamespace.None ||
                            a.Name.LocalName is not ("ItemName" or "Count" or "Fixed" or "Repeat")))
                        throw new InvalidOperationException();
                    if(!int.TryParse((string?)raw.Attribute("Count"),NumberStyles.None,CultureInfo.InvariantCulture,out int count) ||
                        count<0 || count>ScalarLimit || !bool.TryParse((string?)raw.Attribute("Fixed"),out bool fixedCount) ||
                        item.Count!=count || item.Fixed!=fixedCount)
                        throw new InvalidOperationException();
                    if(raw.Attribute("Repeat") is XAttribute marker &&
                        (!item.IsList || !bool.TryParse(marker.Value,out bool repeatFlag) || (repeatFlag && fixedCount)))
                        throw new InvalidOperationException();
                    XElement node=new(item.Format,new XAttribute("Count",count),new XAttribute("Fixed",fixedCount?"True":"False"));
                    if(item.Name.Length>0)node.SetAttributeValue("ItemName",item.Name);
                    if(item.IsList)
                    {
                        if(raw.Elements().Count()!=item.Children.Count || (fixedCount && count!=item.Children.Count))
                            throw new InvalidOperationException();
                        if(item.Repeats)
                        {
                            if(!Name.IsMatch(item.Name) || item.Children.Count==0 || item.Children.Count>SecsShape.RepeatLimit)
                                throw new InvalidOperationException();
                            var instances=raw.Elements().Zip(item.Children).Select(pair=>Canonical(pair.First,pair.Second,true,depth+1)).ToArray();
                            if(instances.Skip(1).Any(i=>!XNode.DeepEquals(instances[0].Xml,i.Xml)||!JsonNode.DeepEquals(instances[0].Descriptor,i.Descriptor)))
                                throw new InvalidOperationException();
                            node.SetAttributeValue("Count",1);node.SetAttributeValue("Repeat","True");
                            node.Add(instances[0].Xml);
                            return (node,new JsonObject { ["repeat"]=item.Name,["min"]=0,["max"]=SecsShape.RepeatLimit,["item"]=instances[0].Descriptor });
                        }
                        var children=raw.Elements().Zip(item.Children).Select(pair=>Canonical(pair.First,pair.Second,underRepeat,depth+1)).ToArray();
                        node.Add(children.Select(c=>c.Xml));
                        return (node,new JsonArray(children.Select(c=>(JsonNode?)c.Descriptor).ToArray()));
                    }
                    if(raw.HasElements || !Name.IsMatch(item.Name) || item.Format is not ("A" or "B" or "BOOLEAN" or "U1" or "U2" or "U4" or "U8" or "I1" or "I2" or "I4" or "I8" or "F4" or "F8") ||
                        (item.Format=="A" ? fixedCount && count==0 : !fixedCount || count!=1))
                        throw new InvalidOperationException();
                    if(values&&!underRepeat)
                    {
                        // The native comparator ignores placeholders and empty values. A values:true literal
                        // contract must state a representable explicit outside-repeat value, never silently skip.
                        if(item.HasPlaceholder || item.Value.Length==0 || item.Value.Length>ScalarLimit || !Scalar(item,item.ToItem()))
                            throw new InvalidOperationException();
                        node.Value=item.Value;
                    }
                    string type=item.Format=="A" && fixedCount ? "A"+count.ToString(CultureInfo.InvariantCulture) : item.Format;
                    return(node,JsonValue.Create(item.Name+":"+type)!);
                }
            }
            catch(Exception error) when(error is XmlException or SmdException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
            {problem="Native receive definition is malformed, ambiguous, unsupported or outside safety limits.";return false;}
        }

        public static bool TryRead(JsonElement json,bool values,out NativeSecsShapeContract? contract,out string? problem)
        {
            contract=null;problem="Native receive snapshot/provenance is invalid or changed.";
            if(json.ValueKind!=JsonValueKind.Object)return false;
            var fields=json.EnumerateObject().ToArray();
            if(fields.Length!=5 || !new HashSet<string>(fields.Select(f=>f.Name),StringComparer.Ordinal).SetEquals(
                new[]{"sourceSha256","selector","snapshotSha256","snapshot","values"}) ||
                !json.TryGetProperty("values",out JsonElement flag) || flag.ValueKind!=(values?JsonValueKind.True:JsonValueKind.False))return false;
            string? source=Read("sourceSha256"),selector=Read("selector"),snapshot=Read("snapshot"),hash=Read("snapshotSha256");
            if(source is null || selector is null || snapshot is null || snapshot.Length>SnapshotCharsLimit || Encoding.UTF8.GetByteCount(snapshot)>SnapshotCharsLimit || hash is null ||
                hash!=Digest(snapshot) || !TryCreate(snapshot,source,selector,values,out var read,out _) || read is null ||
                snapshot!=read.Snapshot || hash!=read.SnapshotSha256)return false;
            contract=read;problem=null;return true;
            string? Read(string field) => json.TryGetProperty(field,out JsonElement item)&&item.ValueKind==JsonValueKind.String?item.GetString():null;
        }

        /// <summary>Actual wire observation. A failed structural check never yields named known fields.</summary>
        public NativeSecsObservation Observe(Item? actual)
        {
            var fields=new List<KeyValuePair<string,string>>();
            var literals=new List<NativeSecsLiteralCheck>();
            int nodes=0,chars=0;
            try
            {
                if(actual is null || _native.Body is null || !Visit(_native.Body,actual,"",false,0))
                    return Failed("Received body does not match the bounded native SMD shape.");
                bool matches=SmdCheck.Compare(actual,_native.Body,Values).Count==0 && literals.All(l=>l.Matches);
                return new(matches,fields.ToArray(),literals.ToArray(),matches?null:"Native SMD literal assertion did not match.");
            }
            catch(Exception error) when(error is SmdException or InvalidOperationException or ArgumentException or FormatException or OverflowException)
            {return Failed("Received body could not be safely observed.");}

            bool Visit(SmdItem definition,Item item,string prefix,bool underRepeat,int depth)
            {
                if(++nodes>SecsShape.ExpansionNodeLimit || depth>SecsShape.RepeatDepthLimit || item.Format!=definition.SecsFormat)return false;
                if(definition.IsList)
                {
                    if(definition.Repeats)
                    {
                        if(item.Count>SecsShape.RepeatLimit || definition.Children.Count!=1)return false;
                        string path=prefix+definition.Name;
                        fields.Add(new(path+".#",item.Count.ToString(CultureInfo.InvariantCulture)));
                        for(int i=0;i<item.Count;i++)
                            if(!Visit(definition.Children[0],item.Items[i],path+"["+(i+1).ToString(CultureInfo.InvariantCulture)+"].",true,depth+1))return false;
                        return true;
                    }
                    if(item.Count!=definition.Children.Count)return false;
                    for(int i=0;i<item.Count;i++)if(!Visit(definition.Children[i],item.Items[i],prefix,underRepeat,depth+1))return false;
                    return true;
                }
                if(!Scalar(definition,item))return false;
                string value=TextOf(item);
                if(value.Length>ScalarLimit || chars>ActualCharsLimit-value.Length)return false;
                chars+=value.Length;
                string name=prefix+definition.Name;
                fields.Add(new(name,value));
                if(Values&&!underRepeat)
                {
                    Item expected=definition.ToItem();
                    literals.Add(new(name,TextOf(expected),value,expected.Equals(item)));
                }
                return true;
            }

            static NativeSecsObservation Failed(string reason)=>new(false,Array.Empty<KeyValuePair<string,string>>(),Array.Empty<NativeSecsLiteralCheck>(),reason);
        }

        private static bool Scalar(SmdItem definition,Item item)
        {
            if(item.Format!=definition.SecsFormat)return false;
            if(item.Format==SecsFormat.ASCII)
            {
                int count=definition.Count??0;
                if(item.Count>ScalarLimit || count>0 && (definition.Fixed?item.Count!=count:item.Count>count))return false;
                return item.GetString().All(ch=>ch is >= ' ' and <= '~');
            }
            if(item.Count!=1)return false;
            return item.Format switch
            {
                SecsFormat.F4=>!float.IsNaN(item.GetValue<float>())&&!float.IsInfinity(item.GetValue<float>()),
                SecsFormat.F8=>!double.IsNaN(item.GetValue<double>())&&!double.IsInfinity(item.GetValue<double>()),
                _=>true
            };
        }

        private static string TextOf(Item item)=>item.Format switch
        {
            SecsFormat.ASCII=>item.GetString(),
            SecsFormat.Binary=>item.RawData.Span[0].ToString(CultureInfo.InvariantCulture),
            SecsFormat.Boolean=>item.GetValue<bool>()?"true":"false",
            _=>SmlText.ValueOf(item)
        };
        private static string Digest(string text)=>Bcl.ToHexString(Bcl.Sha256(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();
    }
}