using System.Text;
using System.Xml;
using System.Xml.Linq;
using NexaEmulator.Tags;

namespace NexaTestBench.Links;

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

    private static string Hash(string value) => Convert.ToHexString(
        System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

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
        int quote = normalized.IndexOfAny(['\'','"'],offset);
        if (quote < 0 || !normalized.AsSpan(quote+1).StartsWith(attr.Value,StringComparison.Ordinal) ||
            normalized[quote+1+attr.Value.Length] != normalized[quote])
            throw new ArgumentException("Unsupported encoded MAP address.");
        string address = DeviceAddress.Format(device,head);
        string replacement = address[device.ToString().Length..];
        var changed = normalized.Remove(quote+1,attr.Value.Length).Insert(quote+1,replacement);
        var check = PlcMapReader.Read(Document(changed));
        if (check.Warnings.Count != 0 || check.Blocks.Count != map.Blocks.Count ||
            check.Blocks.Single(b => b.Name == block).HeadDevice != head)
            throw new ArgumentException("The proposed MAP failed revalidation.");
        return new(block,current.Address,address,current.Points,quote+1,attr.Value,replacement,conflicts,
            current.Items.Select(i => i.Name).ToArray(),Hash(normalized),Hash(changed));
    }
}
