using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NexaEmulator.Tags;

namespace NexaTestBench.Links {

public sealed record MapMove(string Block,string Before,string After,int Points,int Offset,string Original,string Replacement,
    string[] Conflicts,string[] Items,string SourceRevision,string TargetRevision)
{
    private static XDocument Document(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml),new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024
        });
        return XDocument.Load(reader,LoadOptions.SetLineInfo | LoadOptions.PreserveWhitespace);
    }

    private static string Hash(string value) { using var sha=System.Security.Cryptography.SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(value))).Replace("-","").ToLowerInvariant(); }

    public static int RenameOffset(string xml,string block,string replacement)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(replacement,@"\A[\p{L}_][\p{L}\p{Nd}_]{0,127}\z"))
            throw new ArgumentException("Use a new block identifier of 1 to 128 letters, digits or underscores.");
        var doc = Document(xml);
        var map = PlcMapReader.Read(doc);
        if (map.Warnings.Count != 0 || !map.Blocks.Any(b => b.Name == block) ||
            map.Blocks.Any(b => b.Name.Equals(replacement,StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException("Resolve MAP warnings, missing block or duplicate block name.");
        var element = doc.Descendants("Block").Single(e => e.Attribute("DeviceCode") != null &&
            ((string?)e.Attribute("Name") ?? (string?)e.Attribute("Key")) == block);
        var attr = (element.Attribute("Name") ?? element.Attribute("Key"))!;
        var line = (IXmlLineInfo)attr;
        int offset = 0;
        for (int i = 1; i < line.LineNumber; i++) offset = xml.IndexOf('\n',offset)+1;
        int start = xml.IndexOfAny(new[]{'\'','"'},offset+line.LinePosition-1)+1;
        if (start == 0 || !xml.Substring(start).StartsWith(block,StringComparison.Ordinal) ||
            xml[start+block.Length] != xml[start-1]) throw new ArgumentException("Encoded MAP name.");
        var result = PlcMapReader.Read(Document(xml.Remove(start,block.Length).Insert(start,replacement)));
        if (result.Warnings.Count != 0 || !result.Blocks.Select(b => b.Name).SequenceEqual(
            map.Blocks.Select(b => b.Name == block ? replacement : b.Name)))
            throw new ArgumentException("Renamed MAP does not validate.");
        return start;
    }

    public static MapMove Analyze(string xml,string block,string destination)
    {
        string normalized = xml.Replace("\r\n","\n");
        if (normalized.Contains('\r')) throw new ArgumentException("Use LF or CRLF line endings.");
        var doc = Document(normalized);
        var map = PlcMapReader.Read(doc);
        if (map.Warnings.Count != 0) throw new ArgumentException("Resolve MAP warnings before relocation.");
        var current = map.Blocks.SingleOrDefault(b => b.Name == block) ?? throw new ArgumentException("Unknown MAP block.");
        if (!DeviceAddress.TryParse(destination,out var device,out int head) || device != current.Device ||
            head < 0 || (long)head + current.Points > 0x1000000 || head == current.HeadDevice)
            throw new ArgumentException("Use a different valid address in the same PLC device area.");
        var conflicts = map.Blocks.Where(b => b != current && b.Overlaps(device,head,current.Points)).Select(b => b.Name).ToArray();
        var element = doc.Descendants("Block").SingleOrDefault(e => e.Attribute("DeviceCode") != null &&
            ((string?)e.Attribute("Name") ?? (string?)e.Attribute("Key")) == block);
        var attr = element?.Attribute("HeadDevice") ?? throw new ArgumentException("Expected a named Block with a HeadDevice attribute.");
        var line = (IXmlLineInfo)attr;
        int offset = 0;
        for (int n = 1; n < line.LineNumber; n++) offset = normalized.IndexOf('\n',offset) + 1;
        offset += line.LinePosition - 1;
        int quote = normalized.IndexOfAny(new[]{'\'','"'},offset);
        if (quote < 0 || !normalized.Substring(quote+1).StartsWith(attr.Value,StringComparison.Ordinal) ||
            normalized[quote+1+attr.Value.Length] != normalized[quote])
            throw new ArgumentException("Unsupported encoded MAP address.");
        string address = DeviceAddress.Format(device,head);
        string replacement = address.Substring(device.ToString().Length);
        var changed = normalized.Remove(quote+1,attr.Value.Length).Insert(quote+1,replacement);
        var check = PlcMapReader.Read(Document(changed));
        if (check.Warnings.Count != 0 || check.Blocks.Count != map.Blocks.Count ||
            check.Blocks.Single(b => b.Name == block).HeadDevice != head)
            throw new ArgumentException("The proposed MAP failed revalidation.");
        return new(block,current.Address,address,current.Points,quote+1,attr.Value,replacement,conflicts,
            current.Items.Select(i => i.Name).ToArray(),Hash(normalized),Hash(changed));
    }
}
}
