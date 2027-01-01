using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;

namespace NexaTestBench.ConsoleHost {

internal sealed class RenamePatches {
    readonly string block,replacement;
    internal RenamePatches(string block,string replacement){this.block=block;this.replacement=replacement;}
    private readonly List<object> files = new();
    public IReadOnlyList<object> Files => files;
    internal static string Digest(string text) { using var sha=System.Security.Cryptography.SHA256.Create(); return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant(); }

    private void Add(string file,string text,IEnumerable<int> offsets,Action<string> validate)
    {
        var positions = offsets.Distinct().OrderByDescending(x=>x).ToArray();
        if (positions.Length == 0) return;
        if (positions.Length > 2048) throw new ArgumentException("Too many edits in one file.");
        var output = new StringBuilder(text);
        foreach (var pos in positions)
        {
            if (pos < 0 || pos + block.Length > text.Length ||
                !text.Substring(pos,block.Length).Equals(block,StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Encoded or ambiguous reference. Review the input file.");
            output.Remove(pos,block.Length).Insert(pos,replacement);
        }
        var draft = output.ToString();
        validate(draft);
        files.Add(new { file,positions,sourceRevision=Digest(text),targetRevision=Digest(draft) });
    }

    private IEnumerable<int> Tokens(string key,string raw)
    {
        if (key == "tag")
        {
            if (raw.Equals(block,StringComparison.OrdinalIgnoreCase)) yield return 0;
            yield break;
        }
        // Limit edits to operand positions. Do not rewrite literal message values or descriptions.
        string? operand = key switch
        {
            "reads" => @"(?:^|;|\\n|\n)\s*[\w$]+\s*=\s*",
            "writes" or "when" or "then" or "never" or "also" or "while" or "write" or "wait" => @"(?:^|;|\\n|\n)\s*",
            _ => null
        };
        if (operand != null)
            foreach (Match match in Regex.Matches(raw,operand + "(" + Regex.Escape(block) + @")(?=\.|\s*(?:[=<>!]|$))",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                yield return match.Groups[1].Index;
        if (key is "value" or "writes" or "args" or "when" or "then" or "never" or "also" or "while" or "write" or "wait")
            foreach (Match match in Regex.Matches(raw,@"\{(" + Regex.Escape(block) + @")(?=\.|\})",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,TimeSpan.FromMilliseconds(100)))
                yield return match.Groups[1].Index;
    }

    public void Workflow(string file,string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        var reader = new Utf8JsonReader(bytes);
        var stack = new Stack<string>();
        var offsets = new List<int>();
        string key = "";
        int byteIndex = 0, charIndex = 0;
        while (reader.Read())
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.PropertyName: key = reader.GetString()!; break;
                case JsonTokenType.StartObject:
                case JsonTokenType.StartArray: stack.Push(key); key = ""; break;
                case JsonTokenType.EndObject:
                case JsonTokenType.EndArray: stack.Pop(); key = ""; break;
                case JsonTokenType.String:
                    if (stack.Peek() is "properties" or "trigger")
                    {
                        string location = string.Join("/",stack.Reverse());
                        if (location is "/graph/nodes//properties" or "/nodes//properties" or "/metadata/extensions/nexa.plcemu/trigger")
                        {
                            int start = checked((int)reader.TokenStartIndex + 1);
                            charIndex += Encoding.UTF8.GetCharCount(bytes,byteIndex,start-byteIndex);
                            byteIndex = start;
                            string raw = Encoding.UTF8.GetString(reader.ValueSpan);
                            if (Tokens(key,reader.GetString()!).Count() != Tokens(key,raw).Count())
                                throw new ArgumentException("Escaped references require manual review.");
                            foreach (int offset in Tokens(key,raw)) offsets.Add(charIndex+offset);
                        }
                    }
                    key = "";
                    break;
                default: key = ""; break;
            }
        }
        Add(file,text,offsets,s => { using var doc = JsonDocument.Parse(s); });
    }

    public void Suite(string file,string text,IEnumerable<(string Key,YamlScalarNode Scalar)> fields,Action<string> validate)
    {
        var offsets = new List<int>();
        foreach (var (key,scalar) in fields)
        {
            string value = scalar.Value ?? "";
            var tokens = Tokens(key,value).ToArray();
            if (tokens.Length == 0) continue;
            int start = checked((int)scalar.Start.Index);
            if (text[start] is '\'' or '"') start++;
            if (!text.Substring(start).StartsWith(value,StringComparison.Ordinal))
                throw new ArgumentException("Multiline or escaped YAML references require manual review.");
            offsets.AddRange(tokens.Select(i => i+start));
        }
        Add(file,text,offsets,validate);
    }

    public void Map(string file,string text,int position) => Add(file,text,new[]{position},_ => { });
}
}
